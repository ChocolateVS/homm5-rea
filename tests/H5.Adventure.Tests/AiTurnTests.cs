using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The AI turn as the exe's pump (CPlayerAI 0086dd40 state machine, docs/rules/AUDIT_AI.md "Turn state machine",
/// "AI turn time limit", "AI-disabled hero", "Town heroes (phase 13)").
/// </summary>
[Collection("adv")]
public class AiTurnTests(Fixture f)
{
    [Fact]
    public void A_pumped_turn_ends_as_the_turn_played_at_once()
    {
        // The pump only decides where a frame may end: any budget gives the same game.
        var a = f.NewGame("A2M1", 3);
        var b = f.NewGame("A2M1", 3);
        var ai1 = new OriginalAdventureAI();
        var ai2 = new OriginalAdventureAI();
        for (int t = 0; t < 2 * a.S.Players.Count && !a.S.Finished; t++)
        {
            ai1.PlayTurn(a, 500UL + (ulong)t);
            var turn = ai2.BeginTurn(b, 500UL + (ulong)t);
            int calls = 0;
            while (!turn.Pump(0)) calls++;
            Assert.True(calls > 3);
            Assert.False(turn.TimedOut);
            Assert.Equal(a.S.ComputeHash(), b.S.ComputeHash());
        }
    }

    [Fact]
    public void The_time_limit_ends_the_turn_after_phase_zero_and_counts_phase_calls()
    {
        // 0086de76: outside phase 0 a turn older than ai_time_limit jumps to the end of turn (00868eb0). Counted clock:
        // every phase call is 30 ms, so a limit of 0 lets phase 0 run and ends the turn before the role phase.
        var g = f.NewGame("A2M1", 3);
        int me = g.Current.Index;
        int day = g.S.Day;
        var turn = new OriginalAdventureAI().BeginTurn(g, 9, timeLimitMs: 0);
        while (!turn.Pump(double.PositiveInfinity)) { }
        Assert.True(turn.TimedOut);
        Assert.Equal(1, turn.PhaseCalls);
        Assert.True(g.S.CurrentPlayer != me || g.S.Day != day);

        // 60 ms: after two phase calls the age is 60, not over the limit (JBE at 0x0086de94); after the third it is.
        var g2 = f.NewGame("A2M1", 3);
        var t2 = new OriginalAdventureAI().BeginTurn(g2, 9, timeLimitMs: 60);
        while (!t2.Pump(0)) { }
        Assert.True(t2.TimedOut);
        Assert.Equal(3, t2.PhaseCalls);

        // A real clock is read only between pump calls (and never in phase 0).
        long now = 0;
        var g3 = f.NewGame("A2M1", 3);
        var t3 = new OriginalAdventureAI().BeginTurn(g3, 9, () => now, timeLimitMs: 1000);
        while (t3.Phase == AiPhase.DayStart) Assert.False(t3.Pump(0));
        now = 1000;
        Assert.False(t3.Pump(0));
        now = 1001;
        Assert.True(t3.Pump(0));
        Assert.True(t3.TimedOut);
    }

    [Fact]
    public void A_hero_that_cannot_step_is_finished_and_EnableHeroAI_only_stops_the_search()
    {
        // 008db210 (CAdvMapHero vf 0x44): move points ≥ the cheapest step to a neighbour; 0x0086b580: the AI record's
        // EnableHeroAI byte is read only when there is no remembered target to walk to.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        h.MovePoints = 0;
        Assert.False(OriginalAdventureAI.CanStep(g, h));
        h.MovePoints = 1500;
        Assert.True(OriginalAdventureAI.CanStep(g, h));
        var finished = new List<int>();
        h.MovePoints = 0;
        var done = new HashSet<int>(g.S.Heroes.Where(x => x != h).Select(x => x.Id));
        Assert.Null(OriginalAdventureAI.NextHero(g, me, done, x => finished.Add(x.Id)));
        Assert.Equal(new[] { h.Id }, finished);

        // AI off and nothing to walk to: the hero stays; AI off with a MoveHero target: it walks there.
        var g2 = f.NewGame("A2M1", 5);
        var h2 = g2.S.Heroes.First(x => x.Alive && x.Owner == g2.Current.Index && !x.Garrisoned);
        foreach (var x in g2.S.Heroes.Where(x => x.Owner == h2.Owner && x != h2)) x.AiEnabled = false;
        h2.AiEnabled = false;
        var start = h2.Pos;
        new OriginalAdventureAI().PlayTurn(g2, 3);
        Assert.Equal(start, h2.Pos);

        var g3 = f.NewGame("A2M1", 5);
        var h3 = g3.S.Heroes.First(x => x.Alive && x.Owner == g3.Current.Index && !x.Garrisoned);
        foreach (var x in g3.S.Heroes.Where(x => x.Owner == h3.Owner)) x.AiEnabled = false;
        var target = g3.ReachableCosts(h3, h3.MovePoints).Where(kv => kv.Value > 0).OrderBy(kv => kv.Value).Select(kv => kv.Key).First();
        h3.AiMoveTarget = target;
        new OriginalAdventureAI().PlayTurn(g3, 3);
        Assert.Equal(target, h3.Pos);
    }

    [Fact]
    public void Town_heroes_exchange_and_the_stronger_army_defends()
    {
        // Phase 13 (00868ca0 → CAIArrangeTownHeroesCmd, execute 004f50e0): exchange 00c5ad90(garrison, visitor), then
        // the visitor goes into the garrison when its fight sum (004ea5c0 mode 2) is higher.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var mine = g.S.Heroes.Where(x => x.Alive && x.Owner == me).ToList();
        foreach (var x in g.S.Heroes.Where(x => x.InTown == t.Object)) { x.InTown = -1; x.Garrisoned = false; }
        var gh = mine[0];
        var vh = mine.Count > 1 ? mine[1] : null;
        if (vh == null)
        {
            vh = new HeroState { Id = 9100, Owner = me, DefId = gh.DefId, Name = "x", Town = gh.Town, Alive = true };
            g.S.Heroes.Add(vh);
        }
        Array.Fill(t.Garrison, null);
        gh.Pos = vh.Pos = t.Pos;
        gh.InTown = vh.InTown = t.Object;
        gh.Garrisoned = true;
        Array.Fill(gh.Army, null);
        Array.Fill(vh.Army, null);
        gh.Army[0] = new Stack("CREATURE_PEASANT", 1);
        vh.Army[0] = new Stack("CREATURE_ARCHANGEL", 10);
        var ai = new OriginalAdventureAI();
        // Freelancers both (rule 3: the hero with the higher attribute value takes): roles kept as they are.
        OriginalAdventureAI.SetRole(gh, HeroRole.Freelancer);
        OriginalAdventureAI.SetRole(vh, HeroRole.Freelancer);
        var st = AdventureAiStats.Load(g.Core);
        var diff = st.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        ai.ArrangeTownHeroes(g, st, diff, me);
        // Whoever took the angels, the hero holding the stronger army ends up in the garrison.
        var holder = new[] { gh, vh }.First(x => x.Army.Live().Any(s => s.Creature == "CREATURE_ARCHANGEL"));
        Assert.True(holder.Garrisoned);
        Assert.False(new[] { gh, vh }.First(x => x != holder).Garrisoned);

        // Blocked for the AI: nothing happens.
        var before = (gh.Garrisoned, vh.Garrisoned);
        t.AiGarrisonBlocked = true;
        ai.ArrangeTownHeroes(g, st, diff, me);
        Assert.Equal(before, (gh.Garrisoned, vh.Garrisoned));
    }

    [Fact]
    public void Town_heroes_meet_an_allied_visitor_but_it_never_garrisons()
    {
        // 004f50e0 tests no owner (004e9280: the visitor is alive): 00c5ad90 exchanges with an allied visitor too; the swap
        // command's execute 004f58e0 refuses a visitor whose owner is not the town's.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var ally = g.S.Players.First(p => p.Index != me);
        ally.Team = g.S.Players.First(p => p.Index == me).Team;
        var t = g.S.Towns.First(x => x.Owner == me);
        foreach (var x in g.S.Heroes.Where(x => x.InTown == t.Object)) { x.InTown = -1; x.Garrisoned = false; }
        var gh = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var vh = g.S.Heroes.First(x => x.Alive && x.Owner == ally.Index);
        Array.Fill(t.Garrison, null);
        gh.Pos = vh.Pos = t.Pos;
        gh.InTown = vh.InTown = t.Object;
        gh.Garrisoned = true;
        Array.Fill(gh.Army, null);
        Array.Fill(vh.Army, null);
        gh.Army[0] = new Stack("CREATURE_PEASANT", 1);
        vh.Army[0] = new Stack("CREATURE_ARCHANGEL", 10);
        vh.Army[1] = new Stack("CREATURE_PEASANT", 5);
        OriginalAdventureAI.SetRole(gh, HeroRole.Freelancer);
        OriginalAdventureAI.SetRole(vh, HeroRole.Freelancer);
        var st = AdventureAiStats.Load(g.Core);
        var diff = st.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)];
        string Armies() => string.Join(",", gh.Army.Live().Select(s => s.Creature + s.Count)) + "|" + string.Join(",", vh.Army.Live().Select(s => s.Creature + s.Count));
        string before = Armies();
        new OriginalAdventureAI().ArrangeTownHeroes(g, st, diff, me);
        Assert.NotEqual(before, Armies());
        Assert.True(gh.Garrisoned);
        Assert.False(vh.Garrisoned);
    }
}
