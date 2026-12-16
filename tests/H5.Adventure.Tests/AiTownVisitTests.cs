using H5.Adventure.AI;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// The AI's own-town visit and the walk to a remembered target (docs/rules/AUDIT_AI.md): the town provider sends a town
/// to the visit simulation, whose enter-town command runs the AI's town stay with its purchase; the purchase buys into
/// the hero; a hero's tavern morale is part of its army's base and of the stack value, and they cancel; a remembered
/// target is walked to and forgotten when the walk reaches it today.
/// </summary>
[Collection("adv")]
public class AiTownVisitTests(Fixture f)
{
    static (Engine.Adventure G, HeroState H, TownState T) HeroOutsideOwnTown(Fixture f)
    {
        var g = f.NewGame("A2M13", 1);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me && !x.Garrisoned);
        if (h.InTown >= 0)
        {
            // Step off the town onto a free neighbour of the entrance.
            var e = g.EntranceOf(t);
            var off = g.ReachableCosts(h, 400).Keys.First(x => x != e && x != h.Pos && g.TownAt(x) == null && Math.Max(Math.Abs(x.X - e.X), Math.Abs(x.Y - e.Y)) <= 2);
            Assert.True(g.Apply(new MoveHeroCmd(h.Id, off) { Player = me }).Ok);
        }
        Assert.True(h.InTown < 0);
        t.Built["TB_DWELLING_1"] = Math.Max(1, t.Level("TB_DWELLING_1"));
        t.Built["TB_TAVERN"] = Math.Max(1, t.Level("TB_TAVERN"));
        t.Available[0] = 30;
        g.Current.Purse[Purse.Gold] = 50000;
        return (g, h, t);
    }

    [Fact]
    public void The_ai_purchase_hires_into_the_buyer_hero()
    {
        // 00cde4c0 → 00cdd630 → 00cdd180: the bought stacks go to the buyer's army (the hero), not the town screen's
        // garrison slot.
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        Assert.Equal(t.Object, h.InTown);
        string creature = g.DwellingCreature(t, 1, 0)!;
        int before = h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count);
        int garrison = t.Garrison.Live().Sum(s => s.Count);
        Assert.True(g.Apply(new RecruitCmd(t.Object, 1, 5, 0, h.Id) { Player = me }).Ok);
        Assert.Equal(before + 5, h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count));
        Assert.Equal(garrison, t.Garrison.Live().Sum(s => s.Count));
        // A hero outside the town cannot be the buyer.
        var other = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == me && x.Id != h.Id && x.InTown != t.Object);
        if (other != null) Assert.False(g.Apply(new RecruitCmd(t.Object, 1, 1, 0, other.Id) { Player = me }).Ok);
    }

    [Fact]
    public void An_own_town_is_valued_by_the_purchase_of_the_simulated_visit()
    {
        // Town provider (vf 0x6c → +0xac: vf 4 = 00a332c0 false) → visit simulation 00bc5480 → town visit 00cd1010 →
        // enter-town command 0042ce30 → 009c4710 (computer owner, player vf 0x18c) → the purchase 00cde4c0. Before, the
        // visit bought nothing and an own town was worth ≤ 0, so heroes never came back to recruit.
        var (g, h, t) = HeroOutsideOwnTown(f);
        var ai = new OriginalAdventureAI();
        var townObj = g.Map.Objects[t.Object];
        string hash = g.S.ComputeHash();
        var (state, value) = ai.SimulatedVisitForTest(g, h, townObj);
        Assert.Equal(hash, g.S.ComputeHash());
        Assert.Equal(0, state);
        Assert.True(value > 0, $"value {value}");
    }

    [Fact]
    public void The_tavern_morale_of_a_hero_in_town_cancels_in_the_stack_value()
    {
        // 0045b7b0: a hero's army morale base (+0x28) gets + 1 when the hero's town (vf 0x54 = +0x17c) has a tavern
        // (vf 0x34(4)); the stack value 004e9b90 subtracts 1 for the same tavern (004e9dcb). Ours applied only the − 1
        // (base taken as 0), so a hero entering an own town lost value.
        var (g, h, t) = HeroOutsideOwnTown(f);
        Assert.True(t.Level("TB_TAVERN") > 0);
        var s = h.Army.Live().First(x => g.Core.Creatures.TryGetValue(x.Creature, out var c) && !c.Has("ABILITY_UNDEAD") && !c.Has("ABILITY_MECHANICAL"));
        long outside = g.StackPower(s, h);
        h.InTown = t.Object;
        Assert.Equal(outside, g.StackPower(s, h));
    }

    [Fact]
    public void A_remembered_target_is_walked_to_and_forgotten_when_reached_today()
    {
        // 0086b400 → 00868f70: with a valid remembered target not yet reached the hero walks its route without a search;
        // when the route ends on the target and the move points cover every step (hero vf 0x118 = 00b4d030 ≥ nodes − 1)
        // the target is forgotten with the move (0086e810 → 0042bc00). A teammate's tile (never stepped on) was kept as the
        // target and searched again with the old-target bonus: the hired hero "met" its teammate eight times a turn.
        var (g, h, _) = HeroOutsideOwnTown(f);
        var ai = new OriginalAdventureAI();
        var near = g.ReachableCosts(h, 400).First(kv => kv.Key != h.Pos).Key;
        var walk = ai.RememberedRouteForTest(g, h, near);
        Assert.NotNull(walk);
        Assert.True(walk!.Value.Today);
        h.MovePoints = 0;
        Assert.False(ai.RememberedRouteForTest(g, h, near)!.Value.Today);
        Assert.Null(ai.RememberedRouteForTest(g, h, h.Pos));
    }
    [StockFact]   // MMH55's TownBuildPeriodInDays is 1 on every difficulty: no computer town ever waits
    public void The_ai_build_waits_only_for_the_town_build_counter()
    {
        // 009c5650: a town blocked by vf 0x9c = 00cce4e0 (counter +0x80 below the period 00ccedf0) only counts; the
        // counter is the engine's (00cd6460 / 00cce2b0 / 00cd4a40). Ours also required (day − 1) % period = 0.
        var g = f.NewGame("A2M13", 1);
        g.S.Difficulty = 0;
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        int period = g.TownBuildPeriod(t);
        Assert.True(period > 1);
        g.S.Day = 2;
        t.BuildCounter = period;
        t.BuiltToday = false;
        var p = g.Current.Purse;
        for (int i = 0; i < 7; i++) p.R[i] = i == Purse.Gold ? 100000 : 100;
        int dev = t.DevLevel;
        new OriginalAdventureAI().PlayTurn(g, 5);
        Assert.True(t.DevLevel > dev);
    }

    [Fact]
    public void A_hero_in_town_takes_the_garrison_stacks_that_raise_its_estimate()
    {
        // 009c4710 → 00cde140(world, hero army, hero, garrison army, no hero, 0): the greedy merge, a heroless giver gives
        // whole stacks (00cdd180 keeps one creature only for a giver hero with one stack).
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        Assert.Equal(t.Object, h.InTown);
        Assert.Null(g.S.Heroes.FirstOrDefault(x => x.Alive && x.InTown == t.Object && x.Garrisoned));
        string creature = g.DwellingCreature(t, 1, 0)!;
        for (int i = 0; i < 7; i++) t.Garrison[i] = null;
        t.Garrison[3] = new Stack(creature, 12) { Id = 9001 };
        int before = h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count);
        var ai = new OriginalAdventureAI();
        ai.GarrisonExchangeForTest(g, h, t);
        Assert.Equal(before + 12, h.Army.Live().Where(s => s.Creature == creature).Sum(s => s.Count));
        Assert.Empty(t.Garrison.Live());
        // A town blocked for the AI (BlockTownGarrisonForAI) keeps its garrison.
        t.Garrison[0] = new Stack(creature, 5) { Id = 9002 };
        t.AiGarrisonBlocked = true;
        ai.GarrisonExchangeForTest(g, h, t);
        Assert.Equal(5, t.Garrison.Live().Sum(s => s.Count));
    }

    [Fact]
    public void A_supplier_in_its_partners_link_town_leaves_its_army_there_and_becomes_a_collector()
    {
        // 009c4710 0x009c4950..0x009c49d4: role 3, partner valid with this town as link town → 00cde140(world, garrison
        // army, no hero, hero army, hero, 0) and vf 0x2c4(2, partner); role 2 there does nothing.
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        var partner = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == me && x.Id != h.Id);
        if (partner == null)
        {
            Assert.True(g.Apply(new HireHeroCmd(t.Object, 0) { Player = me }).Ok);
            partner = g.S.Heroes.Last(x => x.Alive && x.Owner == me && x.Id != h.Id);
        }
        // The partner stands elsewhere (a garrison hero would make the stay a hero meeting instead).
        if (partner.InTown == t.Object) { partner.InTown = -1; partner.Garrisoned = false; }
        Assert.Null(g.S.Heroes.FirstOrDefault(x => x.Alive && x.InTown == t.Object && x.Garrisoned));
        for (int i = 0; i < 7; i++) t.Garrison[i] = null;
        var ai = new OriginalAdventureAI();
        ai.SetLinkTownForTest(partner.Id, t.Object);
        OriginalAdventureAI.SetRole(h, HeroRole.Collector, partner.Id);
        int army = h.Army.Live().Sum(s => s.Count);
        ai.GarrisonExchangeForTest(g, h, t);
        Assert.Equal(army, h.Army.Live().Sum(s => s.Count));
        Assert.Equal(HeroRole.Collector, OriginalAdventureAI.Role(h));
        OriginalAdventureAI.SetRole(h, HeroRole.Supplier, partner.Id);
        ai.GarrisonExchangeForTest(g, h, t);
        Assert.Equal(HeroRole.Collector, OriginalAdventureAI.Role(h));
        Assert.Equal(partner.Id, h.AiPartner);
        Assert.True(h.Army.StackCount() >= 1);
        Assert.NotEmpty(t.Garrison.Live());
        Assert.Equal(army, h.Army.Live().Sum(s => s.Count) + t.Garrison.Live().Sum(s => s.Count));
    }

    [SkippableFact]
    public void A_hero_in_town_upgrades_its_stacks_the_town_can_upgrade_and_the_purse_pays()
    {
        // 009c4130 → 0045ba60 (rated with the purse of that moment) → 00cdeaf0 (by stack value, the upgrade command).
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        string basic = Require.Found(g.DwellingCreature(t, 1, 0), "a tier-1 dwelling creature");
        t.Built["TB_DWELLING_1"] = 2;
        var up = Enumerable.Range(1, 2).Where(i => g.TownCanUpgrade(t, basic, i)).ToList();
        Require.That(up.Count > 0, "a town that upgrades its tier-1 creature");
        for (int i = 0; i < 7; i++) h.Army[i] = null;
        h.Army[0] = new Stack(basic, 10) { Id = 9101 };
        h.Army[1] = new Stack(basic, 1) { Id = 9102 };
        var ai = new OriginalAdventureAI();
        // No money: nothing is upgraded (every variant rated 2).
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 0;
        ai.UpgradeInTownForTest(g, h, t);
        Assert.All(h.Army.Live(), s => Assert.Equal(basic, s.Creature));
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 100000;
        ai.UpgradeInTownForTest(g, h, t);
        Assert.All(h.Army.Live(), s => Assert.NotEqual(basic, s.Creature));
        Assert.Equal(11, h.Army.Live().Sum(s => s.Count));
    }

    [SkippableFact]
    public void A_hero_in_town_gets_the_dwelling_whose_purchase_raises_its_value_most()
    {
        // 009c41c0: each dwelling the build check passes is built on a simulation, then the hero's upgrades and purchase
        // run; the best gain of resource value + hero estimate (> 0) is built for real; nothing while the build period runs.
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 200000;
        var open = Enumerable.Range(1, 7).Select(k => $"TB_DWELLING_{k}").Where(k => g.BuildCheck(t, k, g.Current.Purse) == BuildDenial.CanBuild).ToList();
        Require.That(open.Count > 0, "a buildable dwelling");
        var ai = new OriginalAdventureAI();
        t.BuildCounter = 0;
        bool running = g.BuildPeriodRunning(t);
        var before = open.ToDictionary(k => k, k => t.Level(k));
        if (running)
        {
            ai.BuildDwellingForHeroForTest(g, h, t);
            Assert.All(open, k => Assert.Equal(before[k], t.Level(k)));
        }
        t.BuildCounter = 100;
        Require.That(!g.BuildPeriodRunning(t) && !t.BuiltToday, "a town free to build");
        ai.BuildDwellingForHeroForTest(g, h, t);
        Assert.Equal(1, open.Count(k => t.Level(k) == before[k] + 1));
    }

    [SkippableFact]
    public void The_stay_builds_a_missing_blacksmith_only_with_its_flag_and_buys_machines_that_gain()
    {
        // 009c3b00: no Blacksmith and the flag → trade + build it first; then 00cddaf0 buys the machines whose purchase
        // raises resource value + hero estimate.
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        t.Built.Remove("TB_BLACKSMITH");
        t.BuildCounter = 100;
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 200000;
        Require.That(g.BuildCheck(t, "TB_BLACKSMITH", g.Current.Purse) == BuildDenial.CanBuild, "a town that can build a Blacksmith");
        var ai = new OriginalAdventureAI();
        ai.BuyWarMachinesForTest(g, h, t, flag: false);
        Assert.Equal(0, t.Level("TB_BLACKSMITH"));
        h.Ballista = h.FirstAidTent = h.AmmoCart = false;
        int gold = g.Current.Purse[Purse.Gold];
        ai.BuyWarMachinesForTest(g, h, t, flag: true);
        Assert.Equal(1, t.Level("TB_BLACKSMITH"));
        int machines = (h.Ballista ? 1 : 0) + (h.FirstAidTent ? 1 : 0) + (h.AmmoCart ? 1 : 0);
        Assert.Equal(machines > 0, g.Current.Purse[Purse.Gold] < gold - g.Db.Building(t.Type, "TB_BLACKSMITH", 1)!.Cost.Gold);
    }

    [SkippableFact]
    public void An_allied_town_stay_buys_no_creatures_and_a_foreign_one_runs_nothing()
    {
        // 009c4710: 00a85030 (same team) or return at once (0x009c4887); in an allied town (player vf 0x2c ≠ town vf
        // 0xbc) the purchase 00cde4c0 is skipped (0x009c4a60 → 0x009c4aae), the Blacksmith 009c3b00 still runs.
        var (g, h, t) = HeroOutsideOwnTown(f);
        int me = g.Current.Index;
        Assert.True(g.Apply(new MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = me }).Ok);
        var other = g.S.Players.First(p => p.Index != me);
        t.Owner = other.Index;
        t.Built["TB_BLACKSMITH"] = 1;
        for (int i = 0; i < 7; i++) g.Current.Purse[i] = 200000;
        h.Ballista = h.FirstAidTent = h.AmmoCart = false;
        // 00cdef70's arrangement (shooters first) runs in an allied town too, so compare the stacks, not the slots.
        var army = h.Army.Where(s => s != null).Select(s => (s!.Creature, s.Count)).OrderBy(x => x.Creature).ToList();
        var ai = new OriginalAdventureAI();

        other.Team = g.Current.Team + 1;
        ai.TownStayForTest(g, h, t);
        Assert.Equal(30, t.Available[0]);
        Assert.Equal(200000, g.Current.Purse[Purse.Gold]);
        Assert.False(h.Ballista || h.FirstAidTent || h.AmmoCart);

        other.Team = g.Current.Team;
        ai.TownStayForTest(g, h, t);
        Assert.Equal(30, t.Available[0]);
        Assert.Equal(army, h.Army.Where(s => s != null).Select(s => (s!.Creature, s.Count)).OrderBy(x => x.Creature).ToList());
        Assert.Equal(h.Ballista || h.FirstAidTent || h.AmmoCart, g.Current.Purse[Purse.Gold] < 200000);
    }

    [SkippableFact]
    public void The_siege_estimate_counts_a_fortress_guard_post_for_the_defender()
    {
        // 00bc3af0 siege with a town defender: 00cd0a30's Guard Post pair goes to the defender's 004ea5c0, whose 004ea220
        // adds ftol(count · ftol(max(Power, 1) · 100) · level · 0.01f).
        var (g, h, t) = HeroOutsideOwnTown(f);
        var st = AdventureAiStats.Load(g.Core);
        var diff = st.Difficulty[1];
        t.Type = H5.Combat.Towns.Fortress;
        t.Built["TB_SPECIAL_3"] = 1;
        int n = g.GuardPostCount(t);
        Require.That(n > 0, "a Guard Post count");
        var gp = g.Core.Creatures[g.GuardPostCreature(t)];
        long mv = (long)(Math.Max((double)gp.Power, 1.0) * 100.0);
        Assert.Equal((long)H5.Core.Numerics.X87.Mul(n * mv, 0.01f),
            OriginalAdventureAI.AiArmyPower(g, st, diff, new List<Stack>(), null, 2, (gp.Id, n)));
        h.Level = 1;
        h.Experience = 0;
        var c = g.Core.Creatures.Values.First(x => x.Shots == 0 && !x.Flying && x.Power > 0);
        var def = new List<Stack> { new(c.Id, 10) };
        long e0 = OriginalAdventureAI.AiArmyPower(g, st, diff, def, null, 2);
        long e1 = OriginalAdventureAI.AiArmyPower(g, st, diff, def, null, 2, (gp.Id, n));
        Assert.True(e1 > e0);
        // An attacker between the two sums wins without the town and loses against it.
        int k = 1;
        while (OriginalAdventureAI.AiArmyPower(g, st, diff, new List<Stack> { new(c.Id, k) }, h, 1) <= e0) k++;
        var att = new List<Stack> { new(c.Id, k) };
        Require.That(OriginalAdventureAI.AiArmyPower(g, st, diff, att, h, 1) <= e1, "an attacker between the sums");
        Assert.True(OriginalAdventureAI.AttackerWins(g, st, diff, att, h, def, null, -1, siege: true));
        Assert.False(OriginalAdventureAI.AttackerWins(g, st, diff, att, h, def, null, -1, siege: true, defTown: t));
    }
}
