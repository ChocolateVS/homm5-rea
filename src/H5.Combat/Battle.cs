using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

/// <summary>
/// The authoritative combat rules engine. Wraps a <see cref="BattleState"/> and mutates it in response to
/// commands; every mutation is reported as <see cref="BattleEvent"/>s. Deterministic given the state
/// (including its RNG) and the command sequence. Not thread-safe; one instance per battle.
/// </summary>
public sealed partial class Battle
{
    public BattleState S { get; }
    public BattleState State => S;
    public GameDatabase Db { get; }
    RpgStats Stats => Db.Stats;
    /// <summary>
    /// A copy an AI or a query plays commands on (not a real battle): an automatic war machine of a human side then waits
    /// as a decision point instead of thinking inside the battle (<see cref="AutoMachineTurn"/>), so a think does not nest
    /// another think per simulated command.
    /// </summary>
    internal bool InThink { get; init; }
    internal List<BattleEvent> _ev = new();
    const double Eps = 1e-9;

    public Battle(GameDatabase db, BattleState state)
    {
        Db = db;
        S = state;
        foreach (var u in S.Units) if (u.MaxHealthCache == 0) u.MaxHealthCache = u.BaseHealth;
    }

    void Emit(BattleEvent e) => _ev.Add(e);

    /// <summary>
    /// Begins the battle: if both sides already finished tactics (or tactics was skipped) combat starts
    /// immediately. Returns the opening events.
    /// </summary>
    public List<BattleEvent> Begin()
    {
        _ev = new List<BattleEvent>();
        if (S.Phase == BattlePhase.Tactics && S.TacticsDone[0] && S.TacticsDone[1]) StartCombat();
        else if (S.Phase == BattlePhase.Tactics) Emit(new PhaseChanged(BattlePhase.Tactics));
        return _ev;
    }

    public ApplyResult Apply(BattleCommand cmd)
    {
        if (S.Phase == BattlePhase.Finished) return ApplyResult.Reject("battle is over");
        Recorder?.BeforeApply(this);
        _ev = new List<BattleEvent>();
        _momentDepth = 0;   // a moment never spans commands (Unit.DiedOrder)
        string? err = cmd switch
        {
            DeployCmd c => DoDeploy(c),
            EndTacticsCmd c => DoEndTactics(c),
            ReserveCmd c => DoReserve(c),
            SplitStackCmd c => DoSplitStack(c),
            AutoplaceCmd c => DoAutoplace(c),
            SurrenderCmd c => DoSurrender(c),
            SetDuelArmyCmd c => DoSetDuelArmy(c),
            AcceptDuelArmyCmd c => DoAcceptDuelArmy(c),
            AutoCombatCmd c => DoAutoCombat(c),
            TimeoutCmd c => DoTimeout(c),
            _ when S.Phase != BattlePhase.Combat => "not in combat phase",
            MoveCmd c => DoMove(c),
            AttackCmd c => DoAttack(c),
            ShootCmd c => DoShoot(c),
            WaitCmd c => DoWait(c),
            DefendCmd c => DoDefend(c),
            CastSpellCmd c => DoCast(c),
            UseAbilityCmd c => DoAbility(c),
            HeroAttackCmd c => DoHeroAttack(c),
            _ => "unknown command",
        };
        if (err != null) return ApplyResult.Reject(err);
        Recorder?.Applied(this, cmd, _scriptCast);
        return new ApplyResult { Ok = true, Events = _ev };
    }

    /// <summary>The combat replay recorder of this battle (CReplayBattleSaver's place, combat +0x188), or null.</summary>
    public IBattleRecorder? Recorder { get; set; }

    /// <summary>Which side currently controls a unit (Puppet Master / Seduction can change it).</summary>
    public int Controller(Unit u)
    {
        if (u.GetEffect("SPELL_HYPNOTIZE") is { } h) return h.SourceSide;
        if (u.GetEffect(H5.Combat.Fx.Seduced) is { } sd) return sd.SourceSide;
        return u.Side;
    }

    /// <summary>The side expected to issue the next command (null when waiting on tactics from both or finished).</summary>
    public int? SideToAct
    {
        get
        {
            if (S.Phase != BattlePhase.Combat || S.Active is not int a) return null;
            return Actor.IsHero(a) ? Actor.HeroSide(a) : Controller(S.Unit(a)!);
        }
    }

    // ------------------------------------------------------------------ tactics

    public (int MinX, int MaxX) DeployZone(int side) =>
        side == 0 ? (0, S.DeployColumns0 - 1) : (S.Width - S.DeployColumns1, S.Width - 1);

    string? DoDeploy(DeployCmd c)
    {
        if (S.Phase != BattlePhase.Tactics) return "not in tactics phase";
        if (S.TacticsDone[c.Side]) return "tactics already finished";
        var u = S.Unit(c.UnitId);
        if (u == null || u.Side != c.Side || !(u.Alive || u.Reserve) || u.IsWarMachine) return "invalid unit";
        var (minX, maxX) = DeployZone(c.Side);
        foreach (var cell in u.CellsAt(c.Cell))
        {
            if (!S.InBounds(cell) || cell.X < minX || cell.X > maxX) return "outside deployment zone";
            if (S.Obstacles.Contains(cell)) return "blocked by obstacle";
        }
        // Friendly stacks under the new footprint go back to the army bar (exe FUN_005779d0 → FUN_00576cd0).
        var others = S.Units.Where(o => o.Alive && o.Id != u.Id && !o.IsWarMachine && u.CellsAt(c.Cell).Any(o.Occupies)).ToList();
        if (others.Any(o => o.Side != u.Side || o.IsObject)) return "cell occupied";
        u.Reserve = false;
        u.Pos = u.StartPos = c.Cell;
        Emit(new Deployed(u.Id, u.Pos));
        foreach (var o in others) { o.Reserve = true; Emit(new Reserved(o.Id)); }
        return null;
    }

    string? DoAutoCombat(AutoCombatCmd c)
    {
        if (c.Side is not (0 or 1)) return "bad side";
        if ((S.AutoCombat?[c.Side] ?? false) == c.On) return null;
        S.AutoCombat ??= new[] { false, false };
        S.AutoCombat[c.Side] = c.On;
        // Auto combat off while a machine or tower of the side waits for the AI only because of it: the turn goes on as
        // it would have without auto combat (Battle.AiDrivesMachine; a machine with its perk then waits for the player).
        if (!c.On && S.Phase == BattlePhase.Combat && S.Active is int a && !Actor.IsHero(a) && S.Unit(a) is { } u
            && u.Side == c.Side && u.Alive && !AiDrivesMachine(u))
        {
            bool waits = u.IsWarMachine ? WarMachineTurn(u) : !u.IsObject || TowerAwaitsAi(u);
            if (!waits && u.IsObject) ObjectTurn(u);
            if (!waits && S.Phase == BattlePhase.Combat) AdvanceUntilDecision();
        }
        return null;
    }

    string? DoEndTactics(EndTacticsCmd c)
    {
        if (S.Phase != BattlePhase.Tactics) return "not in tactics phase";
        if (TacticsStacks(c.Side).Any() && !S.LivingOf(c.Side).Any(u => !u.IsWarMachine && !u.IsObject))
            return "no creatures placed";
        EndTacticsOf(c.Side);
        return null;
    }

    void EndTacticsOf(int side)
    {
        S.TacticsDone[side] = true;
        if (!S.MidBattleTactics) TacticsArrangement.Save(S, side);
        if (S.TacticsDone[0] && S.TacticsDone[1])
        {
            if (S.MidBattleTactics) EndMidBattleTactics();   // a triple-duel army placed mid-battle (TripleDuel.cs)
            else StartCombat();
        }
    }

    /// <summary>A combat hero's first ATB (ctor 00bc2010 over the base roll 00a73e70).</summary>
    void StartAtb(HeroState h)
    {
        if (!h.Present) return;
        // The base ctor's draw (00a73e70: battle RNG vf 8(0, 0.25f)), then Swift Mind (vf 0x174(0x9b) > 0, 00bc2010):
        // clamp(chop(atb + RPGStats +0x6bc), 0, 1.25f) (FADD float, 00465610 / 00465640).
        float atb = S.Rng.RangeX87(0f, 0.25f);
        if (h.HasPerk(Sk.SwiftMind))
            atb = Math.Clamp(X87.Add(atb, (float)Stats.Get("combat/HeroSkills/Runemage/QuicknessOfMind_InitiativeBonus", 0.25)), 0f, 1.25f);
        h.Atb = atb;
        // Offender (combat hero ctor 00bc2010: HasSpecialization(0x4a) → flag +0x100, ATB set to 0x3f7ff972 through
        // FUN_00a2d6a0): the hero acts first; the flag also switches its log entries (CombatScreen).
        if (h.Specialization == "HERO_SPEC_OFFENDER") h.Atb = BitConverter.Int32BitsToSingle(0x3f7ff972);
    }

    /// <summary>
    /// The units' constructor draws (unit base ctor 00a73e70: battle RNG vf 8(0, 0.25f) = 008c04e0; the hero's 00bc2010
    /// on top, <see cref="StartAtb"/>) in the exe's creation order, for every battle but the triple duel (StartCombat).
    /// Nothing else draws between the loader and the end of the placement, so they are all taken here.
    /// <para>The loaders (arena and obstacles 008547a0 first, then the two armies 004dcdb0): the plain ones
    /// (00853e70, 00854aa0; 00854c30 / 00855b60 / 00856460 with the attacker's hero only; 00854e10 with the defender's
    /// through 00853cb0) call the hero set-up 00c56b90 for the attacker (flag 1), then the defender (flag 0); the town
    /// ones (00855d70 → 008556a0, 00855790 → 00855730) first run the defender's set-up — the buildings (00855080 →
    /// 008543c0 → ctor 00bfe590, in the arena's record order, after the moat's mine draws 0085c7f0), the defender's
    /// 00c56b90, the Guard Post stack (00853f90 → 00c56750) — and then the attacker's 00c56b90.</para>
    /// <para>00c56b90: the combat hero (00bc2010), then its war machines 00c551f0 → 00a760b0 over the hero's list
    /// (vf 0x64 = hero +0x11c, four slots indexed by machine type − 1, hero vf 0x68 = 00b571d0: Ballista, Catapult,
    /// First Aid Tent, Ammo Cart).</para>
    /// <para>The creature stacks are not made there: when both armies are placed (loader tail 00853dd0 → army vf 0x44 =
    /// 004d95b0 → vf 0xd0 = 004d9400) the attacker's army (combat vf 0x84(1)), then the defender's, runs vf 0x128 =
    /// 004dc0d0, which walks its placement records (army +0x68, appended in army-slot order by 004db990) from the LAST
    /// to the first and creates a unit (008abe00 → 008ab890) for each placed one.</para>
    /// </summary>
    internal void CtorDraws()
    {
        var drawn = new HashSet<Unit>(ReferenceEqualityComparer.Instance);
        void Draw(Unit u) { if (drawn.Add(u)) u.Atb = S.Rng.RangeX87(0f, 0.25f); }
        static int MachineType(Unit u) => u.CreatureId switch
        {
            "WAR_MACHINE_BALLISTA" => 1, "WAR_MACHINE_CATAPULT" => 2, "WAR_MACHINE_FIRST_AID_TENT" => 3, "WAR_MACHINE_AMMO_CART" => 4, _ => 5,
        };
        void Hero(int side)
        {
            StartAtb(S.Heroes[side]);
            foreach (var m in S.Units.Where(u => u.Side == side && u.IsWarMachine).OrderBy(MachineType).ToList()) Draw(m);
        }
        void Stacks(int side)
        {
            for (int i = S.Units.Count - 1; i >= 0; i--)
                if (S.Units[i] is { Kind: UnitKind.Creature, Removed: false } u && u.Side == side) Draw(u);
        }
        if (S.Siege != null)
        {
            foreach (var o in S.Units.Where(u => u.IsObject).ToList())
            {
                Draw(o);
                // 00bfe590 after the base ctor's draw: ATB 0, then for a building with its shooter (+0xd0) 0.99 BIG_TOWER,
                // 0.98 RIGHT_TOWER, else (LEFT_TOWER) 0.97 (00bfea53..00bfea88) — the towers act at once, big, right, left.
                if (IsSiegeTower(o))
                    o.Atb = BitConverter.Int32BitsToSingle(o.CreatureId switch
                    {
                        "SIEGE_BIG_TOWER" => 0x3f7d70a4, "SIEGE_RIGHT_TOWER" => 0x3f7ae148, _ => 0x3f7851ec,
                    });
            }
            Hero(1);
            foreach (var g in S.Units.Where(u => u.GuardPost).ToList()) Draw(g);
            Hero(0);
        }
        else
        {
            Hero(0);
            Hero(1);
        }
        Stacks(0);
        Stacks(1);
        // Anything else on the field (no exe counterpart among the loaders above) keeps the old unit-order draw.
        foreach (var u in S.Units.Where(u => !u.Removed).ToList()) Draw(u);
    }

    void StartCombat()
    {
        S.Phase = BattlePhase.Combat;
        // Stacks left in the army bar sit the battle out (exe FUN_00541fa0 sends only the placed entries).
        foreach (var u in S.Units) if (u.Reserve) u.Removed = true;
        Emit(new PhaseChanged(BattlePhase.Combat));
        if (S.Triple == null)
        {
            foreach (var u in S.Units) u.StartPos = u.Pos;
            CtorDraws();
        }
        else
        {
            // Triple duel: every pair's armies are built with the battle (CDuelCombatCmd 00a77b10 → loader 008560a0), pair
            // by pair (00853e70), and each unit and hero draws its ATB in its constructor (00a73e70; hero 00bc2010) as it
            // is built: 00c56b90 for the left army (flag 1: column 1), then for the right one, each building its hero
            // (00bc2010) before its stacks (00c551f0 per slot). The stored armies keep these rolls until they take the field.
            foreach (var u in S.Units) u.StartPos = u.Pos;
            int pairs = Math.Max(Triple(0)?.Armies.Count ?? 0, Triple(1)?.Armies.Count ?? 0);
            for (int i = 0; i < pairs; i++)
                for (int side = 0; side < 2; side++)
                {
                    if (Triple(side) is not { } t || i >= t.Armies.Count) continue;
                    bool field = i == t.Current;
                    var hero = field ? S.Heroes[side] : t.Armies[i].Hero;
                    if (hero != null) StartAtb(hero);
                    foreach (var u in field ? S.Units.Where(u => u.Side == side).ToList() : t.Armies[i].Units)
                        u.Atb = S.Rng.RangeX87(0f, 0.25f);
                }
        }
        CombatStartEffects();
        SpecCombatStart();
        RemoteControlAtStart();
        AdvanceUntilDecision();
    }

    string? DoSurrender(SurrenderCmd c)
    {
        // H5_Game.exe CCombatArmy::CanRetreat (FUN_004d9e20) gates both flee and surrender.
        if (RetreatRefusal(c.Side, c.PayRansom) is var refusal && refusal != 0) return $"cannot retreat (reason {refusal})";
        S.Heroes[c.Side].Fled = true;
        EndBattle(1 - c.Side, c.PayRansom ? "surrender" : "fled");
        return null;
    }

    // ------------------------------------------------------------------ ATB / turn flow

    IEnumerable<int> Actors()
    {
        foreach (var u in S.Units)
            if (u.Alive && (!u.IsObject || u.BaseInitiative > 0)) yield return u.Id;
        for (int side = 0; side < 2; side++)
            if (S.Heroes[side].Present && !S.Heroes[side].Fled) yield return Actor.Hero(side);
    }

    double GetAtb(int actor) => Actor.IsHero(actor) ? S.Heroes[Actor.HeroSide(actor)].Atb : S.Unit(actor)!.Atb;

    void SetAtb(int actor, double v, bool emit = true)
    {
        if (Actor.IsHero(actor)) S.Heroes[Actor.HeroSide(actor)].Atb = v; else S.Unit(actor)!.Atb = v;
        if (emit) Emit(new AtbChanged(actor, v));
    }

    void AddAtb(int actor, double delta, double cap = 1)
    {
        double v = Math.Min(cap, GetAtb(actor) + delta);
        SetAtb(actor, v);
    }

    /// <summary>Advance battle time to the next actor, resolving automatic turns, until a player decision is needed.</summary>
    void AdvanceUntilDecision()
    {
        for (int guard = 0; guard < 10000; guard++)
        {
            if (CheckEnd()) return;
            if (TripleForcedSwitch())
            {
                if (S.Phase != BattlePhase.Combat) return;   // the new army places first
                continue;
            }
            int? next = AdvanceTimeToNextActor();
            if (next == null) { EndBattle(null, "no actors"); return; }
            int actor = next.Value;
            S.Active = actor;
            S.TurnArmy = Actor.IsHero(actor) ? Actor.HeroSide(actor) : S.Unit(actor)!.Side;   // exe CCombat +0x170 (FUN_00af5930)
            S.TurnCounter++;
            Emit(new TurnStarted(actor, S.Time));
            if (BeginTurn(actor)) return;      // needs a command
            if (S.Phase == BattlePhase.Finished) return;
        }
        EndBattle(null, "turn limit");
    }

    /// <summary>The exe's float-ATB-on-integer-clock turn order (FUN_00af5930; <see cref="NextActorOnTheClock"/>).</summary>
    internal int? AdvanceTimeToNextActor() => NextActorOnTheClock();

    void ExpireEffects()
    {
        foreach (var u in S.Units)
        {
            for (int i = u.Effects.Count - 1; i >= 0; i--)
                if (u.Effects[i].Remaining <= Eps || u.Effects[i].Actions == 0)
                    RemoveEffectAt(u, i);
        }
        for (int i = S.Fields.Count - 1; i >= 0; i--)
            if (S.Fields[i].Remaining <= Eps)
            {
                var f = S.Fields[i];
                S.Fields.RemoveAt(i);
                Emit(new FieldChanged(f.Id, f.Kind, f.Cells, true));
                if (f.Kind is "PACK_DIVE" or "BATTLE_DIVE") ResolveDive(f);
            }
    }

    void RemoveEffectAt(Unit u, int index)
    {
        var e = u.Effects[index];
        u.Effects.RemoveAt(index);
        Emit(new EffectRemoved(u.Id, e.Id));
        if (e.Id is H5.Combat.Fx.BearRoar or H5.Combat.Fx.ResurrectionPenalty) RefreshHealth(u);
    }

    public void RemoveEffect(Unit u, string id)
    {
        int i = u.Effects.FindIndex(e => e.Id == id);
        if (i >= 0) RemoveEffectAt(u, i);
    }

    /// <summary>Adds or refreshes an effect. Re-casting refreshes duration/value instead of stacking (p.304).</summary>
    public Effect AddEffect(Unit u, Effect e)
    {
        int i = u.Effects.FindIndex(x => x.Id == e.Id);
        if (e.Duration <= 0) e.Duration = e.Remaining;
        if (i >= 0) u.Effects[i] = e; else u.Effects.Add(e);
        Emit(new EffectAdded(u.Id, e.Id, double.IsPositiveInfinity(e.Remaining) ? -1 : e.Remaining, e.Value));
        BondOfLightCopy(u, e);
        if (e.Id == H5.Combat.Fx.ResurrectionPenalty) PenaltyHealthRefresh(u);
        else if (e.Id == H5.Combat.Fx.BearRoar) RefreshHealth(u);
        return e;
    }

    /// <summary>Morale roll (exe 00a6b8f0 bad / 00a6ba00 good): |morale| clamped to 5; succeeds iff the battle RNG's
    /// inclusive Range(1,100) is below 10·|morale|, i.e. (10·|m| − 1) % (9 % at ±1, 49 % at ±5).</summary>
    internal bool MoraleRoll(int morale) => S.Rng.Range(1, 100) < 10 * Math.Min(5, Math.Abs(morale));

    /// <summary>Start-of-turn processing. Returns true if the actor needs a command.</summary>
    bool BeginTurn(int actor)
    {
        if (Actor.IsHero(actor)) return true;
        var u = S.Unit(actor)!;

        u.RetaliationsLeft = HasAbilityNow(u, Ab.UnlimitedRetaliation) ? int.MaxValue : 1;
        u.Defending = false;
        u.AgilityCells = 0;   // exe FUN_008a6c40: SPELL_ABILITY_AGILITY is removed when the creature's turn begins
        u.AbilityUses.Remove(RuneTurnKey);   // exe FUN_008a6c40 → FUN_00a6e400 → FUN_00989130(1) (sweep 13)
        RemoveEffect(u, H5.Combat.Fx.TakeRoots);
        RemoveEffect(u, NecromancersDebuff);   // exe 008a6c40: lasts until the stack's next turn start
        // Mountain King: the hero's creatures get MountainKing_ActiveRune (Rune of Thunderclap) refreshed at the
        // start of each of their turns (exe FUN_008a6c40).
        if (u.Kind == UnitKind.Creature && HeroOf(u) is { Present: true, Specialization: "HERO_SPEC_MOUNTAIN_KING" })
            Rune(Stats.Str("combat/HeroSpecializations/Runemage/MountainKing_ActiveRune", "SPELL_RUNE_OF_STUNNING"), u);

        // exe FUN_00bbcb40: the unit's vf 0xd8 turn start (above), then FUN_00bbc8e0 (Battle.Sweep18.cs), then the action
        // only while the ATB is still ≥ 1 (a gated stack arriving has it reset).
        bool gated = ExeTurnStartTail(u);
        StartOfTurnDamage(u);
        if (!u.Alive) { CheckEnd(); return false; }
        if (BattleDiveTurnStart(u)) return false;   // exe FUN_00bbc8e0 → FUN_00bbc510: a pending Battle Dive finishes
        if (gated) { Emit(new TurnSkipped(u.Id, "gating")); FinishTurn(u, GetAtb(u.Id), allowMorale: false); return false; }

        if (u.HasEffect("SPELL_BLIND") || u.HasEffect(H5.Combat.Fx.Sleep) || u.HasEffect(H5.Combat.Fx.Stunned) || u.HasEffect(H5.Combat.Fx.Sabotaged) || u.HasEffect(FxDiving))
        {
            Emit(new TurnSkipped(u.Id, u.HasEffect("SPELL_BLIND") ? "blind" : u.HasEffect(H5.Combat.Fx.Sleep) ? "asleep" : u.HasEffect(FxDiving) ? "diving" : "stunned"));
            RemoveEffect(u, H5.Combat.Fx.Stunned);
            RemoveEffect(u, H5.Combat.Fx.Sabotaged);
            FinishTurn(u, 0, allowMorale: false);
            return false;
        }

        // Bad morale is rolled when the gauge crosses 1.0 in the clock tick, not here (ReadyHook, Battle.Sweep17.cs).

        if (u.IsWarMachine) return WarMachineTurn(u);
        // A siege tower always plays itself (00af2c60 → 00bbcb40 kind 4: the combat AI's think picks its shot) — a human
        // defender's tower too; a computer side's tower waits for that side's AI (TowerAwaitsAi).
        if (IsSiegeTower(u) && !S.AiControlled[u.Side] && !S.Simulated) return AutoMachineTurn(u);
        if (u.IsObject) { if (TowerAwaitsAi(u)) return true; ObjectTurn(u); return false; }

        if (u.GetEffect("SPELL_BERSERK") is { } frenzy)
        {
            AutoBerserkAttack(u, anySide: true);
            frenzy.Actions--;
            if (u.Alive) FinishTurn(u, 0);
            else AdvanceUntilDecisionTail();
            return false;
        }
        if (u.HasEffect(H5.Combat.Fx.Feared))
        {
            RemoveEffect(u, H5.Combat.Fx.Feared);
        }
        return true;
    }

    void AdvanceUntilDecisionTail() { S.Active = null; }

    /// <summary>Ends the current unit's turn: action-limited effects tick, ATB resets, good morale may trigger.</summary>
    void FinishTurn(Unit u, double atbReset, bool allowMorale = true, bool continueFlow = false)
    {
        u.HasActed = true;
        for (int i = u.Effects.Count - 1; i >= 0; i--)
        {
            var e = u.Effects[i];
            if (TurnStartCounted(e.Id)) continue;   // counted at the turn start (FUN_00bbc8e0 / 00bbb900, sweep 18)
            if (e.Actions > 0) e.Actions--;
            if (e.Actions == 0) RemoveEffectAt(u, i);
        }
        EndOfTurnFieldDamage(u);
        double reset = atbReset;
        if (u.Alive && allowMorale && reset < 0.5)
        {
            int morale = MoraleOf(u);
            if (morale > 0 && MoraleRoll(morale))
            {
                reset = Stats.Get("combat/LuckAndMorale/GoodMorale_ATBValue", 0.5);
                Emit(new MoraleProc(u.Id, true));
                RageEvent(u, "BattleElation");
                EmpathyOnMorale(u, good: true);
            }
        }
        if (u.Alive) SetAtb(u.Id, reset);
        S.Active = null;
    }

    /// <summary>Called by every command handler once the actor's action is done.</summary>
    void EndAction(int actor, double atbReset, bool allowMorale = true)
    {
        if (Actor.IsHero(actor))
        {
            SetAtb(actor, atbReset);
            S.Active = null;
        }
        else
        {
            var u = S.Unit(actor)!;
            if (u.Alive) FinishTurn(u, atbReset, allowMorale);
            else S.Active = null;
        }
        if (S.Phase == BattlePhase.Combat) AdvanceUntilDecision();
    }

    /// <summary>
    /// CCombat +0x144 (set by vf 0xd0 = 00af1960 from EnableAutoFinish's command 004e04f0, read by vf 0xcc = 00af7ee0):
    /// while off, the end check 00af4f40 leaves a combat whose side has no army running — the script ends it (Finish:
    /// the finish 00af6680 with that winner; Break: <see cref="Break"/>). Not part of the state: combat scripts run in
    /// single player only and are not saved.
    /// </summary>
    public bool AutoFinish { get; set; } = true;

    /// <summary>
    /// Break (005673f0's sibling 00567660 → ICombatArena vf 4 = 00552980): CCloseCombat (vtable 00e17ed8, execute 004e0f10)
    /// with no player — last_combat_duration, each side's player gives up the combat (vf 0x88 = 004fdb00 clears player
    /// +8). The finish 00af6680 (combat vf 0xdc: winner vf 0xe0, the result records 00af19a0, the armies written back) is
    /// not run: the combat closes without a winner and without a result.
    /// </summary>
    public void Break() => EndBattle(null, BreakReason);

    /// <summary>The end reason of a combat a script closed with Break: no result is applied.</summary>
    public const string BreakReason = "break";

    internal bool CheckEnd()
    {
        if (S.Phase == BattlePhase.Finished) return true;
        if (!AutoFinish) return false;   // 00af4f40: vf 0xcc
        // Triple duel: a side is beaten only when no duel army is left (army vf 0xe8 = 004d8b00 in the end check 00af4f40).
        bool alive0 = S.Triple != null ? !SideDefeated(0) : SideHasArmy(0), alive1 = S.Triple != null ? !SideDefeated(1) : SideHasArmy(1);
        if (alive0 && alive1) return false;
        // Mutual destruction (exe FUN_00af2380 from the end check FUN_00af4f40): the army whose stack was given the
        // current turn (CCombat +0x170), else the attacker (+0x8c, vf 0x84(1)).
        int? winner = alive0 ? 0 : alive1 ? 1 : S.TurnArmy ?? 0;
        EndBattle(winner, "army destroyed");
        return true;
    }

    // Units under enemy mind control still count for their owner (control ends with the effect).
    bool SideHasArmy(int side) => S.Units.Any(u => u.Alive && u.Kind == UnitKind.Creature && u.Side == side && !u.IsClone);

    void EndBattle(int? winner, string reason)
    {
        if (S.Phase == BattlePhase.Finished) return;
        S.Phase = BattlePhase.Finished;
        S.Winner = winner;
        S.EndReason = reason;
        S.Active = null;
        Emit(new BattleEnded(winner, reason));
    }

    // ------------------------------------------------------------------ validation helpers

    string? CheckActive(BattleCommand c, int unitId, out Unit u)
    {
        u = null!;
        if (S.Active != unitId) return "not this unit's turn";
        var unit = S.Unit(unitId);
        if (unit == null || !unit.Alive) return "invalid unit";
        if (Controller(unit) != c.Side) return "not your unit";
        u = unit;
        return null;
    }

    string? CheckHeroActive(BattleCommand c, out HeroState h)
    {
        h = S.Heroes[Math.Clamp(c.Side, 0, 1)];
        if (S.Active != Actor.Hero(c.Side)) return "not your hero's turn";
        if (!h.Present || h.Fled) return "no hero";
        return null;
    }

    // ------------------------------------------------------------------ simple actions

    string? DoWait(WaitCmd c)
    {
        if (Actor.IsHero(c.ActorId))
        {
            if (CheckHeroActive(c, out _) is { } e) return e;
            Emit(new Waited(c.ActorId));
            EndAction(c.ActorId, 0.5, false);
            return null;
        }
        if (CheckActive(c, c.ActorId, out var u) is { } err) return err;
        Emit(new Waited(u.Id));
        RageEvent(u, "WaitRP", action: true);
        // Take Roots also triggers on Wait (p.181).
        if (u.Has(Ab.TakeRoots)) AddEffect(u, new Effect { Id = H5.Combat.Fx.TakeRoots, Positive = true, Dispellable = false });
        EndAction(u.Id, 0.5, allowMorale: false);
        return null;
    }

    /// <summary>The unit side of the Defend handler (exe FUN_008a6be0): posture, Preparation, Blood Rage, Take Roots.</summary>
    void DefendEffects(Unit u)
    {
        u.Defending = true;
        if (HeroOf(u).HasPerk(Sk.Preparation)) AddEffect(u, new Effect { Id = PreparationEffect, Positive = true, Dispellable = false });   // exe 008a65e0
        Emit(new Defended(u.Id));
        RageEvent(u, "DefendRP", action: true);
        if (u.Has(Ab.TakeRoots)) AddEffect(u, new Effect { Id = H5.Combat.Fx.TakeRoots, Positive = true, Dispellable = false });
    }

    string? DoDefend(DefendCmd c)
    {
        if (Actor.IsHero(c.ActorId))
        {
            if (CheckHeroActive(c, out _) is { } e) return e;
            Emit(new Defended(c.ActorId));
            EndAction(c.ActorId, 0, false);
            return null;
        }
        if (CheckActive(c, c.ActorId, out var u) is { } err) return err;
        if (IsSiegeTower(u)) return DoTowerCommand(u, null);   // a computer side's tower: "Chose defend" ends its turn
        // A war machine's defend (unit vf 0x204 = the base 00a6b420, not the creature's 008a6be0): the turn ends and the
        // log gets its line; no defending posture, Preparation, rage or Take Roots.
        if (u.IsWarMachine) { Emit(new Defended(u.Id)); EndAction(u.Id, 0); return null; }
        DefendEffects(u);
        EndAction(u.Id, 0);
        return null;
    }
}
