using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Adventure AI audit (docs/rules/AUDIT_AI.md): formulas and gates traced in H5_Game.exe.</summary>
[Collection("adv")]
public class AiAuditTests(Fixture f)
{
    [Fact]
    public void Old_target_bonus_multiplies_and_adds_twenty()
    {
        // FUN_00a78940 at 0x00a78a67: v >= 0 → ftol(v · mult) + 20; v < 0 → ftol((float)v / mult) + 20.
        Assert.Equal(1520, OriginalAdventureAI.OldTargetValue(1000, 1.5f));
        Assert.Equal(20, OriginalAdventureAI.OldTargetValue(0, 1.5f));
        Assert.Equal(-646, OriginalAdventureAI.OldTargetValue(-1000, 1.5f));
    }

    [Fact]
    public void Random_factor_only_lowers_a_positive_value()
    {
        // FUN_00a78940 at 0x00a78ab7: r = Range(1, R) + 100 − R ∈ [101 − R, 100]; v > 0 → max(1, ftol(r·v·0.01f)).
        // 0.01f is 0.0099999998, and _ftol truncates: 76·1000·0.01f = 759.99998 → 759.
        Assert.Equal(759, OriginalAdventureAI.RandomizedValue(1000, 1, 25));
        Assert.Equal(999, OriginalAdventureAI.RandomizedValue(1000, 25, 25));
        Assert.Equal(1, OriginalAdventureAI.RandomizedValue(1, 1, 25));
        // v <= 0 → ftol(v / r · 100): a negative value gets worse.
        Assert.Equal(-1315, OriginalAdventureAI.RandomizedValue(-1000, 1, 25));
        Assert.Equal(0, OriginalAdventureAI.RandomizedValue(0, 1, 25));
    }

    [Fact]
    public void Distance_discount_divides_by_cost_over_average_terrain_cost()
    {
        // FUN_00a7b630 at 0x00a7b9b0: positive candidates beyond SearchAverageTerrainCost are worth v·T/cost, ≥ 5.
        Assert.Equal(200, OriginalAdventureAI.DiscountedValue(0, 1000, 500, 100));
        Assert.Equal(1000, OriginalAdventureAI.DiscountedValue(0, 1000, 100, 100));
        Assert.Equal(5, OriginalAdventureAI.DiscountedValue(0, 10, 1000, 100));
        Assert.Equal(-100, OriginalAdventureAI.DiscountedValue(0, -100, 500, 100));
        // A positive state (attractor priority 2 → state 3) is discounted whatever its value: at least 5.
        Assert.Equal(5, OriginalAdventureAI.DiscountedValue(3, -100, 500, 100));
    }

    [Fact]
    public void Higher_state_outranks_any_value_and_ties_keep_the_first()
    {
        Assert.True(OriginalAdventureAI.Better(3, 5, 0, 1_000_000_000));
        Assert.False(OriginalAdventureAI.Better(0, 1_000_000_000, 3, 5));
        Assert.False(OriginalAdventureAI.Better(0, 100, 0, 100));
        Assert.True(OriginalAdventureAI.Better(0, 101, 0, 100));
    }

    [Fact]
    public void Weakest_hero_by_primary_stats_acts_first()
    {
        // FUN_00869770: lowest attack + defence + spell power + knowledge among unfinished heroes; ties → earlier.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        g.S.Heroes.RemoveAll(h => h.Owner == me);
        var strong = new HeroState { Id = 9001, Owner = me, Attack = 5, Defence = 5, SpellPower = 5, Knowledge = 5 };
        var weak = new HeroState { Id = 9002, Owner = me, Attack = 1, Defence = 1, SpellPower = 1, Knowledge = 1 };
        var weakToo = new HeroState { Id = 9003, Owner = me, Attack = 0, Defence = 2, SpellPower = 1, Knowledge = 1 };
        var off = new HeroState { Id = 9004, Owner = me, MovePoints = 0 };
        // Away from the map's edge (a cell off the map counts as a free step in 008db210); move points for a step.
        var at = new Map.Tile(10, 10, 0);
        foreach (var x in new[] { strong, weak, weakToo, off }) x.Pos = at;
        foreach (var x in new[] { strong, weak, weakToo }) x.MovePoints = 1500;
        g.S.Heroes.AddRange(new[] { strong, weak, weakToo, off });
        var done = new HashSet<int>();
        Assert.Same(weak, OriginalAdventureAI.NextHero(g, me, done));
        done.Add(weak.Id);
        Assert.Same(weakToo, OriginalAdventureAI.NextHero(g, me, done));
        done.Add(weakToo.Id);
        Assert.Same(strong, OriginalAdventureAI.NextHero(g, me, done));
        done.Add(strong.Id);
        Assert.Null(OriginalAdventureAI.NextHero(g, me, done));
        Assert.Contains(off.Id, done);   // a hero that cannot make a step (vf 0x44, 008db210) is finished without acting
    }

    [Fact]
    public void Hiring_gates_follow_the_hire_phase()
    {
        // FUN_0086b0a0: heroes < max − not-for-hire; heroes < base + perTown·towns; computer heroes < global limit
        // (only checked when the player already has a hero).
        var g = f.NewGame("A2M1", 5);
        var me = g.Current;
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[1] with { HireHeroesBase = 1, HireHeroesPerTown = 1, HireHeroesGlobalLimit = 100 };
        Assert.True(OriginalAdventureAI.HiringAllowed(g, me, 0, 0, diff));
        Assert.False(OriginalAdventureAI.HiringAllowed(g, me, 1, 0, diff));
        Assert.True(OriginalAdventureAI.HiringAllowed(g, me, 1, 1, diff));
        int computers = OriginalAdventureAI.ComputerHeroes(g);
        var capped = diff with { HireHeroesGlobalLimit = computers };
        Assert.False(OriginalAdventureAI.HiringAllowed(g, me, 1, 5, capped));
        Assert.True(OriginalAdventureAI.HiringAllowed(g, me, 0, 5, capped));
        me.HeroesNotForHire = Engine.Adventure.MaxHeroesPerPlayer - 1;
        Assert.False(OriginalAdventureAI.HiringAllowed(g, me, 1, 5, diff));
    }

    [Fact]
    public void Computer_town_growth_scales_with_the_difficulty_coefficient()
    {
        // FUN_00cd27b0: trunc(n·c + (week·c − trunc(0.01 + week·c))), c clamped to [0, 10]; both FISTP under OR AH,0xc
        // (00cd2900, 00cd2930), so the carry is week·c's fraction (half-to-even rounding gave 1, 2, 2, 2 below).
        Assert.Equal(7, Engine.Adventure.ComputerTownGrowth(7, 1.0, 3));
        Assert.Equal(2, Engine.Adventure.ComputerTownGrowth(3, 0.5, 1));   // 1.5 + 0.5 → 2
        Assert.Equal(1, Engine.Adventure.ComputerTownGrowth(3, 0.5, 2));   // 1.5 + 0 → 1
        Assert.Equal(2, Engine.Adventure.ComputerTownGrowth(5, 0.5, 2));   // 2.5 → 2
        Assert.Equal(3, Engine.Adventure.ComputerTownGrowth(5, 0.5, 1));   // 2.5 + 0.5 → 3
        Assert.Equal(0, Engine.Adventure.ComputerTownGrowth(5, -3, 1));
        Assert.Equal(50, Engine.Adventure.ComputerTownGrowth(5, 20, 1));
    }

    [Fact]
    public void Neutral_town_growth_is_halved_and_human_towns_are_untouched()
    {
        var g = f.NewGame("A2M1", 5, humans: 1);
        var t = g.S.Towns[0];
        int owner = t.Owner;
        t.Owner = -1;
        Assert.Equal(3, g.OwnerAdjustedGrowth(t, 7));
        var human = g.S.Players.First(p => p.Human);
        t.Owner = human.Index;
        Assert.Equal(7, g.OwnerAdjustedGrowth(t, 7));
        t.Owner = owner;
    }

    [StockFact]
    public void Easy_computer_towns_grow_at_half_rate_on_stock_data()
    {
        var g = f.NewGame("A2M1", 5);
        g.S.Difficulty = 0;
        var t = g.S.Towns.First(x => x.Owner >= 0);
        g.S.Players[t.Owner].Human = false;
        Assert.Equal(Engine.Adventure.ComputerTownGrowth(8, 0.5, g.S.Week), g.OwnerAdjustedGrowth(t, 8));
        Assert.Equal(4, g.OwnerAdjustedGrowth(t, 8));
    }

    [Fact]
    public void Level_up_keeps_every_option_with_the_maximum_value()
    {
        // FUN_004e6d30 case 3: max starts at 0, v ≥ max joins, v > max clears first.
        Assert.Equal(new[] { 1, 3 }, OriginalAdventureAI.BestLevelUpOptions(new[] { 100, 300, 200, 300 }));
        Assert.Equal(new[] { 0, 1 }, OriginalAdventureAI.BestLevelUpOptions(new[] { -1, 0 }));   // the empty list takes −1, 0 ≥ max 0 joins
        Assert.Equal(new[] { 0 }, OriginalAdventureAI.BestLevelUpOptions(new[] { -1, -1 }));
        Assert.Empty(OriginalAdventureAI.BestLevelUpOptions(System.Array.Empty<int>()));
    }

    [Fact]
    public void Skill_value_reads_the_races_table_by_role()
    {
        // FUN_00c5abd0: Skills.xdb AIRacesValues[town type − 3], role 1 Commander, 2/3 CollectorSupplier, 0 Freelancer.
        var g = f.NewGame("A2M1", 5);
        // MMH55 gives Logistics 1000 everywhere; its Dark Magic has Sylvan 1000 / 10 / 1000, Haven 1000 / 1000 / 1000.
        string skill = DataFixture.Pick("HERO_SKILL_LOGISTICS", "HERO_SKILL_DARK_MAGIC");
        var (commander, supplier, freelancer) = DataFixture.Pick((3000, 4000, 1000), (1000, 10, 1000));
        Assert.Equal(commander, OriginalAdventureAI.SkillAiValue(g, "TOWN_PRESERVE", HeroRole.Commander, skill));
        Assert.Equal(supplier, OriginalAdventureAI.SkillAiValue(g, "TOWN_PRESERVE", HeroRole.Supplier, skill));
        Assert.Equal(freelancer, OriginalAdventureAI.SkillAiValue(g, "TOWN_HEAVEN", HeroRole.Freelancer, skill));
        Assert.Equal(-1, OriginalAdventureAI.SkillAiValue(g, "TOWN_NO_TYPE", HeroRole.Commander, skill));
    }

    [Fact]
    public void Roles_pick_the_heaviest_commanders_and_give_each_the_nearest_partner()
    {
        // FUN_00869ad0: k = min((n + 1) / 3 + 1, n) commanders from the top of the ascending weight list; each takes the
        // nearest remaining hero (squared distance) as its collector; the rest are freelancers.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[1];
        HeroState H(int id, int level, int x) => new() { Id = id, Owner = me, Level = level, Pos = new H5.Adventure.Map.Tile(x, 0, 0) };
        var heroes = new List<HeroState> { H(1, 1, 0), H(2, 9, 10), H(3, 5, 20), H(4, 1, 12), H(5, 2, 40) };
        var ai = new OriginalAdventureAI();
        var roles = ai.AssignRoles(g, heroes, st, diff);
        // n = 5 → k = 3: levels 9, 5, 2 command (all start as freelancers, so the weight follows the level).
        Assert.Equal(HeroRole.Commander, roles[2]);
        Assert.Equal(HeroRole.Commander, roles[3]);
        Assert.Equal(HeroRole.Commander, roles[5]);
        // hero 2 (x 10) takes hero 4 (x 12); hero 3 (x 20) then takes hero 1; hero 5 gets nobody.
        Assert.Equal(HeroRole.Collector, roles[4]);
        Assert.Equal(HeroRole.Collector, roles[1]);
    }

    [Fact]
    public void Idle_heroes_go_into_their_town_garrison_and_come_out_last()
    {
        // FUN_00868640: a finished commander/freelancer in its own town is garrisoned unless BlockTownGarrisonForAI;
        // FUN_00869770: with no hero left on the map an AI garrison hero with move points comes out.
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        foreach (var x in g.S.Heroes.Where(x => x != h && x.InTown == t.Object)) x.InTown = -1;
        h.InTown = t.Object;
        h.Garrisoned = false;
        if (h.Army.StackCount() == 0) h.Army[0] = new Stack("CREATURE_PEASANT", 5);
        System.Array.Fill(t.Garrison, null);
        OriginalAdventureAI.FinishHero(g, h, HeroRole.Collector);   // collectors / suppliers stay out (0086b5e0)
        Assert.False(h.Garrisoned);
        t.AiGarrisonBlocked = true;
        OriginalAdventureAI.FinishHero(g, h, HeroRole.Commander);
        Assert.False(h.Garrisoned);
        t.AiGarrisonBlocked = false;
        OriginalAdventureAI.FinishHero(g, h, HeroRole.Commander);
        Assert.True(h.Garrisoned);
        Assert.Null(OriginalAdventureAI.NextHero(g, me, new HashSet<int>(g.S.Heroes.Where(x => x != h).Select(x => x.Id))));
        h.MovePoints = 0;
        Assert.Null(OriginalAdventureAI.HeroOutOfGarrison(g, me, new HashSet<int>()));
        h.MovePoints = 1000;
        Assert.Same(h, OriginalAdventureAI.HeroOutOfGarrison(g, me, new HashSet<int>()));
        Assert.False(h.Garrisoned);
        // 004f58e0 swaps with an own visitor there: the visitor goes into the garrison, the garrison hero comes out.
        h.Garrisoned = true;
        var v = g.S.Heroes.FirstOrDefault(x => x.Alive && x.Owner == me && x != h);
        if (v != null)
        {
            v.InTown = t.Object;
            v.Garrisoned = false;
            System.Array.Fill(t.Garrison, null);
            Assert.Same(h, OriginalAdventureAI.HeroOutOfGarrison(g, me, new HashSet<int>()));
            Assert.False(h.Garrisoned);
            Assert.True(v.Garrisoned);
        }
    }

    [Fact]
    public void Search_limits_follow_the_wave_spread_attempts()
    {
        // FUN_0086c010: 1500 doubling over 6 attempts; roles 1..3 Near then Far (2 attempts); a remembered target
        // raises the first limit to cost + 200 + move points; a player in danger searches Far once.
        var diff = AdventureAiStats.Load(f.Core).Difficulty[1] with { RolesSearchNearMaxCost = 700, RolesSearchFarMaxCost = 32000 };
        Assert.Equal(new[] { 1500, 3000, 6000, 12000, 24000, 48000 }, OriginalAdventureAI.SearchLimits(HeroRole.Freelancer, diff, null, 2000, false));
        Assert.Equal(new[] { 700, 32000 }, OriginalAdventureAI.SearchLimits(HeroRole.Commander, diff, null, 2000, false));
        Assert.Equal(new[] { 2700, 32000 }, OriginalAdventureAI.SearchLimits(HeroRole.Collector, diff, 500, 2000, false));
        Assert.Equal(new[] { 1500, 3000, 6000, 12000, 24000, 48000 }, OriginalAdventureAI.SearchLimits(HeroRole.Freelancer, diff, 100, 1000, false));
        Assert.Equal(new[] { 32000 }, OriginalAdventureAI.SearchLimits(HeroRole.Freelancer, diff, null, 2000, true));
    }

    [Fact]
    public void Fight_estimate_uses_power_sums_square_law_survival_and_experience_value()
    {
        var g = f.NewGame("A2M1", 5);
        var st = AdventureAiStats.Load(f.Core);
        var diff = st.Difficulty[1] with { ArmyPowerCoefBonusPerHeroLevel = 0.1 };
        // 004ea520: the level factor is truncated: 1 below level 10, 2 from level 10.
        Assert.Equal(1, OriginalAdventureAI.HeroLevelFactor(new HeroState { Level = 9 }, diff));
        Assert.Equal(2, OriginalAdventureAI.HeroLevelFactor(new HeroState { Level = 10 }, diff));
        // 00bc3f90: Lanchester survival, quartered losses when no human sees the tile.
        Assert.Equal(1.0, OriginalAdventureAI.Survival(100, 10, false));
        // 00bc3fb6..00bc3fdb: every step chopped to 24 bits: chop(sqrt(3)) / 2 = 0.86602538824 (the double gave 0.86602540378).
        float s = H5.Core.Numerics.X87.Div(H5.Core.Numerics.X87.Sqrt(3), 2.0);
        Assert.Equal(0.86602538824081421, (double)s, 15);
        Assert.Equal(s, OriginalAdventureAI.Survival(2, 1, false));
        Assert.Equal(H5.Core.Numerics.X87.Sub(1f, H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(1f, s), 0.25)), OriginalAdventureAI.Survival(2, 1, true));
        // 004e9fe0: ValueOfHeroLevelPow2 · (level + progress)².
        Assert.Equal(st.ValueOfHeroLevelPow2, OriginalAdventureAI.LevelValue(g, st, 0));
        Assert.Equal((long)(st.ValueOfHeroLevelPow2 * 1.5 * 1.5), OriginalAdventureAI.LevelValue(g, st, 500));
        // 00bc3af0 for a monster with no rival armies (m = 0): the experience value of the kill.
        int me = g.Current.Index;
        g.S.Heroes.RemoveAll(x => x.Owner != me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        h.Level = 1; h.Experience = 0;
        System.Array.Fill(h.Army, null);
        h.Army[0] = new Stack("CREATURE_ARCHANGEL", 10);
        var peasants = new List<Stack> { new("CREATURE_PEASANT", 20) };
        var c = f.Core.Creatures["CREATURE_PEASANT"];
        int gained = 20 * (c.Exp != 0 ? c.Exp : c.Health);
        long expect = OriginalAdventureAI.LevelValue(g, st, gained) - OriginalAdventureAI.LevelValue(g, st, 0);
        Assert.Equal(expect, OriginalAdventureAI.MonsterFightValue(g, st, diff, h, peasants, false));
        // A ≤ E refuses (state −1).
        Assert.Null(OriginalAdventureAI.MonsterFightValue(g, st, diff, h, new List<Stack> { new("CREATURE_ARCHANGEL", 10) }, false));
        // Survival below 0.75 refuses: E = 0.7 A gives sqrt(1 − 0.49) ≈ 0.71.
        int power = f.Core.Creatures["CREATURE_ARCHANGEL"].Power * 10, pp = System.Math.Max(1, c.Power);
        Assert.Null(OriginalAdventureAI.MonsterFightValue(g, st, diff, h, new List<Stack> { new("CREATURE_PEASANT", power * 7 / 10 / pp) }, false));
    }
}
