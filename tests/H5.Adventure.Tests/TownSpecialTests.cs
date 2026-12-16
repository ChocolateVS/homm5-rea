using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Faction town buildings with their own screens (exe creature transformer FUN_00cd36c0 / FUN_00cd07f0).</summary>
[Collection("adv")]
public class TownSpecialTests(Fixture f)
{
    static (Engine.Adventure G, TownState T, HeroState H) HavenWithKnight(Fixture f)
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        t.Type = "TOWN_HEAVEN";
        t.Built["TB_SPECIAL_1"] = 1;
        t.Built["TB_DWELLING_2"] = 1;
        t.Built["TB_DWELLING_3"] = 1;
        t.TrainingPoints = 7;
        h.Class = "HERO_CLASS_KNIGHT";
        h.Specialization = "";
        h.Perks.Clear();
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_TRAINING");
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Basic));
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        Array.Fill(h.Army, null);
        h.Army[0] = new Stack("CREATURE_PEASANT", 5);
        g.Current.Purse[Purse.Gold] = 100000;
        return (g, t, h);
    }

    [Fact]
    public void TrainingCostsThreeTimesTheTargetAndSpendsPoints()
    {
        var (g, t, h) = HavenWithKnight(f);
        var q = g.TrainingQuote(t, h, 0);
        Assert.Equal(TrainStatus.Ok, q.Status);
        Assert.Equal("CREATURE_ARCHER", q.Target);
        // Archer 50 gold · BaseCostMultiplier 3 (stock): factor chop(300 · 0.01f) = 2.9999998 (00cd3a7c, 0.01f is below
        // 0.01), scale chop(5 · factor) = 14.999998, 50 · scale = 749.99994 → 749 (009d0d10). MMH55 70 gold · "2.2", which
        // the exe reads as 2.1999998f (0x00a487b0): 5 · 70 · 2.1999998 = 769.99994 → 769.
        int cost = DataFixture.Pick(749, 769);
        Assert.Equal(cost, q.Cost.Gold);
        var r = g.Apply(new TrainCreatureCmd(t.Object, h.Id, 0) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal("CREATURE_ARCHER", h.Army[0]!.Creature);
        Assert.Equal(5, h.Army[0]!.Count);
        Assert.Equal(2, t.TrainingPoints);
        Assert.Equal(100000 - cost, g.Current.Purse[Purse.Gold]);
        // Archers → Footmen: only 2 points left for 5 creatures.
        Assert.Equal(TrainStatus.LimitReached, g.TrainingQuote(t, h, 0).Status);
    }

    [Fact]
    public void DiscountsFollowTheExeFormula()
    {
        var (g, t, h) = HavenWithKnight(f);
        // Advanced Training (−15) + Expert Trainer (−35): factor (100 − 50)·3·0.01 = 1.5. MMH55 sets both discounts to 0
        // (SkillTraining_CostDiscountPerLevel, ExpertTrainer_CostDiscount): factor 2.2, 5 Archers at 70 gold.
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_TRAINING");
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Advanced));
        h.Perks.Add("HERO_SKILL_EXPERT_TRAINER");
        Assert.Equal(DataFixture.Pick(50, 0), g.TrainingDiscount(h));
        Assert.Equal(DataFixture.Pick(374, 769), g.TrainingQuote(t, h, 0).Cost.Gold);   // stock chop(150 · 0.01f) = 1.4999999 → 374.99997
        // Suzerain at level 10: Base 1 + (9 / 3)·1 = 4 more (MMH55 LevelDivisor 2: 1 + 9 / 2 = 5).
        h.Specialization = "HERO_SPEC_SUZERAIN";
        h.Level = 10;
        Assert.Equal(DataFixture.Pick(54, 5), g.TrainingDiscount(h));
        // trunc(chop(50 · chop(5 · chop(138 · 0.01f)))) = trunc(344.99997) = 344 under the chop control word; MMH55
        // trunc(70 · (5 · (95·2.2f·0.01f))) = 731.
        Assert.Equal(DataFixture.Pick(344, 731), g.TrainingQuote(t, h, 0).Cost.Gold);
    }

    [Fact]
    public void TrainingChecksFollowTheQuoteOrder()
    {
        var (g, t, h) = HavenWithKnight(f);
        h.Army[1] = new Stack("CREATURE_GRIFFIN", 1);
        Assert.Equal(TrainStatus.NotTrainable, g.TrainingQuote(t, h, 1).Status);
        h.Army[1] = new Stack("CREATURE_PALADIN", 1);
        Assert.Equal(TrainStatus.TopTier, g.TrainingQuote(t, h, 1).Status);
        h.Army[1] = new Stack("CREATURE_SWORDSMAN", 1);
        Assert.Equal(TrainStatus.NoDwelling, g.TrainingQuote(t, h, 1).Status);   // priests need TB_DWELLING_5
        h.Class = "HERO_CLASS_WIZARD";
        Assert.Equal(TrainStatus.NotKnight, g.TrainingQuote(t, h, 0).Status);
        h.Class = "HERO_CLASS_KNIGHT";
        t.Built.Remove("TB_SPECIAL_1");
        Assert.Equal(TrainStatus.NoBuilding, g.TrainingQuote(t, h, 0).Status);
        t.Built["TB_SPECIAL_1"] = 1;
        g.Current.Purse[Purse.Gold] = 10;
        Assert.Equal(TrainStatus.NoResources, g.TrainingQuote(t, h, 0).Status);
    }

    [Fact]
    public void TrainingPointsResetWeeklyAndGrowWithTheHallOfHeroes()
    {
        var (g, t, h) = HavenWithKnight(f);
        Assert.Equal(7, g.TrainingPointsMax(t));
        t.Built["TB_SPECIAL_2"] = 1;
        Assert.Equal(20, g.TrainingPointsMax(t));
        t.TrainingPoints = 0;
        while (g.S.DayOfWeek != 7) g.Apply(new EndTurnCmd { Player = g.Current.Index });
        while (g.S.DayOfWeek != 1) g.Apply(new EndTurnCmd { Player = g.Current.Index });
        Assert.Equal(20, t.TrainingPoints);
    }

    [Fact]
    public void NecropolisShrineTurnsLivingStacksIntoTheUndeadOfTheirTier()
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        t.Type = "TOWN_NECROMANCY";
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_ARCHER", 9);       // tier 2
        t.Garrison[1] = new Stack("CREATURE_SKELETON", 5);     // undead
        t.Garrison[2] = new Stack("CREATURE_GRIFFIN", 4);      // tier 4
        Assert.Equal(TrainStatus.NoBuilding, g.TransformQuote(t, null, 0).Status);
        t.Built["TB_SPECIAL_2"] = 1;
        t.Built.Remove("TB_DWELLING_2");
        Assert.Equal(TrainStatus.NoDwelling, g.TransformQuote(t, null, 0).Status);
        t.Built["TB_DWELLING_2"] = 1;
        Assert.Equal(TrainStatus.NotTrainable, g.TransformQuote(t, null, 1).Status);
        int gold = g.Current.Purse[Purse.Gold];
        var r = g.Apply(new TransformCreatureCmd(t.Object, -1, 0) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal("CREATURE_WALKING_DEAD", t.Garrison[0]!.Creature);
        Assert.Equal(9, t.Garrison[0]!.Count);
        Assert.Equal(gold, g.Current.Purse[Purse.Gold]);
        t.Built["TB_DWELLING_4"] = 1;
        Assert.Equal("CREATURE_VAMPIRE", g.TransformQuote(t, null, 2).Target);
    }

    [Fact]
    public void InfernoPitTurnsHitPointsIntoExperience()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        t.Type = "TOWN_INFERNO";
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        h.Perks.Clear();
        h.Skills.Clear();
        h.Artifacts.Clear();
        Array.Fill(h.Army, null);
        h.Army[0] = new Stack("CREATURE_IMP", 10);
        h.Army[1] = new Stack("CREATURE_IMP", 1);
        t.Built.Remove("TB_SPECIAL_5");
        Assert.Equal(TrainStatus.NoBuilding, g.SacrificeQuote(t, h, 0, growth: false).Status);
        t.Built["TB_SPECIAL_5"] = 1;
        int hp = f.Core.Creatures["CREATURE_IMP"].Health;
        var (status, exp) = g.SacrificeQuote(t, h, 0, growth: false);
        Assert.Equal(TrainStatus.Ok, status);
        Assert.Equal(10L * hp, exp);
        // FUN_004bc470 ends with the next-battle hit points percent (hero vf 0x330 +0x10): (p·hp + 50) / 100.
        h.NextBattleHitPoints = 15;
        Assert.Equal(10L * ((115 * hp + 50) / 100), g.SacrificeQuote(t, h, 0, growth: false).Value);
        h.NextBattleHitPoints = -200;
        Assert.Equal(0L, g.SacrificeQuote(t, h, 0, growth: false).Value);
        h.NextBattleHitPoints = 0;
        Assert.Equal(TrainStatus.NoHero, g.SacrificeQuote(t, null, 0, growth: false).Status);
        // FUN_00cd07f0 mode 1 adds the value through hero +0x198 without the +0x19c modifiers: Learning adds nothing.
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Expert));
        long before = h.Experience;
        var r = g.Apply(new SacrificeForExperienceCmd(t.Object, h.Id, 0) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(h.Army[0]);
        Assert.Equal(before + 10L * hp, h.Experience);
    }

    [Fact]
    public void RitualPitBonusesFollowTheExeThresholds()
    {
        Assert.Equal((0, 0), Engine.Adventure.RitualPitBonus(299));
        Assert.Equal((1, 0), Engine.Adventure.RitualPitBonus(300));       // 150·2
        Assert.Equal((2, 0), Engine.Adventure.RitualPitBonus(1199));      // 150·4 ≤ 1199 < 150·8 and < 400·3
        Assert.Equal((3, 1), Engine.Adventure.RitualPitBonus(1200));      // 150·8 and 400·3
        Assert.Equal((5, 2), Engine.Adventure.RitualPitBonus(4800));      // 150·32; 400·9 ≤ 4800 < 400·27
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        t.Type = "TOWN_DUNGEON";
        t.Built["TB_SPECIAL_3"] = 1;
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 30);
        int hp = f.Core.Creatures["CREATURE_PEASANT"].Health;
        var r = g.Apply(new SacrificeForGrowthCmd(t.Object, -1, 0) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(30 * hp, t.SacrificedHitPoints);
        Assert.Null(t.Garrison[0]);
    }

    [Fact]
    public void SlaveMarketPaysTheGoldShareByMarketplaces()
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        foreach (var other in g.S.Towns.Where(x => x.Owner == g.Current.Index && x != t)) other.Built.Remove("TB_MARKETPLACE");
        t.Type = "TOWN_STRONGHOLD";
        t.Specialization = null;
        t.Built["TB_SPECIAL_5"] = 1;
        t.Built.Remove("TB_MARKETPLACE");
        Array.Fill(t.Garrison, null);
        t.Garrison[0] = new Stack("CREATURE_ARCHER", 10);       // 50 gold each (MMH55 70)
        // SlaveMarketConsts BasePercents: stock 95, MMH55 45; BonusPercentsPerMarketplace 5.
        int worth = 10 * DataFixture.Pick(50, 70), pct = DataFixture.Pick(95, 45);
        var q = g.SlaveMarketQuoteFor(t, null, 0);
        Assert.True(q.Removable && q.Sellable);
        Assert.Equal(worth * pct / 100, q.Price.Gold);
        t.Built["TB_MARKETPLACE"] = 1;
        Assert.Equal(worth * (pct + 5) / 100, g.SlaveMarketQuoteFor(t, null, 0).Price.Gold);
        int gold = g.Current.Purse[Purse.Gold];
        var r = g.Apply(new SellCreatureCmd(t.Object, -1, 0) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Null(t.Garrison[0]);
        Assert.Equal(gold + worth * (pct + 5) / 100, g.Current.Purse[Purse.Gold]);
    }

    [Fact]
    public void SlaveMarketKeepsAHerosLastStack()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        var t = g.S.Towns.First(x => x.Owner == h.Owner);
        t.Type = "TOWN_STRONGHOLD";
        t.Built["TB_SPECIAL_5"] = 1;
        h.Pos = g.EntranceOf(t);
        h.InTown = t.Object;
        Array.Fill(h.Army, null);
        h.Army[0] = new Stack("CREATURE_GOBLIN", 10);
        h.Army[3] = new Stack("CREATURE_GOBLIN", 2);
        // CArmy +0x18 (FUN_00c66e90) asks the army owner's policy; a hero keeps one stack, a garrison none.
        Assert.True(g.SlaveMarketQuoteFor(t, h, 3).Removable);
        Assert.True(g.Apply(new SellCreatureCmd(t.Object, h.Id, 3) { Player = g.Current.Index }).Ok);
        var q = g.SlaveMarketQuoteFor(t, h, 0);
        Assert.False(q.Removable);
        Assert.False(g.Apply(new SellCreatureCmd(t.Object, h.Id, 0) { Player = g.Current.Index }).Ok);
        Assert.Equal(10, h.Army[0]!.Count);
    }

    [Fact]
    public void FavoredEnemiesNeedTwiceTheWeeklyGrowthKilledOfTheLine()
    {
        var g = f.NewGame();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_AVENGER");
        h.Skills.Add(new SkillEntry("HERO_SKILL_AVENGER", Mastery.Advanced));
        h.Kills.Clear();
        int growth = f.Core.Creatures["CREATURE_PEASANT"].WeeklyGrowth;
        Assert.False(g.FavoriteEnemyAllowed(h, "CREATURE_PEASANT"));
        // Kills of the upgrades count for the base creature (009a8be0 sums creature +0x104).
        h.Kills["CREATURE_PEASANT"] = growth;
        h.Kills["CREATURE_MILITIAMAN"] = growth - 1;
        Assert.False(g.FavoriteEnemyAllowed(h, "CREATURE_PEASANT"));
        h.Kills["CREATURE_LANDLORD"] = 1;
        Assert.True(g.FavoriteEnemyAllowed(h, "CREATURE_PEASANT"));
        // Upgrades are never offered (creature +0x100 ≠ 0) but count as their base in battle (009a8ba0).
        h.Kills["CREATURE_MILITIAMAN"] = 1000;
        Assert.False(g.FavoriteEnemyAllowed(h, "CREATURE_MILITIAMAN"));
        h.Kills["CREATURE_IMP"] = 1000;
        // Strict check: at most Avenger mastery entries, no duplicates, no disallowed entries before trailing empties.
        Assert.True(g.CheckFavoriteEnemies(h, new() { "CREATURE_PEASANT", "" }, strict: true));
        Assert.False(g.CheckFavoriteEnemies(h, new() { "", "CREATURE_PEASANT" }, strict: true));
        Assert.False(g.CheckFavoriteEnemies(h, new() { "CREATURE_PEASANT", "CREATURE_PEASANT" }, strict: true));
        Assert.False(g.CheckFavoriteEnemies(h, new() { "CREATURE_PEASANT", "CREATURE_IMP", "" }, strict: true));
        // Lenient (the command): cut to the maximum, disallowed / duplicate entries emptied in place.
        var r = g.Apply(new SetFavoriteEnemiesCmd(h.Id, new() { "CREATURE_ARCHER", "CREATURE_PEASANT", "CREATURE_IMP" }) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(new[] { "", "CREATURE_PEASANT" }, h.FavoriteEnemies);
        Assert.True(g.IsFavoriteEnemy(h, "CREATURE_LANDLORD"));
        Assert.False(g.IsFavoriteEnemy(h, "CREATURE_IMP"));
        // Without the Avenger skill the hero has no IAvenger: the command fails (00427a30).
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_AVENGER");
        Assert.False(g.Apply(new SetFavoriteEnemiesCmd(h.Id, new() { "CREATURE_PEASANT" }) { Player = g.Current.Index }).Ok);
    }
}
