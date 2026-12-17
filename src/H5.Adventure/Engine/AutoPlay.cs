using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Combat;
using H5.Core.Data;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.Engine;

/// <summary>Resolves the pending adventure battle by letting the combat AI play both sides ("quick combat").</summary>
public static class QuickCombat
{
    public static ResolveBattleCmd Resolve(Adventure game, ulong seed, IBattleAI? ai = null)
    {
        ResolveBattleCmd? cmd = null;
        foreach (var _ in ResolveSteps(game, seed, ai, c => cmd = c)) { }
        return cmd!;
    }

    /// <summary>
    /// <see cref="Resolve"/> in steps (<see cref="BattleRunner.RunToEndSteps"/>): the same battle, spread over as many
    /// calls as the caller wants; the command goes to <paramref name="done"/> at the end (the finished battle first to
    /// <paramref name="fought"/>: the quick combat results screen shows its losses).
    /// </summary>
    public static IEnumerable<bool> ResolveSteps(Adventure game, ulong seed, IBattleAI? ai, Action<ResolveBattleCmd> done, Action<Battle>? fought = null)
    {
        ai ??= new GreedyBattleAI { MaxCandidates = 12 };
        // The original combat AI picks its Difficulty* row from the game difficulty and whether the side is human.
        if (ai is H5.Combat.AI.OriginalBattleAI o) ai = o.For(game.S.Difficulty, HumanSides(game), RuneMoneyValues(game));
        var state = game.CreatePendingBattle(seed, simulated: true);
        var battle = new Battle(game.Core, state);
        var scripts = game.BattleScripts?.Invoke(battle);
        if (scripts == null) battle.Begin();
        foreach (var step in BattleRunner.RunToEndSteps(battle, ai, ai, new List<BattleEvent>(), scripts: scripts)) yield return step;
        fought?.Invoke(battle);
        List<ArmySlot> Survivors(int side) => TacticsArrangement.Survivors(state, side);
        int winner = state.Winner ?? 1;
        done(new ResolveBattleCmd(winner, Survivors(0), Survivors(1), AttackerFled: winner == 1 && state.EndReason is "fled" or "surrender")
        { Player = game.Current.Index, HeroMana = state.Heroes.Select(h => h.Mana).ToArray(), ResourcesSpent = state.Heroes.SelectMany(h => h.ResourcesSpent).ToArray(), WandCharges = state.Heroes.Select(h => h.Wands.Select(w => w.Charges).ToArray()).ToArray(), EndReason = state.EndReason ?? "", AttackerOutcome = TacticsArrangement.Outcome(state, 0), DefenderOutcome = TacticsArrangement.Outcome(state, 1), Kills = state.Kills, WinnerDefeated = state.WinnerDefeated });
    }

    /// <summary>
    /// Per side of the pending battle, the side's player's money estimations for the combat AI's rune purchase test
    /// (combat army vf 0x140 = FUN_004db230: outside a simulation, a side with a player computes the AI money values
    /// FUN_00a31e50 / FUN_00a325b0 at the first request and keeps them for the battle; the adventure state does not
    /// change during the battle, so they are taken at its start). Null for a side without a player (0.0 each).
    /// </summary>
    public static double[]?[] RuneMoneyValues(Adventure game)
    {
        var pb = game.S.Battle!;
        var st = AI.AdventureAiStats.Load(game.Core);
        double[]? Of(int owner) => owner >= 0 && owner < game.S.Players.Count ? AI.OriginalAdventureAI.MoneyValues(game, st, owner).Values : null;
        int def = pb.VirtualTown is { } vt ? vt.Owner : pb.DefenderHero >= 0 && game.S.Hero(pb.DefenderHero) is { } dh ? dh.Owner
            : pb.DefenderCaravan >= 0 ? pb.DefenderCaravanOwner
            : pb.DefenderObject >= 0 && game.S.Town(pb.DefenderObject) is { } t ? t.Owner : -1;
        return new[] { Of(game.S.Hero(pb.AttackerHero)?.Owner ?? -1), Of(def) };
    }

    /// <summary>Whether each side of the pending battle belongs to a human player (side 0 attacker, side 1 defender hero or town).</summary>
    public static bool[] HumanSides(Adventure game)
    {
        var pb = game.S.Battle!;
        bool Human(int owner) => game.Player(owner) is { Human: true };
        int def = pb.VirtualTown is { } vt ? vt.Owner : pb.DefenderHero >= 0 && game.S.Hero(pb.DefenderHero) is { } dh ? dh.Owner
            : pb.DefenderCaravan >= 0 ? pb.DefenderCaravanOwner
            : pb.DefenderObject >= 0 && game.S.Town(pb.DefenderObject) is { } t ? t.Owner : -1;
        return new[] { game.S.Hero(pb.AttackerHero) is { } a && Human(a.Owner), Human(def) };
    }
}

/// <summary>
/// A deliberately simple adventure AI used for simulations and smoke tests (not the original AI):
/// builds and recruits in towns, walks heroes to the nearest affordable target (pickups, mines,
/// weak neutrals, enemy towns), answers choices, and quick-combats every battle.
/// </summary>
public sealed class SimpleAdventureBot
{
    /// <summary>Routes commands through the game's command sink (e.g. the map-script host) when one is set.</summary>
    static AdvResult Send(Adventure g, AdvCommand c) => g.CommandSink?.Invoke(c) ?? g.Apply(c);

    public int MaxActionsPerTurn { get; init; } = 60;

    public void PlayTurn(Adventure g, ulong battleSeedBase)
    {
        foreach (var _ in PlayTurnSteps(g, battleSeedBase, leaveBattles: false)) { }
    }

    /// <summary>
    /// <see cref="PlayTurn"/> one action at a time: the turn goes on with each enumeration step (the game client's autoplay
    /// takes one step per idle frame, so the map scripts and the screen see the moves in game time). With
    /// <paramref name="leaveBattles"/> a pending battle is left to the caller (the client shows it on the combat screen)
    /// and the steps wait until it is resolved; otherwise battles are quick-combated as in <see cref="PlayTurn"/>.
    /// </summary>
    public IEnumerable<bool> PlayTurnSteps(Adventure g, ulong battleSeedBase, bool leaveBattles)
    {
        var me = g.Current.Index;
        int actions = 0;
        IEnumerable<bool> Pending(ulong seed)
        {
            if (leaveBattles)
                while (g.S.Battle != null && !g.S.Finished) yield return true;
            ResolvePending(g, seed);
        }
        foreach (var t in g.S.Towns.Where(t => t.Owner == me).ToList())
        {
            TryBuild(g, t);
            RecruitAll(g, t);
        }
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == me).ToList())
        {
            for (int step = 0; step < 6 && actions < MaxActionsPerTurn && h.Alive && !g.S.Finished; step++)
            {
                foreach (var w in Pending(battleSeedBase + (ulong)actions)) yield return w;
                while (h.PendingLevelUps.Count > 0 && Send(g, new ChooseLevelUpCmd(h.Id, 0) { Player = me }).Ok) { }
                var target = PickTarget(g, h);
                if (target == null) break;
                var r = Send(g, new MoveHeroCmd(h.Id, target.Value) { Player = me });
                actions++;
                if (!r.Ok) break;
                yield return true;
                foreach (var w in Pending(battleSeedBase + (ulong)actions)) yield return w;
                while (h.Alive && h.PendingLevelUps.Count > 0 && Send(g, new ChooseLevelUpCmd(h.Id, 0) { Player = me }).Ok) { }
                if (h.InTown != -1 && g.S.Town(h.InTown) is { } home && home.Owner == me) TakeGarrison(g, h, home);
                if (h.MovePoints < 100) break;
            }
        }
        foreach (var w in Pending(battleSeedBase + 999)) yield return w;
        foreach (var h in g.S.Heroes.Where(h => h.Alive && h.Owner == me))
            while (h.PendingLevelUps.Count > 0 && Send(g, new ChooseLevelUpCmd(h.Id, 0) { Player = me }).Ok) { }
        if (!g.S.Finished) Send(g, new EndTurnCmd { Player = me });
    }

    /// <summary>
    /// The bot's turn on a network client's copy (dev soak runs: tools/dev/netplay.sh). Each step sends ONE command through
    /// the game's command sink (the host answers later); the caller steps on only once that answer has arrived and played,
    /// so every choice reads the answered state, re-read from <paramref name="game"/> (an update replaces heroes and towns,
    /// a resync the whole copy). Battles, choices, level-ups and the end of the turn are left to the caller (the client's
    /// own screens and keys). Also used by the network soak test without a screen.
    /// </summary>
    public IEnumerable<bool> PlayNetworkTurnSteps(Func<Adventure> game, int me)
    {
        Adventure g = game();
        int actions = 0;
        foreach (var townId in g.S.Towns.Where(t => t.Owner == me).Select(t => t.Object).ToList())
        {
            g = game();
            if (g.S.Town(townId) is { BuiltToday: false } t && g.Player(me) is { } p)
            {
                var order = new List<string> { "TB_TOWN_HALL" };
                for (int i = 1; i <= 7; i++) order.Add($"TB_DWELLING_{i}");
                order.AddRange(new[] { "TB_FORT", "TB_MAGIC_GUILD", "TB_TAVERN", "TB_MARKETPLACE", "TB_BLACKSMITH" });
                var build = order.Concat(t.MaxLevel.Keys.Except(order).OrderBy(k => k, StringComparer.Ordinal))
                    .FirstOrDefault(b => g.BuildCheck(t, b, p.Purse) == BuildDenial.CanBuild);
                if (build != null) { Send(g, new BuildCmd(townId, build) { Player = me }); yield return true; }
            }
            for (int tier = 7; tier >= 1; tier--)
            {
                g = game();
                if (g.S.Town(townId) is not { } tt || g.Player(me) is not { } pp || tt.Available[tier - 1] <= 0) continue;
                int variant = g.DwellingCreature(tt, tier, 1) != null ? 1 : 0;
                var cr = g.DwellingCreature(tt, tier, variant);
                if (cr == null || !g.Core.Creatures.TryGetValue(cr, out var cd)) continue;
                int n = Math.Min(tt.Available[tier - 1], Adventure.Affordable(pp.Purse, cd.Cost));
                var army = g.TownRecruitArmy(tt);
                if (n <= 0 || !army.Any(s => s is not { Count: > 0 } || s.Creature == cr)) continue;
                Send(g, new RecruitCmd(townId, tier, n, variant) { Player = me });
                yield return true;
            }
        }
        // No hero on the map (the last one fell): hire one in a town with nobody in it (its tavern).
        g = game();
        if (!g.S.Heroes.Any(h => h.Alive && h.Owner == me && !h.Garrisoned) && g.Player(me) is { } payer && payer.Purse[Purse.Gold] >= 2500
            && g.S.Towns.FirstOrDefault(t => t.Owner == me && !g.S.Heroes.Any(h => h.Alive && h.InTown == t.Object)) is { } tavern)
        {
            Send(g, new HireHeroCmd(tavern.Object, 0) { Player = me });
            yield return true;
            g = game();
        }
        foreach (var heroId in g.S.Heroes.Where(h => h.Alive && h.Owner == me).Select(h => h.Id).ToList())
        {
            for (int step = 0; step < 6 + Army.Slots && actions < MaxActionsPerTurn; step++)
            {
                g = game();
                if (g.S.Finished || g.S.Hero(heroId) is not { Alive: true } h || h.Owner != me || h.PendingLevelUps.Count > 0) break;
                if (h.InTown != -1 && g.S.Town(h.InTown) is { } home && home.Owner == me
                    && home.Garrison.Select((s, i) => (s, i)).FirstOrDefault(x => x.s is { Count: > 0 } s && Array.FindIndex(h.Army, a => a is not { Count: > 0 } || a.Creature == s.Creature) >= 0) is { s: { } take } pick)
                {
                    int to = Array.FindIndex(h.Army, a => a is { Count: > 0 } && a.Creature == take.Creature);
                    if (to < 0) to = Array.FindIndex(h.Army, a => a is not { Count: > 0 });
                    Send(g, new TransferStackCmd(-1, home.Object, pick.i, h.Id, -1, to, take.Count) { Player = me });
                    actions++;
                    yield return true;
                    continue;
                }
                if (h.MovePoints < 100 || PickTarget(g, h) is not { } target) break;
                Send(g, new MoveHeroCmd(h.Id, target) { Player = me });
                actions++;
                yield return true;
            }
        }
    }

    static void TakeGarrison(Adventure g, HeroState h, TownState t)
    {
        for (int from = 0; from < Army.Slots; from++)
        {
            if (t.Garrison[from] is not { Count: > 0 } s) continue;
            int to = Array.FindIndex(h.Army, x => x is { Count: > 0 } && x.Creature == s.Creature);
            if (to < 0) to = Array.FindIndex(h.Army, x => x is not { Count: > 0 });
            if (to < 0) break;
            Send(g, new TransferStackCmd(-1, t.Object, from, h.Id, -1, to, s.Count) { Player = h.Owner });
        }
    }

    static void ResolvePending(Adventure g, ulong seed)
    {
        for (int guard = 0; guard < 8 && (g.S.Battle != null || g.S.Choice != null); guard++)
        {
            if (g.S.Battle != null) Send(g, QuickCombat.Resolve(g, seed + (ulong)guard));
            else if (g.S.Choice is { } c)
                Send(g, new AnswerChoiceCmd(Accept: c.Kind != "join_paid" || g.Current.Purse[Purse.Gold] >= c.Gold * 2, Option: c.Kind == "chest" ? 0 : 0) { Player = g.Current.Index });
        }
    }

    static void TryBuild(Adventure g, TownState t)
    {
        if (t.BuiltToday) return;
        // Priority: town hall, dwellings low→high, fort, guild, tavern, market, rest.
        var order = new List<string> { "TB_TOWN_HALL" };
        for (int i = 1; i <= 7; i++) order.Add($"TB_DWELLING_{i}");
        order.AddRange(new[] { "TB_FORT", "TB_MAGIC_GUILD", "TB_TAVERN", "TB_MARKETPLACE", "TB_BLACKSMITH" });
        foreach (var b in order.Concat(t.MaxLevel.Keys.Except(order).OrderBy(k => k, StringComparer.Ordinal)))
            if (Send(g, new BuildCmd(t.Object, b) { Player = t.Owner }).Ok) return;
    }

    static void RecruitAll(Adventure g, TownState t)
    {
        for (int tier = 7; tier >= 1; tier--)
        {
            int variant = g.DwellingCreature(t, tier, 1) != null ? 1 : 0;
            var cr = g.DwellingCreature(t, tier, variant);
            if (cr == null || !g.Core.Creatures.TryGetValue(cr, out var cd) || t.Available[tier - 1] <= 0) continue;
            int gold = Math.Max(1, cd.Cost.Gold);
            int n = Math.Min(t.Available[tier - 1], g.Current.Purse[Purse.Gold] / gold);
            while (n > 0 && !Send(g, new RecruitCmd(t.Object, tier, n, variant) { Player = t.Owner }).Ok) n /= 2;
        }
    }

    static Tile? PickTarget(Adventure g, HeroState h)
    {
        double myPower = g.ArmyPower(h.Army.Live(), h);
        var cands = new List<(double Score, Tile Tile, int Index)>();
        foreach (var o in g.Map.Objects)
        {
            if (o.Pos.Floor != h.Pos.Floor || o.Kind == ObjectKind.Static) continue;
            if (g.S.Objects.TryGetValue(o.Index, out var os) && os.Removed) continue;
            double value = o.Kind switch
            {
                ObjectKind.Treasure or ObjectKind.Artifact => 1,
                ObjectKind.Mine or ObjectKind.Dwelling when os == null || os.Owner != h.Owner => 1.5,
                ObjectKind.Monster when os != null && g.ArmyPower(os.Guards, null) * 1.2 < myPower => 2,
                ObjectKind.Town when g.S.Town(o.Index) is { } t && t.Owner != h.Owner => 3,
                // Go home to pick up recruits waiting in the garrison.
                ObjectKind.Town when g.S.Town(o.Index) is { } t && t.Owner == h.Owner && h.InTown != t.Object && t.Garrison.StackCount() > 0 => 2,
                _ => 0,
            };
            if (value <= 0) continue;
            if (os is { Guards.Count: > 0 } && o.Kind != ObjectKind.Monster && g.ArmyPower(os.Guards, null) * 1.5 > myPower) continue;
            var tile = o.Kind == ObjectKind.Monster ? o.Pos : o.ActiveTiles.FirstOrDefault(o.Pos);
            // Don't walk into the guard zone of a stack we can't beat.
            if (o.Kind != ObjectKind.Monster && g.GuardingMonster(tile) is { } guard &&
                g.S.Objects.TryGetValue(guard.Index, out var gs) && g.ArmyPower(gs.Guards, null) * 1.5 > myPower) continue;
            int d = Math.Max(Math.Abs(tile.X - h.Pos.X), Math.Abs(tile.Y - h.Pos.Y));
            if (d == 0 || d > 25) continue;
            cands.Add((d / value, tile, o.Index));
        }
        // Nearest first (map order breaks ties); the first few with a path that does not step into the zone of a stack we
        // can't beat (the walk stops there and the fight starts: SL3's Ossir died to a guard next to his target).
        cands.Sort((a, b) => a.Score != b.Score ? a.Score.CompareTo(b.Score) : a.Index.CompareTo(b.Index));
        foreach (var c in cands.Take(8))
        {
            var path = g.FindPath(h, c.Tile);
            if (path == null) continue;
            bool unsafeWalk = false;
            foreach (var step in path.Skip(1))
                if (g.GuardingMonster(step) is { } guard && guard.Pos != c.Tile &&
                    g.S.Objects.TryGetValue(guard.Index, out var gs) && g.ArmyPower(gs.Guards, null) * 1.2 >= myPower)
                { unsafeWalk = true; break; }
            if (!unsafeWalk) return c.Tile;
        }
        return null;
    }
}
