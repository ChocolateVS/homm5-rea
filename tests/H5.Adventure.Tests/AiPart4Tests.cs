using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Adventure AI part 4 (docs/rules/AUDIT_AI.md): money values, market, supplier, garrison, battle estimate.</summary>
[Collection("adv")]
public class AiPart4Tests(Fixture f)
{
    static AdventureAiStats Stats(Engine.Adventure g) => AdventureAiStats.Load(g.Core);

    [Fact]
    public void Money_values_load_their_tunables()
    {
        var g = f.NewGame("A2M1", 5);
        var st = Stats(g);
        Assert.Equal(2, st.SupplyDayIncomes);
        Assert.Equal(0.1, st.WeakMoneyForDeniedBuildings, 6);
    }

    [Fact]
    public void A_rich_player_has_every_money_value_at_one_and_a_low_average()
    {
        // FUN_00a31c20: supply far above demand scales every value by demand / supply; FUN_00a31bb0 takes the average
        // (v0..v5 / 7) before FUN_00a31d10 clamps each value to at least 1.0.
        var g = f.NewGame("A2M1", 5);
        var me = g.Current;
        me.Purse.R = Enumerable.Repeat(100_000_000, 7).ToArray();
        var m = OriginalAdventureAI.MoneyValues(g, Stats(g), me.Index);
        Assert.All(m.Values, v => Assert.Equal(1.0, v));
        Assert.True(m.Average < 0.01, $"average {m.Average}");
        for (int i = 0; i < 7; i++) Assert.Equal(unchecked(g.ExpectedIncome(me)[i] * 2 + me.Purse[i]), m.Supply[i]);
    }

    [Fact]
    public void A_poor_player_values_gold_at_least_by_its_best_creature_offer()
    {
        // FUN_00a31a10: v[gold] = max(v, value / gold cost) per offer (value = ftol(max(Power, 1) · 100) of the best
        // creature of the dwelling); with no money the supply is below the demand and nothing is scaled down.
        var g = f.NewGame("A2M1", 5);
        var me = g.Current;
        me.Purse.R = new int[7];
        var t = g.S.Towns.First(x => x.Owner == me.Index);
        t.Built["TB_DWELLING_1"] = Math.Max(1, t.Level("TB_DWELLING_1"));
        t.Available[0] = 50;
        var m = OriginalAdventureAI.MoneyValues(g, Stats(g), me.Index);
        // The best creature of the dwelling's offers (FUN_00a31960 value, strict >, first on ties): the MMH55 A2M1 town
        // also offers an upgraded variant, which out-values the base creature.
        static double Value(H5.Core.Data.CreatureDef d) => (long)(Math.Max((double)d.Power, 1.0) * 100.0);
        var c = Enumerable.Range(0, 3).Select(v => g.DwellingCreature(t, 1, v)).OfType<string>().Distinct()
            .Select(id => g.Core.Creatures[id]).Aggregate((a, b) => Value(b) > Value(a) ? b : a);
        double v = H5.Core.Numerics.X87.Div(Value(c), c.Cost.Gold);   // 00a31a69: FIDIV, chopped
        Assert.True(m.Demand[Purse.Gold] >= c.Cost.Gold * 50);
        Assert.True(m.Values[Purse.Gold] >= v - 1e-9, $"gold {m.Values[Purse.Gold]} vs {v}");
        Assert.True(m.Values[Purse.Gold] > 1.0);
    }

    [Fact]
    public void Money_values_are_set_at_the_ai_day_start_and_weigh_resources()
    {
        var g = f.NewGame("A2M1", 5);
        var me = g.Current.Index;
        var st = Stats(g);
        var expect = OriginalAdventureAI.MoneyValues(g, st, me);
        new OriginalAdventureAI().PlayTurn(g, 77);
        var p = g.Player(me)!;
        Assert.NotNull(p.AiMoneyValues);
        Assert.Equal(expect.Values, p.AiMoneyValues!);
        Assert.Equal(expect.Average, p.AiMoneyAverage);
        var purse = new Purse(); purse[Purse.Gold] = 1000; purse[Purse.Wood] = 3;
        long want = (long)(p.AiMoneyValues![Purse.Gold] * 1000.0);
        want = (long)(p.AiMoneyValues[Purse.Wood] * 3.0 + want);
        Assert.Equal(want, OriginalAdventureAI.ResourceValue(g, me, purse));
    }

    static (Engine.Adventure G, PlayerState P, int Markets) MarketGame(Fixture f)
    {
        var g = f.NewGame("A2M1", 5);
        var p = g.Current;
        foreach (var t in g.S.Towns.Where(x => x.Owner == p.Index)) t.Built["TB_MARKETPLACE"] = 1;
        return (g, p, g.MarketplaceCount(p));
    }

    [Fact]
    public void Market_trade_sells_the_fewest_units_for_the_missing_gold()
    {
        // FUN_008e70d0: gold deficit d, source rate q → give (d − 1) / q + 1 units for give · q gold.
        var (g, p, m) = MarketGame(f);
        Assert.True(m >= 1);
        p.Purse.R = new[] { 100, 0, 0, 0, 0, 0, 0 };
        var cost = new[] { 0, 0, 0, 0, 0, 0, 500 };
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, cost));
        int q = Engine.Adventure.MarketRates(Purse.Wood, m)[Purse.Gold];
        int give = (500 - 1) / q + 1;
        Assert.Equal(100 - give, p.Purse[Purse.Wood]);
        Assert.Equal(give * q, p.Purse[Purse.Gold]);
    }

    [Fact]
    public void Market_trade_uses_the_week_of_trade_rates()
    {
        // FUN_008e70d0 takes its rates from FUN_008e7b80 (0x008e7264), which halves them in WEEK_OF_TRADE (00bcdf70).
        var (g, p, m) = MarketGame(f);
        g.S.MoonWeek = "WEEK_OF_TRADE";
        p.Purse.R = new[] { 100, 0, 0, 0, 0, 0, 0 };
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, new[] { 0, 0, 0, 0, 0, 0, 500 }));
        int q = Engine.Adventure.MarketRates(Purse.Wood, m, Engine.Adventure.WeekOfTrade)[Purse.Gold];
        Assert.NotEqual(Engine.Adventure.MarketRates(Purse.Wood, m)[Purse.Gold], q);
        int give = (500 - 1) / q + 1;
        Assert.Equal(100 - give, p.Purse[Purse.Wood]);
        Assert.Equal(give * q, p.Purse[Purse.Gold]);
    }

    [Fact]
    public void Market_trade_buys_whole_lots_and_fails_without_enough_to_sell()
    {
        // Non-gold target: q · d of the source, at most the surplus rounded down to whole lots; nothing left → false.
        var (g, p, m) = MarketGame(f);
        int q = Engine.Adventure.MarketRates(Purse.Gold, m)[Purse.Ore];
        p.Purse.R = new[] { 0, 0, 0, 0, 0, 0, q * 10 };
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, new[] { 0, 10, 0, 0, 0, 0, 0 }));
        Assert.Equal(new[] { 0, 10, 0, 0, 0, 0, 0 }, p.Purse.R);
        p.Purse.R = new[] { 0, 0, 0, 0, 0, 0, q * 3 + 1 };
        Assert.False(OriginalAdventureAI.MarketTrade(g, p.Index, new[] { 0, 10, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void Market_trade_sells_the_resource_with_the_most_weighted_surplus()
    {
        // Score = weight · max(0, supply − demand) · 0.5; strict >, so the first source wins ties.
        var (g, p, m) = MarketGame(f);
        p.Purse.R = new[] { 50, 50, 0, 0, 0, 0, 0 };
        var cost = new[] { 0, 0, 0, 0, 0, 0, 100 };
        p.AiSupply = new[] { 10, 30, 0, 0, 0, 0, 0 };
        p.AiDemand = new int[7];
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, cost));
        Assert.Equal(50, p.Purse[Purse.Wood]);
        Assert.True(p.Purse[Purse.Ore] < 50);
        p.Purse.R = new[] { 50, 50, 0, 0, 0, 0, 0 };
        p.AiSupply = new int[7];
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, cost));
        Assert.True(p.Purse[Purse.Wood] < 50);
        Assert.Equal(50, p.Purse[Purse.Ore]);
    }

    [Fact]
    public void Market_trade_builds_a_marketplace_first_when_there_is_none()
    {
        // FUN_008e6d60: no marketplace → build one where the purse allows, its cost comes off before the trade.
        var g = f.NewGame("A2M1", 5);
        var p = g.Current;
        var t = g.S.Towns.First(x => x.Owner == p.Index);
        foreach (var x in g.S.Towns.Where(x => x.Owner == p.Index)) x.Built.Remove("TB_MARKETPLACE");
        Assert.Equal(Engine.BuildDenial.CanBuild, g.BuildCheck(t, "TB_MARKETPLACE", new Purse { R = Enumerable.Repeat(1_000_000, 7).ToArray() }));
        var mc = new Purse(g.Db.Building(t.Type, "TB_MARKETPLACE", 1)!.Cost).R;
        p.Purse.R = (int[])mc.Clone();
        p.Purse[Purse.Wood] += 200;
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, new[] { 0, 0, 0, 0, 0, 0, 1000 }));
        Assert.Equal(1, t.Level("TB_MARKETPLACE"));
        int q = Engine.Adventure.MarketRates(Purse.Wood, g.MarketplaceCount(p))[Purse.Gold];
        int give = (1000 - 1) / q + 1;
        Assert.Equal(200 - give, p.Purse[Purse.Wood]);
        Assert.Equal(give * q, p.Purse[Purse.Gold]);
    }

    [Fact]
    public void Market_trade_builds_every_counted_marketplace_against_the_purse_before_the_pass()
    {
        // FUN_008e6d60's real pass builds through town vf 0x6c = 00cd4a40, which charges nothing: each town is tested
        // against the purse as it was before the pass, so a purse that pays both marketplaces together builds both
        // (was: the second town was tested against the purse the first build had charged; the counts disagreed → fail).
        var g = f.NewGame("A2M1", 5);
        var p = g.Current;
        var mine = g.S.Towns.Where(x => x.Owner == p.Index).ToList();
        if (mine.Count < 2) g.S.Towns.First(x => x.Owner != p.Index).Owner = p.Index;
        var two = g.S.Towns.Where(x => x.Owner == p.Index).Take(2).ToList();
        foreach (var x in g.S.Towns.Where(x => x.Owner == p.Index)) x.Built.Remove("TB_MARKETPLACE");
        var big = new Purse { R = Enumerable.Repeat(1_000_000, 7).ToArray() };
        foreach (var x in two) Assert.Equal(Engine.BuildDenial.CanBuild, g.BuildCheck(x, "TB_MARKETPLACE", big));
        var c1 = new Purse(g.Db.Building(two[0].Type, "TB_MARKETPLACE", 1)!.Cost).R;
        var c2 = new Purse(g.Db.Building(two[1].Type, "TB_MARKETPLACE", 1)!.Cost).R;
        Assert.Equal(0, g.MarketplaceCount(p));
        p.Purse.R = c1.Zip(c2, (a, b) => a + b).ToArray();
        p.Purse[Purse.Wood] += 200;
        int d = p.Purse[Purse.Gold] + 1;   // one gold short: the trade runs
        Assert.True(OriginalAdventureAI.MarketTrade(g, p.Index, new[] { 0, 0, 0, 0, 0, 0, d }));
        Assert.All(two, x => Assert.Equal(1, x.Level("TB_MARKETPLACE")));
        int q = Engine.Adventure.MarketRates(Purse.Wood, g.MarketplaceCount(p))[Purse.Gold];
        int give = (d - 1) / q + 1;
        Assert.Equal(200 - give, p.Purse[Purse.Wood]);
        Assert.Equal(give * q, p.Purse[Purse.Gold]);
    }

    static (Engine.Adventure G, HeroState Com, HeroState Sup) TwoHeroes(Fixture f)
    {
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var com = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        var sup = StateCopy.Of(g.S).Heroes.First(x => x.Id == com.Id);
        sup.Id = g.S.Heroes.Max(x => x.Id) + 1;
        sup.Pos = com.Pos with { X = com.Pos.X + 1 };
        g.S.Heroes.Add(sup);
        return (g, com, sup);
    }

    [Fact]
    public void Transfer_rule_table_decides_who_takes()
    {
        // DAT_00f7a6f0[role(a) · 4 + role(b)]: commander with its own supplier → the commander takes (rule 6);
        // two collectors → nothing (0).
        var (g, com, sup) = TwoHeroes(f);
        var st = Stats(g);
        var ai = new OriginalAdventureAI();
        OriginalAdventureAI.SetRole(com, HeroRole.Commander, sup.Id);
        OriginalAdventureAI.SetRole(sup, HeroRole.Supplier, com.Id);
        var sides = ai.TransferSides(g, st, com, sup);
        Assert.NotNull(sides);
        Assert.Equal(com.Id, sides!.Value.Taker.Id);
        Assert.Equal(sup.Id, sides.Value.Giver.Id);
        OriginalAdventureAI.SetRole(com, HeroRole.Collector, sup.Id);
        OriginalAdventureAI.SetRole(sup, HeroRole.Collector, com.Id);
        Assert.Null(ai.TransferSides(g, st, com, sup));
    }

    [Fact]
    public void Commander_takes_the_stacks_that_raise_its_estimate_and_the_giver_keeps_one_creature()
    {
        // FUN_00cde140 / FUN_00cdd180: greedy moves while the taker's estimate grows; the giver hero's last stack
        // leaves one creature behind.
        var (g, com, sup) = TwoHeroes(f);
        var st = Stats(g);
        var ai = new OriginalAdventureAI();
        OriginalAdventureAI.SetRole(com, HeroRole.Commander, sup.Id);
        OriginalAdventureAI.SetRole(sup, HeroRole.Supplier, com.Id);
        string c = com.Army.Live().First().Creature;
        for (int i = 0; i < 7; i++) sup.Army[i] = null;
        sup.Army[0] = new Stack(c, 40);
        int before = com.Army.Live().Where(x => x.Creature == c).Sum(x => x.Count);
        ai.HeroesMeet(g, st, com, sup);
        Assert.Equal(before + 39, com.Army.Live().Where(x => x.Creature == c).Sum(x => x.Count));
        Assert.Equal(1, sup.Army.Live().Sum(x => x.Count));
        // FUN_00c5ab30: having met its partner, the supplier is a collector again.
        Assert.Equal(HeroRole.Collector, OriginalAdventureAI.Role(sup));
    }

    [Fact]
    public void Supplier_test_needs_more_than_ten_percent_for_the_commander()
    {
        // FUN_00c5af30: commander's estimate after the simulated transfer / before > 1.1; nothing changes in the game.
        var (g, com, sup) = TwoHeroes(f);
        var st = Stats(g);
        var ai = new OriginalAdventureAI();
        string c = com.Army.Live().First().Creature;
        for (int i = 0; i < 7; i++) sup.Army[i] = null;
        sup.Army[0] = new Stack(c, 500);
        g.NumberNewStacks();   // an army written straight into the state
        string hash = g.S.ComputeHash();
        Assert.True(ai.SupplierTest(g, st, sup, com, HeroRole.Collector, HeroRole.Commander));
        Assert.Equal(hash, g.S.ComputeHash());
        sup.Army[0] = new Stack(c, 2);
        sup.Army[1] = new Stack(c, 1);
        Assert.False(ai.SupplierTest(g, st, sup, com, HeroRole.Collector, HeroRole.Commander));
        Assert.False(ai.SupplierTest(g, st, sup, com, HeroRole.Freelancer, HeroRole.Commander));
    }

    [Fact]
    public void A_hero_in_an_own_town_goes_into_the_garrison_only_while_the_flag_is_off()
    {
        // FUN_009c3f20: runs when ConsiderGarrisoningHeroToImportantTown == 0 (stock Easy / Normal), needs a second
        // map hero and no garrison hero with a higher estimate.
        var (g, h, other) = TwoHeroes(f);
        var st = Stats(g);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        Assert.True(g.Apply(new Engine.MoveHeroCmd(h.Id, g.EntranceOf(t)) { Player = h.Owner }).Ok || h.InTown == t.Object);
        if (h.InTown != t.Object) { h.Pos = g.EntranceOf(t); h.InTown = t.Object; }
        var ai = new OriginalAdventureAI();
        Assert.True(st.Difficulty[2].ConsiderGarrisoningHeroToImportantTown);
        ai.GarrisonHeroInTown(g, st, st.Difficulty[2], h, t);
        Assert.False(h.Garrisoned);
        if (DataFixture.Mmh55)
        {
            // MMH55 sets ConsiderGarrisoningHeroToImportantTown on every row: this routine never garrisons.
            Assert.All(st.Difficulty, d => Assert.True(d.ConsiderGarrisoningHeroToImportantTown));
            OriginalAdventureAI.SetRole(h, HeroRole.Commander);
            ai.GarrisonHeroInTown(g, st, st.Difficulty[1], h, t);
            Assert.False(h.Garrisoned);
            return;   // hygiene: the MMH55 expectations are checked above; the rest is the stock data's
        }
        OriginalAdventureAI.SetRole(h, HeroRole.Collector, other.Id);
        ai.GarrisonHeroInTown(g, st, st.Difficulty[1], h, t);
        Assert.False(h.Garrisoned);
        OriginalAdventureAI.SetRole(h, HeroRole.Commander);
        Assert.False(st.Difficulty[1].ConsiderGarrisoningHeroToImportantTown);
        ai.GarrisonHeroInTown(g, st, st.Difficulty[1], h, t);
        Assert.True(h.Garrisoned);
    }

    [Fact]
    public void Battle_estimate_against_a_hero_adds_its_estimate_over_the_rival_players_and_skips_the_minimum()
    {
        // FUN_00bc3af0 with a defender hero and noMinimum (00bc3f48): (0, ftol(estimate / n + gain · aggressivity)),
        // even when the survival share is below 0.75.
        var (g, att, def) = TwoHeroes(f);
        var st = Stats(g);
        var diff = st.Difficulty[1];
        string c = att.Army.Live().First().Creature;
        for (int i = 0; i < 7; i++) { att.Army[i] = null; def.Army[i] = null; }
        att.Army[0] = new Stack(c, 12);
        def.Army[0] = new Stack(c, 10);
        def.Owner = g.S.Players.First(p => p.Index != att.Owner && p.Team != g.S.Players[att.Owner].Team).Index;
        double a = OriginalAdventureAI.AiArmyPower(g, st, diff, att.Army.Live(), att), e = OriginalAdventureAI.AiArmyPower(g, st, diff, def.Army.Live(), def);
        Assert.True(OriginalAdventureAI.Survival(a, e, false) < 0.75);
        Assert.Null(OriginalAdventureAI.FightValue(g, st, diff, att, def.Army.Live().ToList(), null, 1.0, false));
        var (state, v) = OriginalAdventureAI.BattleEstimate(g, st, diff, att.Army.Live(), att, def.Army.Live(), def, def.Owner, noMinimum: true, siege: false, unseen: false);
        Assert.Equal(0, state);
        int n = Math.Max(1, g.S.Players.Count(p => p.Team != g.S.Players[att.Owner].Team));
        long est = new OriginalAdventureAI().HeroEstimate(g, st, def, HeroRole.Freelancer) / n;
        var cr = g.Core.Creatures[c];
        int exp = (int)att.Experience;
        double gain = OriginalAdventureAI.LevelValue(g, st, exp + 10 * (cr.Exp != 0 ? cr.Exp : cr.Health)) - OriginalAdventureAI.LevelValue(g, st, exp);
        double k = (float)(g.S.Players[def.Owner].Human ? diff.AttackHumanAggressivityCoef : diff.AttackComputerAggressivityCoef);
        Assert.Equal((long)(est + gain * k), v);
        // Equal armies: refused (A ≤ E).
        att.Army[0]!.Count = 10;
        Assert.Equal(-1, OriginalAdventureAI.BattleEstimate(g, st, diff, att.Army.Live(), att, def.Army.Live(), def, def.Owner, true, false, false).State);
    }

    [Fact]
    public void A_hunter_against_a_victims_goal_hero_gets_state_3()
    {
        // 0x00bc3d94..0x00bc3df0: PB_HUNTER attacker, PB_VICTIM owner, the hero in the owner's strategic goals
        // (00c214d0: group +0x28 objects = its primary HERO_MUST_SURVIVE heroes, 00b41a90) → 009d1250 merge (3, 0).
        var (g, att, def) = TwoHeroes(f);
        var st = Stats(g);
        var diff = st.Difficulty[1];
        string c = att.Army.Live().First().Creature;
        for (int i = 0; i < 7; i++) { att.Army[i] = null; def.Army[i] = null; }
        att.Army[0] = new Stack(c, 12);
        def.Army[0] = new Stack(c, 10);
        def.Owner = g.S.Players.First(p => p.Index != att.Owner && p.Team != g.S.Players[att.Owner].Team).Index;
        var victim = g.S.Players.First(p => p.Index == def.Owner);
        var saved = (g.Map.Players[att.Owner].Behaviour, g.Map.Players[def.Owner].Behaviour);
        (int, long) Est() => OriginalAdventureAI.BattleEstimate(g, st, diff, att.Army.Live(), att, def.Army.Live(), def, def.Owner, true, false, false);
        try
        {
            var (s0, v0) = Est();
            Assert.Equal(0, s0);
            g.Map.Players[att.Owner].Behaviour = "PB_HUNTER";
            g.Map.Players[def.Owner].Behaviour = "PB_VICTIM";
            Assert.Equal((0, v0), Est());
            victim.GoalHeroes.Add(def.Id);
            Assert.Equal((3, v0), Est());
            g.Map.Players[def.Owner].Behaviour = "PB_RANDOM";
            Assert.Equal((0, v0), Est());
        }
        finally
        {
            victim.GoalHeroes.Remove(def.Id);
            g.Map.Players[att.Owner].Behaviour = saved.Item1;
            g.Map.Players[def.Owner].Behaviour = saved.Item2;
        }
    }

    [Fact]
    public void Siege_estimate_weighs_defending_shooters()
    {
        // FUN_00bc3af0 arg 6 (the threat defence test): defender sum in mode 2 (shooters × SiegeShootersCoef).
        var (g, h, _) = TwoHeroes(f);
        var st = Stats(g);
        var diff = st.Difficulty[1];
        h.Level = 1;
        var shooter = g.Core.Creatures.Values.First(x => x.Shots > 0 && x.Power > 0);
        var def = new List<Stack> { new(shooter.Id, 10) };
        Assert.Equal((long)(shooter.Power * 10 * (double)(float)st.SiegeShootersCoef), OriginalAdventureAI.AiArmyPower(g, st, diff, def, null, 2));
        var att = new List<Stack> { new(shooter.Id, 15) };
        // Without an attacker hero there is no experience gain, so the value is 0 and the attacker does not "win".
        Assert.False(OriginalAdventureAI.AttackerWins(g, st, diff, att, null, def, null));
        Assert.True(OriginalAdventureAI.AttackerWins(g, st, diff, att, h, def, null));
        Assert.Equal(st.SiegeShootersCoef >= 1.5, !OriginalAdventureAI.AttackerWins(g, st, diff, att, h, def, null, -1, siege: true));
    }
}
