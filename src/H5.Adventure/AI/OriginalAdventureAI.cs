using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Combat.AI;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

/// <summary>
/// Strategic adventure AI (NWorld::CPlayerAI) driven by the stock AI/Adventure tunables.
///
/// Exe-confirmed parts (docs/rules/AI.md):
///   • hero spread weight = RolesSpread[role] · (1 + level · ArmyPowerCoefBonusPerHeroLevel) (FUN_00868a40, FUN_004e9a80);
///   • hero attribute value Σ attr·ValueOfAttribute* (FUN_004e9f60), artifact value by class (FUN_004eb840);
///   • enemy danger reach = move points · SearchDangerEnemyMobilityMultiplier + SearchDangerEnemyMobilityBonus (FUN_00872330);
///   • all thresholds/limits per difficulty come from the data rows the exe reads.
/// Reconstructed parts (structure from the exe's log strings and call graph, weights from data, exact formulas
/// not yet traced): destination scoring, town build/recruit priorities, threat/garrison handling.
///
/// Determinism: random choices use a private generator seeded from the game seed, day, player and hero, so the
/// game's own RNG stream is never consumed and every peer reproduces the same decisions.
/// </summary>
public sealed partial class OriginalAdventureAI
{
    /// <summary>Routes commands through the game's command sink (e.g. the map-script host) when one is set.</summary>
    static AdvResult Send(Engine.Adventure g, AdvCommand c) => g.CommandSink?.Invoke(c) ?? g.Apply(c);

    /// <summary>Combat AI used to quick-combat the AI's battles.</summary>
    public IBattleAI BattleAI { get; init; } = new OriginalBattleAI();

    /// <summary>
    /// Set by a game that settles some of this player's battles itself (the single-player client: a fight with a human
    /// side goes to the human's combat screen or quick combat results, exe 00432d30 / 008545b0). True for the pending
    /// battle = the stepped turn (<see cref="BeginTurn"/>) waits with <see cref="AiPhase.Battle"/> until it is gone. Null
    /// (tools, tests, the network host): every battle is resolved here.
    /// </summary>
    public Func<Engine.Adventure, bool>? LeaveBattle { get; set; }

    AdventureAiStats? _stats;
    readonly Dictionary<int, Tile> _lastTarget = new();

    /// <summary>
    /// Plays the current player's whole turn at once (tools, tests, the network host's worker): the phases of
    /// <see cref="BeginTurn"/> run back to back with the counted clock, so the result never depends on the machine.
    /// </summary>
    public void PlayTurn(Engine.Adventure g, ulong battleSeedBase)
    {
        // Nothing settles a battle between the phases of a whole turn: every battle is resolved here.
        var leave = LeaveBattle;
        LeaveBattle = null;
        try
        {
            var turn = BeginTurn(g, battleSeedBase);
            while (!turn.Pump(double.PositiveInfinity)) { }
        }
        finally { LeaveBattle = leave; }
    }

    /// <summary>
    /// Starts the current player's turn as a resumable pump (exe CPlayerAI state machine, see
    /// <see cref="AdventureAiTurn"/>). <paramref name="wallClock"/> null: the time limit counts phase calls
    /// (<see cref="AdventureAiTurn.SliceMs"/> each); otherwise it reads that clock (milliseconds), as the exe reads
    /// GetTickCount. <paramref name="timeLimitMs"/>: the console variable ai_time_limit (DAT_00f440d0, default 180000).
    /// </summary>
    public AdventureAiTurn BeginTurn(Engine.Adventure g, ulong battleSeedBase, Func<long>? wallClock = null,
                                     uint timeLimitMs = AdventureAiTurn.DefaultTimeLimitMs)
    {
        var c = new TurnContext(g, battleSeedBase);
        return new AdventureAiTurn(TurnPhases(c), () => EndTurnNow(c), wallClock, timeLimitMs);
    }

    /// <summary>The state one turn's phases share (the exe keeps it in CPlayerAI).</summary>
    sealed class TurnContext(Engine.Adventure g, ulong battleSeedBase)
    {
        public readonly Engine.Adventure G = g;
        public readonly ulong Seed = battleSeedBase;
        public readonly int Me = g.Current.Index;
        public AdventureAiStats St = null!;
        public AdventureDifficulty Diff = null!;
        public List<TownState> Towns = null!;
        public Dictionary<int, HeroRole> Roles = null!;
        public readonly HashSet<int> Claimed = new();
        public readonly HashSet<int> Done = new();
        public int Actions;
        public bool Ended;
    }

    /// <summary>
    /// The turn's phases in the order the exe's dispatcher (0086dd40, switch on CPlayerAI +0x128) reaches them; every
    /// <c>yield</c> hands back the phase the next dispatcher call runs. Reachable chain (no writer of states 2..5 exists:
    /// 00867520 / 0086c760 / 008667d0 / 0086c6b0 are dead in 3.1): 0 day start (SFLB_InitDay 00867440 + 0086d750) →
    /// 12 roles (00869ad0) → 1 hero step (0086b400) ⇄ 10 search start (0086c570) → 11 one search attempt each (0086c010)
    /// → … no hero left → 7 hire (0086b0a0; a hire → 12 again with +0x5c = 6, so the hero loop ends in 7 once more,
    /// which then hires nobody: +0x60) → 6 towns (0086d4e0) → 13 town heroes (00868ca0) → 14 caravans (0086a350) → 8
    /// (00866700: twice, no work) → 9 end of turn (00868eb0).
    /// </summary>
    IEnumerable<AiPhase> TurnPhases(TurnContext c)
    {
        var g = c.G;
        _stats ??= AdventureAiStats.Load(g.Core);
        c.St = _stats;
        c.Diff = c.St.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        var st = c.St;
        var diff = c.Diff;
        int me = c.Me;

        foreach (var p in ResolvePendingSteps(g, c.Seed)) yield return p;
        RearrangeLootedArtifacts(g, st, me);
        c.Towns = g.TownsOf(me).ToList();
        // Phase 0 (FUN_0086d750): the AI money values (00868bb0, before the puzzle map and threats), then the threat table.
        SetMoneyValues(g, st, me);
        yield return AiPhase.Within;
        SolvePuzzleMap(g, st, diff, me);
        yield return AiPhase.Within;
        CheckThreats(g, st, diff, me);
        yield return AiPhase.Within;
        RevisitTowns(g, st, diff, me);
        yield return AiPhase.Roles;

        // Hero order (exe FUN_00869770, called from the move phase FUN_0086b400): the next hero to act is the
        // not-yet-finished one with the LOWEST attack + defence + spell power + knowledge (hero vf 0x10..0x1c;
        // strict <, so the earlier hero in the player's list wins ties). A finished hero is never picked again.
        var all = g.S.Heroes.Where(h => h.Alive && h.Owner == me).ToList();
        c.Roles = AssignRoles(g, all, st, diff);
        yield return AiPhase.HeroStep;
        foreach (var p in MoveHeroes(c)) yield return p;
        yield return AiPhase.Hire;
        if (HireHeroes(g, c.Towns, st, diff))
        {
            // After a hire the exe goes back to the role phase 12 (0x0086b39a), so the new hero gets a role too.
            yield return AiPhase.Roles;
            c.Roles = AssignRoles(g, g.S.Heroes.Where(h => h.Alive && h.Owner == me).ToList(), st, diff);
            yield return AiPhase.HeroStep;
            foreach (var p in MoveHeroes(c)) yield return p;
            yield return AiPhase.Hire;   // +0x60 is set: nobody is hired, on to phase 6
        }
        yield return AiPhase.Towns;
        // Phase 6 (FUN_0086d4e0): threatened own towns without a garrison hero buy into the garrison, money ignored
        // (CAIPurchaseCreaturesInTown, queued before the build commands); then the building pass.
        foreach (var t in c.Towns)
            if (Threats(me).T.ContainsKey(t.Object) && TownHeroes(g, t).Garrison == null) Purchase(g, st, t.Object, null, ignoreMoney: true);
        BuildInTowns(g, me, diff, ThreatenedTownsOf(Threats(me)));
        yield return AiPhase.ArrangeTownHeroes;
        if (!g.S.Finished) ArrangeTownHeroes(g, st, diff, me);
        yield return AiPhase.Caravans;
        // Phase 14 (FUN_0086a350): caravan purchases from the own map dwellings.
        if (!g.S.Finished) CaravanPurchases(g, me);
        yield return AiPhase.Wait;
        yield return AiPhase.EndTurn;
        EndTurnNow(c);
    }

    /// <summary>
    /// Phase 13 (FUN_00868ca0): for each of the player's towns (player vf 0xc4) holding both a garrison hero (town
    /// vf 0x18(1)) and a visiting hero (vf 0x18(0)) a CAIArrangeTownHeroesCmd (0086e770, vtable 00e1988c, execute
    /// 004f50e0): nothing when the scripts blocked the town for the AI (town vf 0x114); else the army exchange
    /// FUN_00c5ad90(garrison, visitor) (<see cref="HeroesMeet"/>), then both armies' fight sums FUN_004ea5c0 in mode 2
    /// (shooters × SiegeShootersCoef, no war machines); when the garrison's is lower the heroes swap ("swap town heroes
    /// for better defender", the town hero command 00435cc0: the visitor goes into the garrison, the garrison hero
    /// comes out).
    /// </summary>
    public void ArrangeTownHeroes(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, int me)
    {
        foreach (var t in g.TownsOf(me).ToList())
        {
            if (t.Owner != me || t.AiGarrisonBlocked) continue;
            var (gh, vh) = TownHeroes(g, t);
            // 004f50e0 tests neither hero's owner (004e9280: the visitor exists and is alive): an allied visitor meets the
            // garrison hero through 00c5ad90 too.
            if (gh == null || vh == null) continue;
            HeroesMeet(g, st, gh, vh);
            if (!gh.Alive || !vh.Alive || !gh.Garrisoned || vh.Garrisoned || vh.InTown != t.Object) continue;
            long pg = AiArmyPower(g, st, diff, gh.Army.Live(), gh, 2), pv = AiArmyPower(g, st, diff, vh.Army.Live(), vh, 2);
            // The swap command's execute 004f58e0 refuses a visitor whose owner (vf 0x2c) is not the town's (vf 0xbc).
            if (pg < pv && vh.Owner == t.Owner) Send(g, new GarrisonHeroCmd(t.Object, vh.Id, true) { Player = me });
        }
    }

    /// <summary>
    /// Phase 9 (FUN_00868eb0, also where the time limit jumps): the end of turn. Ours first answers what the engine
    /// would refuse the end of turn for (a pending battle or choice, level-ups).
    /// </summary>
    void EndTurnNow(TurnContext c)
    {
        if (c.Ended) return;
        c.Ended = true;
        var g = c.G;
        _stats ??= AdventureAiStats.Load(g.Core);
        ResolvePending(g, c.Seed + 999);
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == c.Me)) LevelUps(g, h, _stats);
        if (!g.S.Finished) Send(g, new EndTurnCmd { Player = c.Me });
    }

    /// <summary>
    /// The hero loop (phase 1, FUN_0086b400 → 00869770; the search phases 10 / 11 in <see cref="ChooseDestinationSteps"/>):
    /// one hero step per phase-1 call. No count bounds a hero's steps or the turn's moves (0086b400 / 00869770 keep the
    /// current hero while its map object's vf 0x48 holds and finish it when a search or a step fails); only ai_time_limit
    /// ends a turn early (<see cref="AdventureAiTurn"/>). <c>Actions</c> only seeds our private generator.
    /// </summary>
    IEnumerable<AiPhase> MoveHeroes(TurnContext c)
    {
        var g = c.G;
        var st = c.St;
        var diff = c.Diff;
        int me = c.Me;
        var roles = c.Roles;
        while (!g.S.Finished)
        {
            var h = NextHero(g, me, c.Done, x =>
                    {
                        if (!roles.ContainsKey(x.Id)) roles[x.Id] = RoleOf(x);
                        UpdateLinkTown(g, x, roles[x.Id]);
                        FinishHero(g, x, roles[x.Id]);
                    }) ?? HeroOutOfGarrison(g, me, c.Done);
            if (h == null) break;
            c.Done.Add(h.Id);
            if (!roles.ContainsKey(h.Id)) roles[h.Id] = RoleOf(h);
            while (h.Alive && !g.S.Finished)
            {
                foreach (var p in ResolvePendingSteps(g, c.Seed + (ulong)c.Actions)) yield return p;
                LevelUps(g, h, st);
                TakeScriptTarget(h);
                ForgetReachedTarget(h);
                // 0086b400 → 00868f70: a valid remembered target not yet reached is walked to without a search; the
                // search runs only when no route to it is found.
                var walk = RememberedRoute(g, h);
                Destination? target;
                _walkRoute = walk?.Route;
                if (walk != null) { _spellFlood = null; target = walk.Value.Target; }
                // 0x0086b580: without a walk, a hero whose AI record byte +0 (EnableHeroAI, vf 0x2ac) is clear is
                // finished (FUN_00868640(hero, 0, 1)) instead of searching; a MoveHero target is still walked above.
                else if (!h.AiEnabled) break;
                else
                {
                    yield return AiPhase.SearchStart;
                    var found = new Box<Destination?>();
                    foreach (var p in ChooseDestinationSteps(g, h, roles, diff, st, c.Claimed, found)) yield return p;
                    target = found.Value;
                }
                if (target == null) break;
                var mate = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == me && x.Id != h.Id && !x.Garrisoned && x.Pos == target.Value.Tile);
                // 0086c760: a one-cell route to a destination without an object (the grail guess) digs.
                var (r, whole, replaced) = target.Value.Object == GrailSpot.Index && target.Value.Tile == h.Pos
                    ? (Send(g, new DigCmd(h.Id) { Player = me }), true, (Destination?)null)
                    : StepTowards(g, h, target.Value, me, roles, diff, st, c.Claimed);
                // The route re-search's destination replaced the command (0086ea10): it is the hero's target now.
                if (replaced != null) target = replaced;
                c.Actions++;
                // The exe's pump returns once a command is queued (+0x130); the command (a battle, a visit) executes
                // before the next call. Ours executed it in Send: a pause point (Within) here and after the battles.
                yield return AiPhase.Within;
                if (r is not { Ok: true }) break;
                if (whole) c.Claimed.Add(target.Value.Object);
                if (walk == null)
                {
                    _lastTarget[h.Id] = target.Value.Tile;
                    _lastCost[h.Id] = target.Value.Cost;
                    _lastObject[h.Id] = target.Value.Object;
                }
                // 00868f70 tail: the route ends on the target and the hero walks all of it today (hero vf 0x118 =
                // 00b4d030 ≥ nodes − 1) → the target is forgotten (0086e810 → 0042bc00) with the move.
                else if (walk.Value.Today) _lastTarget.Remove(h.Id);
                foreach (var p in ResolvePendingSteps(g, c.Seed + (ulong)c.Actions)) yield return p;
                RearrangeLootedArtifacts(g, st, me);
                yield return AiPhase.Within;
                LevelUps(g, h, st);
                // Visiting an own hero (004e6d30 → FUN_00c5ad90): the army exchange by roles and the role update.
                if (mate is { Alive: true } && h.Alive && Math.Max(Math.Abs(mate.Pos.X - h.Pos.X), Math.Abs(mate.Pos.Y - h.Pos.Y)) <= 1)
                {
                    HeroesMeet(g, st, h, mate);
                    foreach (var x in new[] { h, mate }) if (x.AiRole != 0) roles[x.Id] = (HeroRole)x.AiRole;
                    yield return AiPhase.Within;
                }
                // A visit of the map's Artifact Merchant (004e6d30 case 0x19): FUN_00bc45a0(world, hero, market, 0), then
                // FUN_00bc4a80(world, hero, 0).
                if (h.Alive && target.Value.Object >= 0 && target.Value.Object < g.Map.Objects.Count
                    && g.Map.Objects[target.Value.Object] is { Shared.Type: "BUILDING_BLACK_MARKET" } bm
                    && (h.Pos == bm.Pos || bm.ActiveTiles.Contains(h.Pos)) && g.MerchantStock(bm.Index).Count > 0)
                {
                    BuyArtifacts(g, st, h, bm.Index);
                    ExchangeArtifacts(g, st, h, null, real: true);
                    yield return AiPhase.Within;
                }
                // A hero in an own or allied town: the town stay 009c4710 (it buys creatures only in an own one, step 6);
                // at an own external dwelling the purchase (004e6d30 case 5).
                if (h.Alive && h.InTown != -1 && g.S.Town(h.InTown) is { } shop && g.SameTeam(shop.Owner, me))
                {
                    TownStay(g, st, diff, h, shop);
                    // The exchanges there may change the hero's role (a supplier that left its army becomes a collector).
                    if (h.AiRole != 0) roles[h.Id] = (HeroRole)h.AiRole;
                    if (h.Garrisoned) break;
                }
                else if (h.Alive && DwellingAt(g, h.Pos) is { } dw
                         && g.S.Objects.TryGetValue(dw.Index, out var dws) && dws.Owner == me) Purchase(g, st, dw.Index, h, false);
                // 00869770 keeps the current hero while its map object's vf 0x48 (008dad60) holds: with no route left
                // that is vf 0x44 (CanStep). GAP-detail: with a route left 008dad60 counts its nodes (vf 0x38) — ours
                // re-checks CanStep.
                if (!CanStep(g, h)) break;
                yield return AiPhase.HeroStep;
            }
            if (h.Alive && !g.S.Finished) { UpdateLinkTown(g, h, roles[h.Id]); FinishHero(g, h, roles[h.Id]); }
            yield return AiPhase.HeroStep;
        }
    }

    /// <summary>
    /// The AI's part of a hero's stay in an own or allied town (exe FUN_009c4710, run by the enter-town command 0042ce30 for a
    /// computer player (player vf 0x18c) and by CAIRevisitTownCmd 00428640), in the exe's order: the town's creature
    /// transformer (00cdef70, <see cref="TownCreatureTransforms"/>); the Arcane Forge (00bc4e80,
    /// <see cref="ForgeMicroArtifacts"/>); the creature favoured
    /// enemies at an Avenger's Guild (009c3930, <see cref="ChooseFavoriteEnemies"/>); the garrison exchange
    /// (<see cref="GarrisonExchange"/>); a dwelling built for the hero (009c41c0, <see cref="BuildDwellingForHero"/>);
    /// the creature upgrades (009c4130, <see cref="UpgradeInTown"/>); the creature purchase (00cde4c0); the Blacksmith
    /// and war machines (009c3b00, <see cref="BuyWarMachines"/>); the Talisman of Adventure; the town's
    /// artifact merchant (009c3130); the garrison move (009c3f20, not for the garrison hero). First of all, in an own
    /// town, the grail building (009c3080): not while the build period runs (town vf 0x9c), TB_GRAIL (0xe) not built
    /// (vf 0x34) → the town's build (vf 0x6c = 00cd4a40), which itself needs the garrison hero or the visitor to carry
    /// the Tear of Asha (hero vf 0xa4) and takes it (vf 0xa8) — our <see cref="Engine.BuildCmd"/> with the same checks.
    /// The flag [ESP+0x1c] (0x009c47a3..0x009c47ec) goes to 00cdef70, 00bc4e80 and the dwelling build.
    /// A town not allied with the hero's player (00a85030 at 0x009c4887: world vf 0x68 players, vf 0x14 teams) ends it at
    /// once; in an allied town (player vf 0x2c ≠ town vf 0xbc, [ESP+0x6c]) only 00cdef70, 00bc4e80, the Avenger choice,
    /// the hero's upgrades 009c4130, the Blacksmith 009c3b00 and the artifact merchant 009c3130 run (none of them tests
    /// the owner). Outside a simulation (world vf 0x138, [ESP+0x13]) the hero's army value 004eaaa0 is taken before
    /// (0x009c48a3) and after (0x009c4c27): when it grew (strictly, 0x009c4c4d..0x009c4c5a) a collector (vf 0x2bc = 2)
    /// that passes the supplier test 00c5af30 with its partner becomes its supplier (vf 0x2c4(3, partner)).
    /// </summary>
    void TownStay(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t)
    {
        if (!g.SameTeam(t.Owner, h.Owner)) return;
        bool own = t.Owner == h.Owner;
        long before = g.IsSimulation ? 0 : ArmyValue(g, st, h.Army, h);
        StayParts(g, st, diff, h, t, own);
        if (!h.Alive || g.IsSimulation) return;
        if (ArmyValue(g, st, h.Army, h) > before && RoleOf(h) == HeroRole.Collector && h.AiPartner >= 0
            && g.S.Hero(h.AiPartner) is { } partner && SupplierTest(g, st, h, partner, HeroRole.Collector, RoleOf(partner)))
            h.AiRole = (int)HeroRole.Supplier;
    }

    void StayParts(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t, bool own)
    {
        if (own && !BuildBlocked(g, t, diff) && t.Level("TB_GRAIL") < 1
            && g.BuildCheck(t, "TB_GRAIL", g.Current.Purse) == BuildDenial.CanBuild)
            Send(g, new BuildCmd(t.Object, "TB_GRAIL") { Player = h.Owner });
        // The flag [ESP+0x1c]: always in a real stay; in a simulation not for a commander (vf 0x2bc = 1) with a valid
        // partner the player owns (0x009c47a3..0x009c47ec).
        bool flag = !(g.IsSimulation && RoleOf(h) == HeroRole.Commander && h.AiPartner >= 0
                      && g.S.Hero(h.AiPartner) is { Alive: true } pa && pa.Owner == h.Owner);
        TownCreatureTransforms(g, st, diff, h, t);
        ForgeMicroArtifacts(g, st, h, t, flag);
        ChooseFavoriteEnemies(g, st, diff, h, t);
        var gh = TownHeroes(g, t).Garrison;
        // 0x009c4838..0x009c4862: no exchange and no second upgrade pass when the town is blocked (vf 0x114) or its
        // garrison hero has role mode 2 (vf 0x2d4).
        bool exchanged = !h.Garrisoned && !t.AiGarrisonBlocked && t.Owner == h.Owner && gh?.AiRoleMode != 2;
        GarrisonExchange(g, st, h, t);
        if (!h.Alive) return;
        // 0x009c4a17: the dwelling build while the flag holds.
        if (t.Owner == h.Owner && flag) BuildDwellingForHero(g, st, diff, h, t);
        // 009c4130 for the hero, then (0x009c4a3b..0x009c4a60) for the garrison hero the exchange met.
        UpgradeInTown(g, st, h, t);
        if (exchanged && gh is { Alive: true } && gh.Id != h.Id) UpgradeInTown(g, st, gh, t);
        // 0x009c4a60..0x009c4aa9: the purchase only in an own town; its second army (the offload's, 0x009c4a8c) is the
        // garrison side of 0x009c4835..0x009c486d — the garrison hero's army or the garrison — unless the town is blocked,
        // the garrison hero has role mode 2 or the buyer is the garrison hero (0x009c4a72).
        ArmySide? second = null;
        if (exchanged && gh?.Id != h.Id) second = gh is { Alive: true } ? new ArmySide(gh, null) : ArmySide.Of(t);
        if (own) Purchase(g, st, t.Object, h, false, second);
        BuyWarMachines(g, st, h, t, flag);
        if (own) BuyTalismanLevel(g, h, t);
        // 009c3130: the town's artifact merchant (town vf 0x10c, alive) → FUN_00bc45a0(world, hero, market, town).
        if (h.Alive && Engine.Adventure.TownHasArtifactMerchant(t) && g.MerchantStock(t.Object).Count > 0) BuyArtifacts(g, st, h, t.Object);
        if (own && !h.Garrisoned) GarrisonHeroInTown(g, st, diff, h, t);
    }

    /// <summary>
    /// 009c4710's garrison exchange (0x009c491b..0x009c4a17), own town only (player vf 0x2c = town vf 0xbc), not for the
    /// garrison hero itself and not when the town is blocked for the AI (town vf 0x114, BlockTownGarrisonForAI):
    /// with a garrison hero (town vf 0x18(1)) the hero meeting 00c5ad90(hero, garrison hero) (<see cref="HeroesMeet"/>);
    /// without one, a collector / supplier (vf 0x2bc 2 / 3) whose partner (vf 0x2c0, valid) has this town as its link
    /// town (vf 0x2c8): a supplier hands its army to the garrison (00cde140(world, garrison army, no hero, hero army,
    /// hero, 0)) and becomes a collector of the same partner (vf 0x2c4(2, partner)), a collector does nothing; any other
    /// hero takes from the garrison army (00cde140(world, hero army, hero, garrison army, no hero, 0)).
    /// The supplier branch's second merge (0x009c49d4: the partner, wherever it stands, takes from the garrison) runs only
    /// while world vf 0x138 is set (a simulation: the visit values). GAP-detail: the garrison hero's role mode 2 (vf 0x2d4, which
    /// also skips the exchange) is not modelled.
    /// </summary>
    void GarrisonExchange(Engine.Adventure g, AdventureAiStats st, HeroState h, TownState t)
    {
        if (h.Garrisoned || t.AiGarrisonBlocked || t.Owner != h.Owner) return;
        var (gh, _) = TownHeroes(g, t);
        if (gh != null) { HeroesMeet(g, st, h, gh); return; }
        var role = RoleOf(h);
        if (role is HeroRole.Collector or HeroRole.Supplier && h.AiPartner >= 0
            && g.S.Hero(h.AiPartner) is { Alive: true } partner && LinkTown(partner.Id) == t.Object)
        {
            if (role != HeroRole.Supplier) return;
            GreedyMerge(g, st, ArmySide.Of(t), h, real: true);
            h.AiRole = (int)HeroRole.Collector;
            // In a simulation (world vf 0x138) the partner takes from the garrison at once (its army is credited).
            if (g.IsSimulation) GreedyMerge(g, st, partner, ArmySide.Of(t), real: false);
            return;
        }
        GreedyMerge(g, st, h, ArmySide.Of(t), real: true);
    }

    /// <summary>
    /// Phase 0 tail (exe FUN_0086d750): for each of the player's heroes in list order whose town (hero vf 0x54 =
    /// +0x17c, the town it stands in) has it as the visitor (town vf 0x18(0)), then for each that is the garrison hero
    /// (vf 0x18(1)), a CAIRevisitTownCmd (0086e8b0; execute 00428640: hero vf 0x54 still that town → 009c4710). 009c4710
    /// returns for a town not allied (00a85030) and buys only in an own one (<see cref="TownStay"/>).
    /// </summary>
    void RevisitTowns(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, int me)
    {
        foreach (bool garrison in new[] { false, true })
            foreach (var h in g.S.Heroes.Where(x => x.Alive && x.Owner == me && x.InTown != -1 && x.Garrisoned == garrison).ToList())
                if (h.Alive && h.InTown != -1 && h.Garrisoned == garrison && g.S.Town(h.InTown) is { } t && g.SameTeam(t.Owner, me))
                    TownStay(g, st, diff, h, t);
    }

    readonly Dictionary<int, int> _lastObject = new();
    /// <summary>The route of this step's walk to the remembered target (the move command carries it), else null.</summary>
    List<Tile>? _walkRoute;

    /// <summary>
    /// The walk to a remembered target (exe FUN_00868f70, flag 1, from 0086b400): the hero's route to the target tile
    /// (FUN_00cebcb0); none → null (the step searches). <c>Today</c>: the route ends on the target and the hero's move
    /// points cover every step (hero vf 0x118 = 00b4d030: the last node whose step cost still fits, ≥ nodes − 1).
    /// The route is pathfinder mode 3 (00868f70 pushes mode 1 + 2 · flag = 3 to 00cebcb0): <see cref="Engine.Adventure.FindPath"/>
    /// with the guard ratio, and the move command walks it. GAP-detail: the route search itself is our Dijkstra (00ceb710's
    /// search order and its boat argument 00cea350 are not decoded).
    /// </summary>
    (Destination Target, bool Today, List<Tile> Route)? RememberedRoute(Engine.Adventure g, HeroState h)
    {
        if (!_lastTarget.TryGetValue(h.Id, out var t) || t == h.Pos) return null;
        if (g.FindPath(h, t, guardRatio: true) is not { Count: > 1 } route) return null;
        int left = h.MovePoints;
        bool today = route[^1] == t;
        for (int i = 1; i < route.Count && today; i++)
        {
            int c = g.StepCost(h, route[i - 1], route[i], left);
            if (left < c) today = false;
            else left -= c;
        }
        return (new Destination(_lastObject.GetValueOrDefault(h.Id, -1), t, 0, _lastCost.GetValueOrDefault(h.Id)), today, route);
    }

    /// <summary>Test hook: <see cref="RememberedRoute"/> with <paramref name="target"/> as the remembered target.</summary>
    public (int Object, Tile Tile, bool Today)? RememberedRouteForTest(Engine.Adventure g, HeroState h, Tile target)
    {
        _lastTarget[h.Id] = target;
        return RememberedRoute(g, h) is { } r ? (r.Target.Object, r.Target.Tile, r.Today) : null;
    }

    /// <summary>
    /// The hero step's arrival test (exe FUN_0086b400 at 0x0086b47d..0x0086b4f4): when the hero's AI record (hero
    /// vf 0x2ac) holds a valid remembered target (record +4, FUN_004b94b0) equal to the hero's position (vf 0xa4), the
    /// step queues the command 00e0e36c (FUN_0086e810; execute FUN_0042bc00), which rewrites the record with the target
    /// tile set to the invalid (0x39c, 0x39c) (AND 0xfffe739c / OR 0xe739c) through vf 0x2b0; the next step then searches
    /// afresh with no remembered target (no previous best, no old-target bonus, no raised search limit).
    /// </summary>
    /// <summary>
    /// A MoveHero target (<see cref="HeroState.AiMoveTarget"/>) is the AI record's target cell (0042bb10 writes only the
    /// cell; the stored cost and object stay): it becomes the remembered target the step walks to.
    /// </summary>
    void TakeScriptTarget(HeroState h)
    {
        if (h.AiMoveTarget is not { } t) return;
        h.AiMoveTarget = null;
        _lastTarget[h.Id] = t;
    }

    /// <summary>Test hook: <see cref="TakeScriptTarget"/>, then the remembered target and its walk.</summary>
    public (Tile? Target, (int Object, Tile Tile, bool Today)? Walk) ScriptTargetForTest(Engine.Adventure g, HeroState h)
    {
        TakeScriptTarget(h);
        if (!_lastTarget.TryGetValue(h.Id, out var t)) return (null, null);
        return (t, RememberedRoute(g, h) is { } w ? (w.Target.Object, w.Target.Tile, w.Today) : null);
    }

    void ForgetReachedTarget(HeroState h)
    {
        if (_lastTarget.TryGetValue(h.Id, out var t) && t == h.Pos) _lastTarget.Remove(h.Id);
    }

    /// <summary>The first map dwelling (map order) with an active tile at <paramref name="t"/>.</summary>
    static MapObject? DwellingAt(Engine.Adventure g, Tile t)
    {
        foreach (var o in g.Map.Objects)
            if (o.Kind == ObjectKind.Dwelling && o.ActiveTiles.Contains(t)) return o;
        return null;
    }

    /// <summary>
    /// With no hero left on the map (exe FUN_00869770 tail): the first of the player's towns, in town order, whose
    /// garrison hero (town vf 0x18(1)) is AI-enabled (vf 0x2ac), not finished, has move points (vf 0xf4 &gt; 0) and at
    /// least one stack (FUN_0045a320) sends it out of the garrison (FUN_00435cc0 with "into garrison" false; executed
    /// by 004f58e0 as the town's hero swap) and makes it the current hero. A visitor of the same player does not stop
    /// 004f58e0 (its vf 0x18(0) owner test only refuses a foreign one), so with one there the swap is sent as the
    /// visitor going into the garrison (was: GarrisonHeroCmd out, refused by our engine every day: "a hero is already
    /// visiting").
    /// The towns are the player's list (vf 0xc4, <see cref="Engine.Adventure.TownsOf"/>: map order, joined towns after, unplaced
    /// towns included). GAP-detail: 004f4200's test is taken as our garrison-room check.
    /// </summary>
    public static HeroState? HeroOutOfGarrison(Engine.Adventure g, int me, HashSet<int> done)
    {
        foreach (var t in g.TownsOf(me))
        {
            var h = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == me && x.Garrisoned && x.InTown == t.Object);
            if (h == null || !h.AiEnabled || done.Contains(h.Id) || h.MovePoints <= 0 || h.Army.StackCount() == 0) continue;
            var visitor = g.S.Heroes.FirstOrDefault(x => x.Alive && x != h && x.InTown == t.Object && !x.Garrisoned);
            if (visitor != null && visitor.Owner != me) continue;
            var cmd = visitor != null ? new GarrisonHeroCmd(t.Object, visitor.Id, true) : new GarrisonHeroCmd(t.Object, h.Id, false);
            if (Send(g, cmd with { Player = me }).Ok && !h.Garrisoned) return h;
        }
        return null;
    }

    /// <summary>Link town per hero (CHero +0x224: setter vf 0x2cc = 00b5add0, getter vf 0x2c8 = 00cd8ee0), by town object.</summary>
    readonly Dictionary<int, int> _linkTown = new();

    /// <summary>
    /// CUpdateHeroRoleLinkTownCmd (00868640 queues it for every finished role-1 hero: 0086e920, vtable 00e0e8c4, execute
    /// 0042c570 → 0042c330): only for a commander; when it knows SPELL_SUMMON_CREATURES (0xea, vf 0xdc) and may cast it
    /// (vf 0x15c = 00b4c430 with its mana vf 0x12c: in the book and the cost 008647d0 at most the mana), its link town
    /// becomes the town 00ccf6e0 picks from its position (the Town Portal choice, <see cref="Engine.Adventure.PortalTown"/>);
    /// otherwise none. The supplier's free scan reads its partner's link town (00a78400, vf 0x2c8).
    /// </summary>
    public void UpdateLinkTown(Engine.Adventure g, HeroState h, HeroRole role)
    {
        if (role != HeroRole.Commander) return;
        const string spell = Engine.Adventure.SpellSummonCreatures;
        bool castable = !h.Garrisoned && g.BookSpells(h).Contains(spell) && h.Mana >= g.AdventureSpellCost(h, spell);
        if (castable && g.PortalTown(h) is { } t) _linkTown[h.Id] = t.Object;
        else _linkTown.Remove(h.Id);
    }

    /// <summary>The hero's link town (town object), or −1.</summary>
    public int LinkTown(int hero) => _linkTown.GetValueOrDefault(hero, -1);

    /// <summary>Test hook: sets a hero's link town (vf 0x2cc).</summary>
    public void SetLinkTownForTest(int hero, int town) => _linkTown[hero] = town;

    /// <summary>Test hook: <see cref="BuildDwellingForHero"/>.</summary>
    public void BuildDwellingForHeroForTest(Engine.Adventure g, HeroState h, TownState t)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        BuildDwellingForHero(g, _stats, _stats.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)], h, t);
    }

    /// <summary>Test hook: <see cref="BuyWarMachines"/>.</summary>
    public void BuyWarMachinesForTest(Engine.Adventure g, HeroState h, TownState t, bool flag)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        BuyWarMachines(g, _stats, h, t, flag);
    }

    /// <summary>Test hook: <see cref="TownStay"/>.</summary>
    public void TownStayForTest(Engine.Adventure g, HeroState h, TownState t, int difficulty = 1)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        TownStay(g, _stats, _stats.Difficulty[difficulty], h, t);
    }

    /// <summary>Test hook: <see cref="UpgradeInTown"/>.</summary>
    public void UpgradeInTownForTest(Engine.Adventure g, HeroState h, TownState t)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        UpgradeInTown(g, _stats, h, t);
    }

    /// <summary>Test hook: <see cref="GarrisonExchange"/>.</summary>
    public void GarrisonExchangeForTest(Engine.Adventure g, HeroState h, TownState t)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        GarrisonExchange(g, _stats, h, t);
    }

    /// <summary>
    /// A hero ends its turn (exe FUN_00868640 after the search gave up, 0086c010): a collector / supplier hands its
    /// partner logic a command instead (FUN_0086b5e0 returns true, no garrison move); otherwise an AI-enabled hero
    /// standing in its own town whose garrison the scripts did not block (town vf 0x114, BlockTownGarrisonForAI) is
    /// put into the garrison (FUN_00435cc0 with "into garrison" true).
    /// A hero already in the garrison comes out as the visitor (the command swaps, 004f58e0).
    /// GAP-details: our turn ends a hero on our own conditions (no destination, a failed move, under
    /// 100 move points, 8 steps), not only when the search is exhausted; the role-2/3 command 0086fc40 is not ported.
    /// </summary>
    public static void FinishHero(Engine.Adventure g, HeroState h, HeroRole role)
    {
        if (role is HeroRole.Collector or HeroRole.Supplier) return;
        if (!h.AiEnabled || h.Garrisoned || h.InTown == -1 || g.S.Town(h.InTown) is not { } t || t.Owner != h.Owner || t.AiGarrisonBlocked) return;
        Send(g, new GarrisonHeroCmd(t.Object, h.Id, true) { Player = h.Owner });
    }

    /// <summary>
    /// 009c4710 after the purchase (009c4aae..009c4bfe): in an own town with ability 0x2b (Walker's Hut, town vf 0x44)
    /// a Barbarian (hero vf 0x258 = 8) takes next = talisman level (vf 0x300) + 1; only when next &lt; the town maximum
    /// (vf 0x11c, strictly: the last level is never bought here) the quote (vf 0x118, next..next) must be 0, the purse
    /// (player vf 0xd8) and the AI supply (player vf 0x28 → CPlayerAIInformation vf 4 = 00a367b0, the set at +0x24
    /// stored by CSetPlayerAIDemandInfoCmd, our <c>AiSupply</c>, zero before the first AI day) must each cover the cost
    /// (009d0720); then pay (vf 0xe0), learn the quote's available spells (hero vf 0xe8) and set the level (vf 0x304).
    /// Sent as <see cref="UpgradeTalismanCmd"/> (00429730: same checks, pays, sets the level, then vf 0x384).
    /// UNVERIFIED-detail: the command's vf 0x384 re-grants every level's spells, the AI path only learns the new level's.
    /// </summary>
    public static void BuyTalismanLevel(Engine.Adventure g, HeroState h, TownState t)
    {
        if (!h.Alive || h.InTown != t.Object || t.Owner != h.Owner || g.Player(h.Owner) is not { } p) return;
        if (t.Type != "TOWN_STRONGHOLD" || t.Level(Engine.Adventure.WalkersHut) < 1 || h.Class != "HERO_CLASS_BARBARIAN") return;
        int next = h.TalismanLevel + 1;
        if (next >= g.TalismanMaxLevel) return;
        var q = g.TalismanQuoteFor(t, h, next, next);
        if (q.Status != TalismanStatus.Ok || !p.Purse.CanAfford(q.Cost)) return;
        var supply = p.AiSupply ?? new int[7];
        var need = new[] { q.Cost.Wood, q.Cost.Ore, q.Cost.Mercury, q.Cost.Crystal, q.Cost.Sulfur, q.Cost.Gem, q.Cost.Gold };
        for (int i = 0; i < 7; i++) if (supply[i] < need[i]) return;
        Send(g, new UpgradeTalismanCmd(t.Object, h.Id, next) { Player = h.Owner });
    }

    /// <summary>
    /// FUN_009c3f20 (009c4710 step 9, a hero in an own town): only when ConsiderGarrisoningHeroToImportantTown (row
    /// +0x38) is 0, the town not blocked for the AI (vf 0x114), the hero no collector / supplier, the owner has at
    /// least two heroes that are not a town's garrison hero (player vf 0xc8 = 004fc700), no enemy threatens the town
    /// with a path whose last value / 2666 &lt; 1 (CPlayerAIInformation vf 0x64(town, 1) = 00c28470) and the hero's
    /// estimate is not below the garrison hero's: the hero goes into the garrison (FUN_00435cc0 mode 3).
    /// A garrison hero already there comes out as the visitor (the command 00435cc0 / 004f58e0 swaps; GarrisonHeroCmd).
    /// GAP-details: the permission test FUN_00c21580 is left to the command; the threat path value is taken as our path
    /// cost.
    /// </summary>
    public void GarrisonHeroInTown(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t)
    {
        if (!h.Alive || diff.ConsiderGarrisoningHeroToImportantTown || t.AiGarrisonBlocked) return;
        if (RoleOf(h) is HeroRole.Supplier or HeroRole.Collector) return;
        if (g.Player(h.Owner) is not { Alive: true } p) return;
        int free = g.S.Heroes.Count(x => x.Alive && x.Owner == p.Index && !(x.InTown != -1 && x.Garrisoned));
        if (free < 2) return;
        int near = Threats(p.Index).H.Values.Count(ht => ht.Find(t.Object) is { } r && r.Path.Count > 0 && r.Path[^1].Cost / 2666 < 1);
        if (near > 0) return;
        if (TownHeroes(g, t).Garrison is { } gh && gh != h && HeroEstimate(g, st, h) < HeroEstimate(g, st, gh)) return;
        Send(g, new GarrisonHeroCmd(t.Object, h.Id, true) { Player = h.Owner });
    }

    // ---------------------------------------------------------------- roles

    // Hero role (hero vf 0x2bc; exe 0 = our Freelancer) and partner (vf 0x2c0) kept from day to day, as the exe keeps
    // them on the hero (00b5ada0 writes hero +0x21c / +0x220): HeroState.AiRole / AiPartner.

    /// <summary>
    /// Role assignment (exe phase 12, FUN_00869ad0 over FUN_00868a40):
    ///   • every hero gets weight RolesSpread[current role] · (1 + level · ArmyPowerCoefBonusPerHeroLevel) and the
    ///     list is sorted ascending (comparator 00866650 a &lt; b, merge sort FUN_0086f6a0: stable);
    ///   • k = min((heroes + 1) / 3 + 1, list size, heroes), at least 1, heroes are taken from the END of the list
    ///     (the heaviest first) as commanders (role 1);
    ///   • each commander, in that order, keeps its current partner when that hero still has role 2 / 3 and is in the
    ///     remaining list (FUN_00866810), else takes the remaining hero nearest to it (FUN_008668c0: squared distance
    ///     FUN_00a33600 dx² + dy² + (floors · map +0x6c)², strict &lt;, heroes without a map position skipped);
    ///     the partner becomes its collector (2) or supplier (3) and leaves the list;
    ///   • everybody left becomes a freelancer (role 0).
    /// The partner's role is collector or, when the supplier test FUN_00c5af30 holds, supplier (see SupplierTest).
    /// Heroes fixed by SetHeroRoleMode (vf 0x2d4 ∈ {1, 2}, <see cref="HeroState.AiRoleMode"/>) are left out of the
    /// list (00868a40) and get role 0.
    /// GAP-details: the floor factor (map +0x6c) is not traced (taken as 0).
    /// </summary>
    public Dictionary<int, HeroRole> AssignRoles(Engine.Adventure g, List<HeroState> heroes, AdventureAiStats st, AdventureDifficulty diff)
    {
        var list = heroes.Where(h => h.AiRoleMode is not (1 or 2)).OrderBy(h => SpreadWeight(st, diff, RoleOf(h), h)).ToList();
        int k = Math.Max(1, Math.Min(Math.Min((heroes.Count + 1) / 3 + 1, list.Count), heroes.Count));
        var commanders = new List<HeroState>();
        for (int i = 0; i < k && list.Count > 0; i++) { commanders.Add(list[^1]); list.RemoveAt(list.Count - 1); }
        var roles = new Dictionary<int, HeroRole>();
        var partners = new Dictionary<int, int>();
        foreach (var c in commanders)
        {
            var partner = KeptPartner(c, list) ?? NearestHero(c, list);
            roles[c.Id] = HeroRole.Commander;
            if (partner == null) continue;
            partners[c.Id] = partner.Id;
            // 00869ad0: the partner is a supplier when the supplier test (FUN_00c5af30) holds with the roles of the
            // previous assignment (the new roles are only applied after the pass), else a collector.
            roles[partner.Id] = SupplierTest(g, st, partner, c, RoleOf(partner),
                RoleOf(c)) ? HeroRole.Supplier : HeroRole.Collector;
            partners[partner.Id] = c.Id;
            list.Remove(partner);
        }
        foreach (var h in list) roles[h.Id] = HeroRole.Freelancer;
        foreach (var h in heroes)
        {
            h.AiRole = roles.TryGetValue(h.Id, out var r) ? (int)r : 0;
            h.AiPartner = partners.TryGetValue(h.Id, out int p) ? p : -1;
        }
        return roles;
    }

    HeroState? KeptPartner(HeroState c, List<HeroState> list)
    {
        if (RoleOf(c) != HeroRole.Commander || c.AiPartner < 0) return null;
        int pid = c.AiPartner;
        var p = list.FirstOrDefault(x => x.Id == pid);
        return p != null && p.Owner == c.Owner && (HeroRole)p.AiRole is HeroRole.Collector or HeroRole.Supplier ? p : null;
    }

    static HeroState? NearestHero(HeroState c, List<HeroState> list)
    {
        if (c.Garrisoned) return null;
        HeroState? best = null;
        long bestD = 0;
        foreach (var x in list)
        {
            if (x.Garrisoned) continue;
            long dx = x.Pos.X - c.Pos.X, dy = x.Pos.Y - c.Pos.Y, d = dx * dx + dy * dy;
            if (best == null || d < bestD) { best = x; bestD = d; }
        }
        return best;
    }

    /// <summary>
    /// Exe FUN_00868a40 × FUN_004e9a80: RolesSpread[role] (00866670: block +0x22c / +0x230 / +0x234, any other role
    /// +0x238) · (1 + level · ArmyPowerCoefBonusPerHeroLevel), each x87 step chopped to 24 bits (FILD level, FMUL the
    /// float coefficient, FADD the double 1.0 at 00e12e00; then FMUL the role factor).
    /// </summary>
    public static double SpreadWeight(AdventureAiStats st, AdventureDifficulty diff, HeroRole role, HeroState h) =>
        X87.Mul(st.RoleSpread[(int)role - 1], X87.AddExact(X87.Mul(h.Level, diff.ArmyPowerCoefBonusPerHeroLevel), 1.0));

    /// <summary>
    /// The next hero to act (exe FUN_00869770): among the player's heroes not finished this turn, the one with the
    /// lowest <see cref="PrimarySum"/> (strict &lt;: the earlier hero wins ties). A hero that cannot make a step
    /// (<see cref="CanStep"/>, the map object's vf 0x44 at 0x008698ba) is finished instead (FUN_00868640(hero, 0, 1):
    /// <paramref name="finish"/>, then it is done).
    /// </summary>
    public static HeroState? NextHero(Engine.Adventure g, int me, HashSet<int> done, Action<HeroState>? finish = null)
    {
        HeroState? h = null;
        int bestSum = 0;
        foreach (var x in g.S.Heroes)
        {
            // Heroes in a garrison have no map object (world vf 0x100 → null at 0x008698c2) and are not candidates.
            if (!x.Alive || x.Owner != me || done.Contains(x.Id) || x.Garrisoned) continue;
            if (!CanStep(g, x)) { finish?.Invoke(x); done.Add(x.Id); continue; }
            int sum = PrimarySum(g, x);
            if (h == null || sum < bestSum) { h = x; bestSum = sum; }
        }
        return h;
    }

    static readonly (int Dx, int Dy)[] Neighbours = { (0, -1), (0, 1), (-1, 0), (1, 0), (1, -1), (1, 1), (-1, -1), (-1, 1) };

    /// <summary>
    /// The hero's map object can still make a step (CAdvMapHero interface vf 0x44 = 008e5150 → 008db210): the cheapest
    /// step from its cell to one of the eight neighbours (00b5f990 over the offsets at 00f757c8; each the step cost of
    /// hero vf 0x110 with the hero's movement type and today's points left, passability not asked; a cell off the map
    /// costs 0, 00b500f0's invalid-cell exit) starting from 1000, is at most the hero's move points (vf 0xf4, ≥).
    /// </summary>
    public static bool CanStep(Engine.Adventure g, HeroState h)
    {
        int min = 1000;
        var f = g.Map.Floor(h.Pos.Floor);
        foreach (var (dx, dy) in Neighbours)
        {
            var n = new Tile(h.Pos.X + dx, h.Pos.Y + dy, h.Pos.Floor);
            int c = f == null || !f.InBounds(n.X, n.Y) ? 0 : g.StepCost(h, h.Pos, n, h.MovePoints);
            if (c < min) min = c;
        }
        return h.MovePoints >= min;
    }

    /// <summary>
    /// Knowledge + spell power + defence + attack as the hero's own virtual getters return them (0x008698d6: vf 0x1c /
    /// 0x18 / 0x14 / 0x10 = 00b4cd80 / 00b4ccf0 / 00b4ccc0 / 00b4cc50 — worn artifacts with the Edge of Balance swap, Book
    /// of Power, the Dwarven set, the kingdom's Halls of Intrigue and Stronghold grail; the same getters GetHeroStat and
    /// the hero screen use).
    /// </summary>
    public static int PrimarySum(Engine.Adventure g, HeroState h) =>
        g.HeroKnowledge(h) + g.HeroSpellPower(h) + g.HeroDefence(h) + g.HeroAttack(h);

    // ---------------------------------------------------------------- destinations

    /// <summary>A chosen destination (the step command): object, tile, value, cost (+0x18), critical (+0x1c).</summary>
    readonly record struct Destination(int Object, Tile Tile, double Score, int Cost = 0, bool Critical = false);

    /// <summary>
    /// Old-target bonus (exe FUN_00a78940, 0x00a78a67): when the destination is the hero's remembered target the
    /// value becomes ftol(v · SearchOldTargetMultiplier) + 20 for v ≥ 0, ftol((float)v / multiplier) + 20 otherwise
    /// (the multiplier is the float at AI/Adventure +0x204); no random factor is applied then. x87: FILD qword v, FMUL
    /// float (0x00a78a92); negative: FILD qword v, FSTP float (chop), FDIV float (0x00a78a74..0x00a78a85) — chopped.
    /// </summary>
    public static long OldTargetValue(long v, float multiplier) =>
        (v >= 0 ? (long)X87.Mul(v, multiplier) : (long)X87.Div(X87.Chop(v), multiplier)) + 20;

    /// <summary>
    /// Random factor (exe FUN_00a78940, 0x00a78ab7): r = Range(1, SearchBestPositionRandomFactor) inclusive +
    /// 100 − SearchBestPositionRandomFactor, i.e. r ∈ [101 − R, 100]; v &gt; 0 → max(1, ftol(r · v · 0.01f)),
    /// otherwise ftol(v / r · 100). x87: FILD r, FILD qword v, FMULP, FMUL 0.01f (00e15a80) (0x00a78b0a..0x00a78b1a);
    /// FILD qword v, FIDIV r, FMUL 100.0f (00e182c0) (0x00a78af5..0x00a78b03) — each step chopped.
    /// </summary>
    public static long RandomizedValue(long v, int roll, int randomFactor)
    {
        int r = roll + 100 - randomFactor;
        if (v > 0) return Math.Max(1L, (long)X87.Mul(X87.Mul(r, v), 0.01f));
        return r == 0 ? 0 : (long)X87.Mul(X87.Div(v, r), 100f);
    }

    /// <summary>
    /// Distance discount in the destination choice (exe FUN_00a7b630, 0x00a7b9b0): a destination whose state is
    /// positive, or whose state is 0 and value positive, and whose move cost exceeds SearchAverageTerrainCost T
    /// is worth v · T / cost (int64 division), at least 5.
    /// </summary>
    public static long DiscountedValue(int state, long v, int cost, int averageTerrainCost)
    {
        if (!(state > 0 || (state >= 0 && v > 0)) || averageTerrainCost >= cost) return v;
        return Math.Max(5L, v * averageTerrainCost / cost);
    }

    /// <summary>
    /// The choice keeps the best (state, discounted value) pair: a candidate replaces the best only when its state
    /// is higher, or equal with a strictly higher value (FUN_00a7b630 "discarded, %s &lt;= %s" / "new best").
    /// </summary>
    public static bool Better(int state, long value, int bestState, long bestValue) =>
        state > bestState || (state == bestState && value > bestValue);

    /// <summary>
    /// Search limits of the hero's search attempts (exe FUN_0086c010, "Wave spread: search limit = %d"): the first
    /// attempt searches up to 1500 with 6 attempts allowed, a commander / collector / supplier (roles 1..3) up to
    /// RolesSearchNearMaxCost (row +0x14) with 2 attempts; a remembered target raises it to at least its stored cost
    /// + 200 + the hero's move points; when the player is in danger (FUN_00866c30) it is RolesSearchFarMaxCost
    /// (row +0x18) with 1 attempt. Every further attempt doubles the limit, roles 1..3 jump to RolesSearchFarMaxCost.
    /// When all attempts find nothing the hero is finished.
    /// </summary>
    public static List<int> SearchLimits(HeroRole role, AdventureDifficulty diff, int? rememberedCost, int movePoints, bool playerInDanger)
    {
        bool roled = role is HeroRole.Commander or HeroRole.Collector or HeroRole.Supplier;
        int limit = roled ? diff.RolesSearchNearMaxCost : 1500, attempts = roled ? 2 : 6;
        if (rememberedCost is int c) limit = Math.Max(limit, c + 200 + movePoints);
        if (playerInDanger) { limit = diff.RolesSearchFarMaxCost; attempts = 1; }
        var list = new List<int> { limit };
        for (int a = 1; a < attempts; a++)
        {
            limit = roled ? diff.RolesSearchFarMaxCost : limit * 2;
            list.Add(limit);
        }
        return list;
    }

    /// <summary>
    /// "Player in danger" (exe FUN_00866c30): with n towns of which k have a threat (FUN_00c283d0) above
    /// ThreatsTownInDangerThreshold (row +0x70), true when n &lt; 1, k &gt; n − 1, or the player's heroes ≤ k + 1.
    /// </summary>
    public static bool PlayerInDanger(Engine.Adventure g, int me, int endangered = 0)
    {
        int towns = g.TownsOf(me).Count();
        if (towns < 1 || endangered > towns - 1) return true;
        return g.S.Heroes.Count(x => x.Alive && x.Owner == me) <= endangered + 1;
    }

    /// <summary>
    /// The danger map (exe FUN_00872620 into AI +0xc4, an 00c27740 tile map read by the search flood as pf +0xc): with
    /// t = max(0, 004ea5c0(our hero, 2) − 004ea5c0(our hero, 0)), every hero (vf 0xc0, 004e9280) of the players 1..8
    /// playing (vf 0x6c = 1) and not allied to ours (00a85030) floods (00872330: path mode 2 with its own settings
    /// 00ceb190(hero, 2), limit trunc(chop(chop(move points (vf 0xfc) · +0x220) + +0x224)) under a chop control word);
    /// every node adds X − (its cost w2 &gt;&gt; 5) to its tile (vf 0 read, vf 4 write; 0x008725a7..0x008725d3), X = the
    /// enemy's 004ea5c0(enemy, 0) — on a tile whose cell object (+0x10 = 2 / 3) is a town (vf 0x3c) of our player (vf 0xbc)
    /// max(0, 004ea5c0(enemy, 1) − t). No power filter: every enemy hero counts. A node whose cell object has a hero
    /// holder (IAdvMapObject vf 0x54) answering vf 0xc false gets nothing (0x0087259c..0x008725ab → 0x008725dc): the
    /// Sanctuary's holder (vtable 00e7d6d8, vf 0xc = 00412b40 = false); the map garrison's (00e93008, 00412bd0) is true,
    /// other objects have none. GAP-details: the flood is
    /// <see cref="Engine.Adventure.ReachableCosts"/> (mode 2's guard stops as our guard rule); a hero standing in a
    /// town (00872330's start from vf 0x54 → vf 0xc4) is skipped as garrisoned; heroes on another floor are skipped
    /// (the map is per floor of the search).
    /// </summary>
    public static Dictionary<Tile, int> DangerMap(Engine.Adventure g, HeroState h, AdventureAiStats st, AdventureDifficulty diff)
    {
        // Owners are map player numbers; the state's player list holds only the players in the game.
        var team = g.Player(h.Owner)?.Team;
        var map = new Dictionary<Tile, int>();
        long t = Math.Max(0, AiArmyPower(g, st, diff, h.Army.Live(), h, 2) - AiArmyPower(g, st, diff, h.Army.Live(), h, 0));
        var sanctuary = g.Map.Objects.Where(o => o.Kind == ObjectKind.Building && o.Shared.Type == "BUILDING_SANCTUARY")
            .SelectMany(o => o.ActiveTiles.DefaultIfEmpty(o.Pos)).ToHashSet();
        foreach (var x in g.S.Heroes)
        {
            if (!x.Alive || x.Owner < 0 || x.Owner == h.Owner || g.Player(x.Owner)?.Team == team || x.Pos.Floor != h.Pos.Floor || x.Garrisoned) continue;
            int est0 = (int)AiArmyPower(g, st, diff, x.Army.Live(), x, 0);
            long e1 = AiArmyPower(g, st, diff, x.Army.Live(), x, 1) - t;
            int e = (int)(e1 < 0 ? 0 : e1);
            // 00872330: trunc(chop(chop(move points (vf 0xfc) · +0x220) + +0x224)) under an explicit chop control word.
            int reach = (int)X87.Add(X87.Mul(x.MaxMovePoints, (float)st.SearchDangerEnemyMobilityMultiplier), (float)st.SearchDangerEnemyMobilityBonus);
            foreach (var (tile, cost) in g.ReachableCosts(x, reach))
            {
                if (sanctuary.Contains(tile)) continue;
                bool ourTown = g.TownAt(tile) is { } tn && tn.Owner == h.Owner;
                map[tile] = unchecked(map.GetValueOrDefault(tile) + ((ourTown ? e : est0) - (int)((uint)cost >> 5)));
            }
        }
        return map;
    }

    static ulong Mix(params ulong[] parts)
    {
        ulong h = 0x9E3779B97F4A7C15;
        foreach (var p in parts) { h ^= p + 0x9E3779B97F4A7C15 + (h << 6) + (h >> 2); h *= 0xBF58476D1CE4E5B9; }
        return h;
    }

    // ---------------------------------------------------------------- towns and heroes

    /// <summary>The count gates of FUN_0086b0a0 (see <see cref="HireHeroes"/>).</summary>
    public static bool HiringAllowed(Engine.Adventure g, PlayerState me, int heroes, int towns, AdventureDifficulty diff)
    {
        if (heroes >= g.HiringHeroLimit(me)) return false;
        if (heroes >= diff.HireHeroesBase + diff.HireHeroesPerTown * towns) return false;
        return heroes == 0 || ComputerHeroes(g) < diff.HireHeroesGlobalLimit;
    }

    /// <summary>Heroes of all computer players (exe FUN_00866b60: players 1..8 of type 1 that are not human).</summary>
    public static int ComputerHeroes(Engine.Adventure g)
    {
        var computers = g.S.Players.Where(p => p.Alive && !p.Human).Select(p => p.Index).ToHashSet();
        return g.S.Heroes.Count(h => h.Alive && h.Owner >= 0 && computers.Contains(h.Owner));
    }

    /// <summary>
    /// Level-up choice (exe FUN_004e6d30 case 3, "level up" / "selected skill/perk %s (mastery %d, value %d)"): every
    /// offered skill or perk is valued with <see cref="SkillAiValue"/> (the mastery is only logged); the options
    /// whose value is the maximum (the running maximum starts at 0, a value ≥ it joins the list, a higher one first
    /// clears it) are collected in offer order and one of them is taken at random (FUN_008e7840 over [0, n − 1]).
    /// Our option order is skills then perks (the exe offer order is the engine's, not traced here); the random draw
    /// uses the AI's private generator.
    /// </summary>
    void LevelUps(Engine.Adventure g, HeroState h, AdventureAiStats st)
    {
        // Every pending level-up is answered (the exe handles each level-up event, 004e6d30 case 3): a hero given many
        // levels at once (A2C2M4 / A2C3M4: a script's experience gift, more than 16 levels) must not keep any, or its
        // owner's end of turn is refused ("a hero has a pending level-up") and the computer turn never ends. Each
        // accepted choice removes one entry; a refused one stops.
        while (h.Alive && h.PendingLevelUps.Count > 0)
        {
            var offer = h.PendingLevelUps[0];
            var ids = offer.Skills.Select(x => x.SkillId).Concat(offer.Perks).ToList();
            var role = RoleOf(h);
            var best = BestLevelUpOptions(ids.Select(id => SkillAiValue(g, h.Town, role, id)).ToList());
            if (best.Count == 0)
            {
                // Nothing offered (every skill and perk known): the engine applies only the attribute point.
                if (ids.Count > 0 || !Send(g, new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok) break;
                continue;
            }
            var rng = new Rng(Mix(g.S.Rng.S0, (ulong)g.S.Day, (ulong)h.Owner, (ulong)h.Id, (ulong)offer.NewLevel, 0x1E7E1));
            int pick = best[best.Count == 1 ? 0 : rng.Range(0, best.Count - 1)];
            if (!Send(g, new ChooseLevelUpCmd(h.Id, pick) { Player = h.Owner }).Ok) break;
        }
    }

    /// <summary>
    /// The indices FUN_004e6d30 keeps: max starts at 0; v ≥ max (or the list empty) adds the index, v &gt; max first
    /// clears the list and raises max.
    /// </summary>
    public static List<int> BestLevelUpOptions(IReadOnlyList<int> values)
    {
        var list = new List<int>();
        int max = 0;
        for (int i = 0; i < values.Count; i++)
        {
            int v = values[i];
            if (list.Count != 0 && v < max) continue;
            if (v > max) { list.Clear(); max = v; }
            list.Add(i);
        }
        return list;
    }

    /// <summary>
    /// Skill / perk value for a hero (exe FUN_00c5abd0): the skill's AIRacesValues entry for the hero's town type
    /// (hero vf 0x254 = +0x84, TOWN_HEAVEN 3 … TOWN_STRONGHOLD 10; other → −1), by role (hero vf 0x2bc): 1 Commander
    /// → CommanderValue, 2 / 3 → CollectorSupplierValue, 0 (our Freelancer) → FreelancerValue.
    /// </summary>
    public static int SkillAiValue(Engine.Adventure g, string town, HeroRole role, string skill)
    {
        int r = Array.IndexOf(TownTypes, town);
        if (r < 0 || !g.Core.Skills.TryGetValue(skill, out var sd)) return -1;
        int slot = role switch { HeroRole.Commander => 0, HeroRole.Collector or HeroRole.Supplier => 1, _ => 2 };
        return sd.AiRaceValues[3 * r + slot];
    }

    static readonly string[] TownTypes =
        { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    void ResolvePending(Engine.Adventure g, ulong seed)
    {
        // Not stepped: nothing can wait here, so a battle the game would settle is resolved like the others.
        var leave = LeaveBattle;
        LeaveBattle = null;
        try { foreach (var _ in ResolvePendingSteps(g, seed)) { } }
        finally { LeaveBattle = leave; }
    }

    /// <summary>
    /// <see cref="ResolvePending"/> with pauses (<see cref="AiPhase.Within"/>) inside a quick combat. A fight without a
    /// person on either side is not played (exe 00b3ab50, <see cref="InstantCombat"/>); one with a person that nothing
    /// else settles (tools, tests, the network host) runs through <see cref="QuickCombat.ResolveSteps"/>, the same
    /// commands in the same order.
    /// </summary>
    IEnumerable<AiPhase> ResolvePendingSteps(Engine.Adventure g, ulong seed)
    {
        for (int guard = 0; guard < 8 && (g.S.Battle != null || g.S.Choice != null); guard++)
        {
            if (g.S.Battle != null && LeaveBattle?.Invoke(g) == true)
            {
                while (g.S.Battle != null && !g.S.Finished) yield return AiPhase.Battle;
            }
            else if (g.S.Battle != null && InstantCombat.Applies(g))
                Send(g, InstantCombat.Resolve(g, seed + (ulong)guard));   // 00b3ab50: no battle is played
            else if (g.S.Battle != null)
            {
                ResolveBattleCmd? cmd = null;
                foreach (var _ in QuickCombat.ResolveSteps(g, seed + (ulong)guard, BattleAI, x => cmd = x)) yield return AiPhase.Within;
                Send(g, cmd!);
            }
            else if (g.S.Choice is { Kind: "join_free" or "join_paid" } jc)
                AnswerJoin(g, jc);
            else if (g.S.Choice is { } c)
                Send(g, new AnswerChoiceCmd(Accept: true) { Player = g.Current.Index });   // 004e6d30 case 7: "pursues fleeing monster"
        }
    }

    /// <summary>
    /// The join offer of a monster (004e6d30 case 9 → FUN_00cdf1b0(player, hero, monster, cost)): V0 = the hero's
    /// estimate (004eb050, stored as a double); the weakest occupied slot (00b4e980: the lowest stack value 004e9b90
    /// compared as float, strict, the first on ties); then on a world snapshot (world vf 0x98): when the join info
    /// (008dd0d0) says the monster does not fit (its flag +4 clear) that slot is emptied (army vf 0x10(slot, 0)), and
    /// CConvertAndTryJoinRemoveMonstersCmd (00609740, execute 0042be00: the purse test, then the join) runs; Δ = FILD
    /// qword V1 − V0, chopped (0x00cdf391..0x00cdf399). Δ &gt; 100.0 (00e0d608) keeps it ("joined monster"); else the
    /// snapshot is rolled back (vf 8) and CRefuseJoinMonsterCmd (006097c0) is sent with +0x34 = 1, whose execute 0042c030
    /// runs CRemoveJoinMonsterCmd (004356c0 → 0042c0f0) with the cost 009d0910 and the join flag clear: the monster is
    /// removed and nothing joins ("refused to join monster") — no fight, no experience. Our snapshot is a
    /// <see cref="StateCopy"/>; the join with the emptied slot is <c>AnswerChoiceCmd(true, Option: 10 + slot)</c>, the
    /// removal <c>AnswerChoiceCmd(false, Option: 2)</c> (the computer's commands, see Adventure.DoAnswer). GAP-detail: "fits" is our join (every offered stack added to the army,
    /// <see cref="Army"/>.TryAdd), not 008dd0d0's flag decoded field by field.
    /// </summary>
    public void AnswerJoin(Engine.Adventure g, PendingChoice c)
    {
        int me = g.Current.Index;
        if (g.S.Hero(c.Hero) is not { } h) { Send(g, new AnswerChoiceCmd(Accept: true) { Player = me }); return; }
        var st = AdventureAiStats.For(g.Core);
        double v0 = HeroEstimate(g, st, h);
        int weakest = -1;
        float weakestV = 0f;
        for (int i = 0; i < h.Army.Length; i++)
        {
            if (h.Army[i] is not { } s) continue;
            float v = StackValue(g, st, s, h);
            if (weakest == -1 || v < weakestV) { weakest = i; weakestV = v; }
        }
        if (weakest < 0) return;   // 00cdf1b0: no slot → nothing is sent (a hero always has a stack)
        var trial = h.Army.Select(s => s == null ? null : new Stack(s.Creature, s.Count)).ToArray();
        bool fits = c.Creatures.Where(s => s.Count > 0).All(s => trial.TryAdd(s.Creature, s.Count));
        var accept = new AnswerChoiceCmd(Accept: true, Option: fits ? 0 : 10 + weakest) { Player = me };
        var sim = g.Simulation(StateCopy.Of(g.S));
        sim.Apply(accept);
        double d = sim.S.Hero(h.Id) is { Alive: true } sh ? X87.AddExact(HeroEstimate(sim, st, sh), -v0) : 0.0;
        if (d > 100.0) Send(g, accept);
        else Send(g, new AnswerChoiceCmd(Accept: false, Option: 2) { Player = me });
    }
}
