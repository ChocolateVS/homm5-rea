using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Creature upgrades (town / Hill Fort / regrade) priced as in H5_Game.exe (FUN_004bb570, 008b4360, 004bbce0).</summary>
[Collection("adv")]
public class MapBuildingTests(Fixture f)
{
    [Fact]
    public void CartographerMapsAreBoughtPerKindAndRevealTheirTiles()
    {
        // 0042ef10 → player vf 0x11c / 0x120 (004fb700 / 004fbaf0): one bit per kind (1 land, 2 sea, 3 underground, from
        // 004b9140: the Cartographer's tile water → 2, floor ≠ 0 → 3, else 1); land reveals every non-water tile of floor 0.
        var g = f.NewGame("A2S1");
        var carts = g.Map.Objects.Where(o => o.Kind == Map.ObjectKind.Cartographer && o.ActiveTiles.Any()).ToList();
        Assert.True(carts.Count >= 2);
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        p.Purse[Purse.Gold] = 1000000;
        var o = carts[0];
        int kind = g.CartographerKind(o);
        h.Pos = o.ActiveTiles.First();
        h.InTown = -1;
        Assert.False(g.CartographerBought(p, o.Index));
        bool corner = p.Explored[kind == 3 ? 1 : 0][0];
        Assert.True(g.Apply(new BuyCartographerMapCmd(h.Id, o.Index) { Player = p.Index }).Ok);
        Assert.Equal(1 << kind, p.CartographerMaps);
        foreach (var other in carts.Where(c => g.CartographerKind(c) == kind)) Assert.True(g.CartographerBought(p, other.Index));
        var fl = g.Map.Floor(kind == 3 ? 1 : 0)!;
        var ex = p.Explored[kind == 3 ? 1 : 0];
        // 004fbaf0 reveals inside the floor's border (player +0xe0[floor] = the floor's BorderSize); the frame is left.
        int b = g.Map.BorderSize;
        for (int y = b; y < fl.Height - b; y++)
            for (int x = b; x < fl.Width - b; x++)
                if (kind == 3 || fl.IsWater(x, y) == (kind == 2)) Assert.True(ex[y * fl.Width + x]);
        Assert.Equal(corner, ex[0]);
    }

    [Fact]
    public void CartographerWithoutCostAsksNothing()
    {
        // 004b9330 copies the instance's Cost (+0x98) with no default; types.xml gives Cost no DefaultValue → 0.
        var g = f.NewGame("A2S1");
        var o = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.Cartographer && o.ActiveTiles.Any());
        Assert.True(g.CartographerCost(o.Index) > 0);
        o.Props.Remove("Cost");
        Assert.Equal(0, g.CartographerCost(o.Index));
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        p.Purse[Purse.Gold] = 0;
        h.Pos = o.ActiveTiles.First();
        h.InTown = -1;
        Assert.True(g.Apply(new BuyCartographerMapCmd(h.Id, o.Index) { Player = p.Index }).Ok);
        Assert.True(g.CartographerBought(p, o.Index));
    }

    [Fact]
    public void WarMachineFactoryChargesTheRecordsGoldOnly()
    {
        // 00cd3f50 with no town: the record's gold (+0x88); CBuyWarMachineCmd 004f4d10 spends a gold-only purse (00423c20).
        var g = f.NewGame("A2S1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        h.InTown = -1;
        h.Ballista = false;
        var o = new Map.MapObject { Kind = Map.ObjectKind.Building, Tag = "AdvMapBuilding", Pos = h.Pos, Name = "factory",
            Shared = new Map.SharedDef { Type = "BUILDING_WARMACHINE_FACTORY" } };
        g.ScriptAddObject(o);
        var wm = g.Core.WarMachines["WAR_MACHINE_BALLISTA"];
        var cost = wm.Cost;
        try
        {
            wm.Cost = new Resources(5, 0, 0, 0, 0, 0, 1500);
            for (int i = 0; i < 7; i++) p.Purse[i] = 0;
            p.Purse[Purse.Gold] = 1500;
            Assert.True(g.Apply(new BuyFactoryWarMachineCmd(h.Id, o.Index, "WAR_MACHINE_BALLISTA") { Player = p.Index }).Ok);
            Assert.True(h.Ballista);
            Assert.Equal(0, p.Purse[Purse.Gold]);
            Assert.Equal(0, p.Purse[0]);
        }
        finally { wm.Cost = cost; }
    }

    [Theory]
    [InlineData("BUILDING_NAGA_BANK", "BankMagiVault")]
    [InlineData("BUILDING_CYCLOPS_STOCKPILE", "BankElementalsStockpile")]
    [InlineData("BUILDING_NAGA_TEMPLE", "BankNagaTemple")]
    [InlineData("BUILDING_SHIP_GALEON", null)]
    public void BankRecordFollowsTheBuildingType(string type, string? bank)
    {
        // 009cc570: building type (+0x10c) → the RPGStats CreatureBanks field of that type (0x2f → +0xf78, 0x7f → +0x10e0).
        Assert.Equal(bank, Data.AdventureDb.BankFor(type));
        if (bank != null) Assert.True(f.Db.Banks.ContainsKey(bank));
    }

    static Resources Diff(Resources a, Resources b) => new(a.Wood - b.Wood, a.Ore - b.Ore, a.Mercury - b.Mercury,
        a.Crystal - b.Crystal, a.Sulfur - b.Sulfur, a.Gem - b.Gem, a.Gold - b.Gold);

    [Fact]
    public void UpgradeQuotesMatchTheExe()
    {
        var g = f.NewGame();
        var c = f.Db.Core.Creatures;
        // Town: (upgraded - base) × count.
        var (t, cost) = g.UpgradeQuote("CREATURE_FOOTMAN", 1, 10, hillFort: false);
        Assert.Equal("CREATURE_SWORDSMAN", t);
        Assert.Equal(Purse.Scale(Diff(c["CREATURE_SWORDSMAN"].Cost, c["CREATURE_FOOTMAN"].Cost), 10), cost);
        // Hill Fort, tier 3: factor 1.
        Assert.Equal(cost, g.UpgradeQuote("CREATURE_FOOTMAN", 1, 10, hillFort: true).Cost);
        // Tier 1 upgrades for free at a Hill Fort; tier 2 for half; tier 7 for double.
        var peasant = c.Values.First(x => x.Tier == 1 && !x.Upgrade && x.Upgrades.Count > 0);
        Assert.Equal(0, g.UpgradeQuote(peasant.Id, 1, 50, true).Cost.Gold);
        var t2 = c.Values.First(x => x.Tier == 2 && !x.Upgrade && x.Upgrades.Count > 0);
        int d2 = c[t2.Upgrades[0]].Cost.Gold - t2.Cost.Gold;
        Assert.Equal((int)MathF.Round(d2 * 3 * 0.5f, MidpointRounding.ToEven), g.UpgradeQuote(t2.Id, 1, 3, true).Cost.Gold);
        var t7 = c.Values.First(x => x.Tier == 7 && !x.Upgrade && x.Upgrades.Count > 0);
        Assert.Equal(2 * (c[t7.Upgrades[0]].Cost.Gold - t7.Cost.Gold), g.UpgradeQuote(t7.Id, 1, 1, true).Cost.Gold);
        // Regrade Squire -> Vindicator: ROUND(target cost × RegradeCostCoef 0.1) × count.
        var (rt, rc) = g.UpgradeQuote("CREATURE_SWORDSMAN", 2, 4, false);
        Assert.Equal("CREATURE_VINDICATOR", rt);
        Assert.Equal(4 * (int)MathF.Round(c["CREATURE_VINDICATOR"].Cost.Gold * 0.1f, MidpointRounding.ToEven), rc.Gold);
        // Upgrading to itself is not an upgrade.
        Assert.Null(g.UpgradeQuote("CREATURE_SWORDSMAN", 1, 4, false).Target);
    }

    [Fact]
    public void HillFortFilterAndSlotStatesFollowTheExe()
    {
        var g = f.NewGame();
        var p = g.Current;
        var c = f.Db.Core.Creatures;
        static HashSet<int> T(params int[] t) => t.ToHashSet();
        static HashSet<string> I(params string[] s) => s.ToHashSet();
        var open = new H5.Adventure.Map.MapObject { Kind = H5.Adventure.Map.ObjectKind.HillFort };
        // Footman (tier 3) → Swordsman (1) / Vindicator (2); no filter: both upgrades, no regrade of a basic creature.
        Assert.True(g.HillFortCanUpgrade(open, "CREATURE_FOOTMAN", 1));
        Assert.True(g.HillFortCanUpgrade(open, "CREATURE_FOOTMAN", 2));
        Assert.False(g.HillFortCanUpgrade(open, "CREATURE_SWORDSMAN", 2));
        Assert.True(g.HillFortCanRegrade(open, "CREATURE_SWORDSMAN", 2));
        Assert.False(g.HillFortCanRegrade(open, "CREATURE_SWORDSMAN", 1));
        // 004bb440 / 004bbb10 with A2C1M1's filter (alternative upgrades forbidden on all tiers).
        var noAlt = new H5.Adventure.Map.MapObject { Kind = H5.Adventure.Map.ObjectKind.HillFort,
            HillFortFilter = new(T(), T(1, 2, 3, 4, 5, 6, 7), I(), I()) };
        Assert.True(g.HillFortCanUpgrade(noAlt, "CREATURE_FOOTMAN", 1));
        Assert.False(g.HillFortCanUpgrade(noAlt, "CREATURE_FOOTMAN", 2));
        Assert.False(g.HillFortCanRegrade(noAlt, "CREATURE_SWORDSMAN", 2));
        Assert.False(g.HillFortCanRegrade(noAlt, "CREATURE_VINDICATOR", 1));
        var banned = new H5.Adventure.Map.MapObject { Kind = H5.Adventure.Map.ObjectKind.HillFort,
            HillFortFilter = new(T(), T(), I("CREATURE_FOOTMAN"), I("CREATURE_VINDICATOR")) };
        Assert.False(g.HillFortCanUpgrade(banned, "CREATURE_FOOTMAN", 1));
        Assert.False(g.HillFortCanRegrade(banned, "CREATURE_SWORDSMAN", 2));
        // 0045ba60 / 006d4950: affordable upgrade 0, regrade 1, short of resources 2, impossible 3, empty 4.
        p.Purse = new Purse(new Resources(99, 99, 99, 99, 99, 99, 99999));
        Assert.Equal(0, g.HillFortSlotState(open, p, new Stack("CREATURE_FOOTMAN", 5)).Status);
        var regrade = g.HillFortSlotState(open, p, new Stack("CREATURE_SWORDSMAN", 5));
        Assert.Equal((1, 2), (regrade.Status, regrade.Upgrade));
        Assert.Equal(3, g.HillFortSlotState(noAlt, p, new Stack("CREATURE_SWORDSMAN", 5)).Status);
        Assert.Equal(4, g.HillFortSlotState(open, p, null).Status);
        p.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 0));
        Assert.Equal(2, g.HillFortSlotState(open, p, new Stack("CREATURE_FOOTMAN", 5)).Status);
        // Tier 1 is free at a Hill Fort, so it stays affordable with an empty purse.
        var peasant = c.Values.First(x => x.Tier == 1 && !x.Upgrade && x.Upgrades.Count > 0);
        Assert.Equal(0, g.HillFortSlotState(open, p, new Stack(peasant.Id, 9)).Status);
    }

    [Fact]
    public void TownUpgradeNeedsTheUpgradedDwelling()
    {
        var g = f.NewGame();
        var p = g.Current;
        var town = g.S.Towns.First(x => x.Owner == p.Index);
        var basic = f.Db.Core.Creatures.Values.First(x => x.Town == town.Type && x.Tier == 1 && !x.Upgrade && x.Upgrades.Count > 0);
        foreach (var h in g.S.Heroes.Where(h => h.InTown == town.Object)) h.InTown = -1;
        town.Garrison[0] = new Stack(basic.Id, 7);
        p.Purse = new Purse(new Resources(99, 99, 99, 99, 99, 99, 99999));
        town.Built["TB_DWELLING_1"] = 1;
        Assert.False(g.Apply(new UpgradeCreatureCmd(-1, town.Object, 0, 1) { Player = p.Index }).Ok);
        town.Built["TB_DWELLING_1"] = 2;
        var target = g.DwellingCreature(town, 1, 1)!;
        int up = basic.Upgrades.IndexOf(target) + 1;
        var (_, cost) = g.UpgradeQuote(basic.Id, up, 7, false);
        var r = g.Apply(new UpgradeCreatureCmd(-1, town.Object, 0, up) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(target, town.Garrison[0]!.Creature);
        Assert.Equal(7, town.Garrison[0]!.Count);
        Assert.Equal(99999 - cost.Gold, p.Purse[Purse.Gold]);
    }

    [Fact]
    public void WeekOfForgeryHalvesUpgradePrices()
    {
        // 004bb570: (upgraded − base) × count, then 00bcdf50 halves (009d0e00, integer division) when the world's week is
        // 0x33 WEEK_OF_FORGERY; 004bbce0 halves the per-creature regrade price before the × count.
        var g = f.NewGame();
        var c = f.Db.Core.Creatures;
        var normal = g.UpgradeQuote("CREATURE_FOOTMAN", 1, 7, false).Cost;
        int each = (int)MathF.Round(c["CREATURE_VINDICATOR"].Cost.Gold * 0.1f, MidpointRounding.ToEven);
        g.S.MoonWeek = "WEEK_OF_FORGERY";
        Assert.Equal(0x33, f.Db.MoonWeekIndex("WEEK_OF_FORGERY"));
        Assert.Equal(normal.Gold / 2, g.UpgradeQuote("CREATURE_FOOTMAN", 1, 7, false).Cost.Gold);
        Assert.Equal(normal.Wood / 2, g.UpgradeQuote("CREATURE_FOOTMAN", 1, 7, false).Cost.Wood);
        Assert.Equal(3 * (each / 2), g.UpgradeQuote("CREATURE_SWORDSMAN", 2, 3, false).Cost.Gold);
        // Hill Fort (008b4360): the halved price, then the tier ratio (tier 3: 1).
        Assert.Equal(normal.Gold / 2, g.UpgradeQuote("CREATURE_FOOTMAN", 1, 7, true).Cost.Gold);
    }

    [Fact]
    public void TownUpgradeAppliesTheTownsUpgradesFilter()
    {
        // The town provider (00cd2df0 → 004bb440 with CAdvMapTown +0x2e4): NotUpgradeable stops the upgrade even with
        // the upgraded dwelling built.
        var g = f.NewGame();
        var p = g.Current;
        var town = g.S.Towns.First(x => x.Owner == p.Index);
        var basic = f.Db.Core.Creatures.Values.First(x => x.Town == town.Type && x.Tier == 1 && !x.Upgrade && x.Upgrades.Count > 0);
        town.Built["TB_DWELLING_1"] = 2;
        var target = g.DwellingCreature(town, 1, 1)!;
        int up = basic.Upgrades.IndexOf(target) + 1;
        Assert.True(g.TownCanUpgrade(town, basic.Id, up));
        var obj = g.Map.Objects[town.Object];
        var had = obj.TownFilter;
        try
        {
            obj.TownFilter = new(new HashSet<int>(), new HashSet<int>(), new HashSet<string> { basic.Id }, new HashSet<string>());
            Assert.False(g.TownCanUpgrade(town, basic.Id, up));
        }
        finally { obj.TownFilter = had; }
    }
}

/// <summary>Witch Hut and Tree of Knowledge on A2M1 (both stock objects).</summary>
[Collection("adv")]
public class WitchHutAndTreeTests(Fixture f)
{
    [Fact]
    public void TreeOfKnowledgePriceFollowsTheRollBands()
    {
        // 00b00a70: r in 0..100; r < 0x23 free, r < 0x44 2000 gold, else 10 gems.
        Assert.Equal(0, Engine.Adventure.TreeOfKnowledgeVariant(0));
        Assert.Equal(0, Engine.Adventure.TreeOfKnowledgeVariant(34));
        Assert.Equal(1, Engine.Adventure.TreeOfKnowledgeVariant(35));
        Assert.Equal(1, Engine.Adventure.TreeOfKnowledgeVariant(67));
        Assert.Equal(2, Engine.Adventure.TreeOfKnowledgeVariant(68));
        Assert.Equal(2, Engine.Adventure.TreeOfKnowledgeVariant(100));
    }

    [Fact]
    public void WitchHutGivesStrongholdHeroesTheirCounterpart()
    {
        // 008754f0 for a hero with vf 0x258 = 8: learning → 0xb7, sorcery → 0xbb, the schools → 0xbf / 0xc3 / 0xc7 / 0xcb.
        Assert.Equal("HERO_SKILL_BARBARIAN_LEARNING", Engine.Adventure.WitchHutSkillFor("HERO_CLASS_BARBARIAN", "HERO_SKILL_LEARNING"));
        Assert.Equal("HERO_SKILL_VOICE", Engine.Adventure.WitchHutSkillFor("HERO_CLASS_BARBARIAN", "HERO_SKILL_SORCERY"));
        Assert.Equal("HERO_SKILL_SHATTER_LIGHT_MAGIC", Engine.Adventure.WitchHutSkillFor("HERO_CLASS_BARBARIAN", "HERO_SKILL_LIGHT_MAGIC"));
        Assert.Equal("HERO_SKILL_LUCK", Engine.Adventure.WitchHutSkillFor("HERO_CLASS_BARBARIAN", "HERO_SKILL_LUCK"));
        Assert.Equal("HERO_SKILL_LIGHT_MAGIC", Engine.Adventure.WitchHutSkillFor("HERO_CLASS_KNIGHT", "HERO_SKILL_LIGHT_MAGIC"));
        foreach (var s in Engine.Adventure.WitchHutSkills) Assert.True(f.Db.Perks.ContainsKey(Engine.Adventure.WitchHutSkillFor("HERO_CLASS_BARBARIAN", s)));
    }

    [Fact]
    public void LootSitesMarkThePlayersVisitedSetOnEveryVisit()
    {
        // 00b02740 cases 10 / 0xd / 0xe / 0x67: lean-to, wagon, skeleton and tomb record the object in the hero's
        // player's visited set (player vf 0x100, read by the tooltip marker through vf 0xfc) — looted or not.
        string[] types = { "BUILDING_LEAN_TO", "BUILDING_WAGON", "BUILDING_SKELETON", "BUILDING_TOMB_OF_THE_WARRIOR" };
        var seen = new HashSet<string>();
        foreach (var map in new[] { "A2M1", "A2M13", "A2M11", "A1M4", "A2M7", "A2M2", "A1M7", "A2M4", "A1M2", "A2S4", "A1L10", "A2C1M2", "A2C1M1", "A2S3", "A2S1", "A2M5", "A2C3M2", "A1S1" })
        {
            if (seen.Count == types.Length) break;
            if (!f.HasMap(map)) continue;
            var g = f.NewGame(map);
            var p = g.Current;
            var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
            foreach (var o in g.Map.Objects.Where(o => types.Contains(o.Shared.Type) && !seen.Contains(o.Shared.Type)))
            {
                seen.Add(o.Shared.Type);
                g.S.Obj(o.Index).TimesLooted = 1; // already looted: the [3] path still marks
                g.InteractWithObject(h, o.Index);
                Assert.Contains(o.Index, p.VisitedObjects);
                Assert.Equal("TT_VISITED", g.ObjectTooltip(p.Index, h, o)!.Mark);
            }
        }
        Assert.True(seen.Count >= 3, string.Join(",", seen)); // neither data set's sample maps carry all four
    }

    [Fact]
    public void WitchHutTeachesItsSkillOnce()
    {
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_WITCH_HUT");
        Assert.Equal(12, Engine.Adventure.WitchHutSkills.Length);   // 00f74318: HERO_SKILL ids 1..12
        Assert.DoesNotContain("HERO_SKILL_TRAINING", Engine.Adventure.WitchHutSkills);
        h.Skills.Clear();
        g.InteractWithObject(h, hut.Index);
        var skill = g.WitchHutSkill(hut.Index);
        Assert.NotNull(skill);
        Assert.Contains(Engine.Adventure.WitchHutSkills, s => s == skill);
        Assert.Equal(Mastery.Basic, h.MasteryOf(skill!));
        Assert.Contains(hut.Index, p.VisitedObjects);
        // Once per hero.
        g.InteractWithObject(h, hut.Index);
        Assert.Equal(Mastery.Basic, h.MasteryOf(skill!));
        // Another hero who knows the skill improves it by one level.
        var other = new HeroState { Id = 999, Owner = p.Index, Alive = true, Pos = h.Pos };
        other.Skills.Add(new SkillEntry(skill!, Mastery.Advanced));
        g.S.Heroes.Add(other);
        g.InteractWithObject(other, hut.Index);
        Assert.Equal(Mastery.Expert, other.MasteryOf(skill!));
        Assert.Equal(skill, g.WitchHutSkill(hut.Index));
    }

    [Fact]
    public void WitchHutMarksThePlayerOnlyWhenItTeaches()
    {
        // 00b02740 case 0x37: player vf 0x100 (the visited set) only on the learn path; a refusal leaves it unset.
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_WITCH_HUT");
        g.S.Obj(hut.Index).SkillId = "HERO_SKILL_LUCK";
        h.Town = "TOWN_HEAVEN";
        h.Skills.Clear();
        h.Skills.Add(new SkillEntry("HERO_SKILL_LUCK", Mastery.Expert));
        p.VisitedObjects.Remove(hut.Index);
        g.InteractWithObject(h, hut.Index);
        Assert.DoesNotContain(hut.Index, p.VisitedObjects);
        h.Skills.Clear();
        g.InteractWithObject(h, hut.Index);
        Assert.Equal(Mastery.Basic, h.MasteryOf("HERO_SKILL_LUCK"));
        Assert.Contains(hut.Index, p.VisitedObjects);
    }

    [Fact]
    public void WitchHutLearnsThroughVf1c8InPlaceWithTheOnLearnEffects()
    {
        // 00b02740 case 0x37 → hero vf 0x1c8 = 00b57ab0: a known skill keeps its place in the list and goes up one level,
        // then 00b54770 runs (Enlightenment's stats at once); the slot refusal is vf 0x1b8 (00b4d380), not a count of six.
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_WITCH_HUT");
        g.S.Obj(hut.Index).SkillId = "HERO_SKILL_LEARNING";
        h.Class = "HERO_CLASS_KNIGHT";
        h.Level = 12;
        h.LearningStats.Clear();
        h.Skills.Clear();
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Basic));
        h.Skills.Add(new SkillEntry("HERO_SKILL_LUCK", Mastery.Basic));
        g.InteractWithObject(h, hut.Index);
        Assert.Equal("HERO_SKILL_LEARNING", h.Skills[0].SkillId);
        Assert.Equal(Mastery.Advanced, h.Skills[0].Mastery);
        Assert.Equal(12 / 3, h.LearningStats.Count);   // level / max(2, 5 − mastery)

        // A new skill on a full hero: five slot skills leave no free slot (00b4d380) and the hut refuses.
        var other = new HeroState { Id = 998, Owner = p.Index, Alive = true, Pos = h.Pos, Class = "HERO_CLASS_KNIGHT" };
        foreach (var s in new[] { "HERO_SKILL_LOGISTICS", "HERO_SKILL_LUCK", "HERO_SKILL_LEADERSHIP", "HERO_SKILL_OFFENCE", "HERO_SKILL_DEFENCE" })
            other.Skills.Add(new SkillEntry(s, Mastery.Basic));
        g.S.Heroes.Add(other);
        g.InteractWithObject(other, hut.Index);
        Assert.Equal(Mastery.None, other.MasteryOf("HERO_SKILL_LEARNING"));
    }

    [Fact]
    public void CasterCertificateGivesOneHundredManaOnce()
    {
        // 00b54770 case 0x51: +2 spell power (00b4cbc0(3, 2)) and, once per hero (+0x2bc), mana +0x158 += 100.
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        h.Mana = 5;
        h.Perks.Remove("HERO_SKILL_CASTER_CERTIFICATE");
        h.PerkRewardsClaimed.Remove("HERO_SKILL_CASTER_CERTIFICATE");
        g.ScriptLearnPerk(h, "HERO_SKILL_CASTER_CERTIFICATE");
        Assert.Equal(105, h.Mana);
        h.Perks.Remove("HERO_SKILL_CASTER_CERTIFICATE");
        g.ScriptLearnPerk(h, "HERO_SKILL_CASTER_CERTIFICATE");
        Assert.Equal(105, h.Mana);
    }

    [Fact]
    public void TreeOfKnowledgeGrantsOneLevelOncePerHero()
    {
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var tree = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_TREE_OF_KNOWLEDGE");
        h.Pos = tree.ActiveTiles.FirstOrDefault(tree.Pos);
        Assert.False(g.Apply(new UseTreeOfKnowledgeCmd(h.Id, tree.Index) { Player = p.Index }).Ok);   // not visited yet
        g.InteractWithObject(h, tree.Index);
        p.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 20, 5000));
        var price = g.TreeOfKnowledgePrice(tree.Index);
        int level = h.Level;
        var r = g.Apply(new UseTreeOfKnowledgeCmd(h.Id, tree.Index) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        // The level applies with the box's answer (00b575d0).
        Assert.Equal(level + 1, Assert.Single(h.PendingLevelUps).NewLevel);
        Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = p.Index }).Ok);
        Assert.Equal(level + 1, h.Level);
        Assert.Equal(5000 - price.Gold, p.Purse[Purse.Gold]);
        Assert.Equal(20 - price.Gem, p.Purse[Purse.Gem]);
        Assert.False(g.Apply(new UseTreeOfKnowledgeCmd(h.Id, tree.Index) { Player = p.Index }).Ok);
    }
}

/// <summary>Artifact merchants (exe CBlackMarket): 3 minor, 2 major, 1 relic; CostOfGold, halved in the Week of Trade.</summary>
[Collection("adv")]
public class ArtifactMerchantTests(Fixture f)
{
    [StockFact]
    public void MapMerchantIsStockedAndSells()
    {
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var wagon = g.Map.Objects.First(o => o.Shared.Type == "BUILDING_BLACK_MARKET");
        var stock = g.MerchantStock(wagon.Index);
        Assert.Equal(6, stock.Count);
        Assert.Equal(stock.Count(a => a != null), stock.Where(a => a != null).Distinct().Count());
        string[] classes = { "ARTF_CLASS_MINOR", "ARTF_CLASS_MINOR", "ARTF_CLASS_MINOR", "ARTF_CLASS_MAJOR", "ARTF_CLASS_MAJOR", "ARTF_CLASS_RELIC" };
        for (int i = 0; i < 6; i++)
            if (stock[i] is { } a) { Assert.Equal(classes[i], f.Db.ArtifactClass[a]); Assert.DoesNotContain(a, f.Db.ArtifactsNotForSale); }
        Assert.Contains("GOLDEN_SEXTANT", f.Db.ArtifactsNotForSale);
        int slot = Enumerable.Range(0, 6).First(i => stock[i] != null);
        var art = stock[slot]!;
        p.Purse[Purse.Gold] = 100000;
        Assert.False(g.Apply(new BuyMerchantArtifactCmd(h.Id, wagon.Index, slot) { Player = p.Index }).Ok);   // not there
        h.Pos = wagon.ActiveTiles.FirstOrDefault(wagon.Pos);
        g.S.MoonWeek = "WEEK_OF_TRADE";
        int price = g.MerchantPrice(art);
        Assert.Equal(f.Core.Artifacts[art].CostOfGold / 2, price);
        var r = g.Apply(new BuyMerchantArtifactCmd(h.Id, wagon.Index, slot) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(art, h.Artifacts);
        Assert.Equal(100000 - price, p.Purse[Purse.Gold]);
        Assert.Null(g.MerchantStock(wagon.Index)[slot]);
    }

    [Fact]
    public void AcademyMerchantStocksWhenBuilt()
    {
        var g = f.NewGame("A2M1");
        var town = g.S.Towns.First();
        town.Type = "TOWN_ACADEMY";
        Assert.Empty(g.MerchantStock(town.Object));
        town.Built[Engine.Adventure.ArtifactMerchantBuilding] = 1;
        g.StockArtifactMerchants();
        Assert.Equal(6, g.MerchantStock(town.Object).Count);
    }
}

/// <summary>Tear of Asha, digging and obelisk puzzle pieces.</summary>
[Collection("adv")]
public class GrailTests(Fixture f)
{
    [Fact]
    public void GrailIsOneOfTheMapsGraalSpotsAndFoundByDigging()
    {
        // A2M13 places four Graal objects; one is picked and all are taken off the map (009960e0).
        var g = f.NewGame("A2M13");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var spots = g.Map.Objects.Where(o => o.Kind == Map.ObjectKind.Artifact && o.ArtifactId == Engine.Adventure.GrailArtifact).ToList();
        Assert.Equal(4, spots.Count);
        Assert.NotNull(g.S.Grail);
        var grail = g.S.Grail!.Value;
        Assert.Contains(spots, o => o.Pos == grail);
        Assert.All(spots, o => Assert.True(g.S.Obj(o.Index).Removed));
        h.Perks.Remove("HERO_SKILL_GRAIL_VISION");
        // Three tiles east: a moved hero cannot dig; a fresh one gets the "west" hint and leaves a hole.
        h.Pos = grail with { X = grail.X + 3 };
        // 00bcc2b0: only a tile of kind 1 is clear (an object's passable tile, kind 4, is not).
        var fl = g.Map.Floor(h.Pos.Floor)!;
        int ti = h.Pos.Y * fl.Width + h.Pos.X;
        var kind = fl.Kind[ti];
        Assert.Equal(Map.TileKind.Land, kind);
        h.MovePoints = h.MaxMovePoints;
        fl.Kind[ti] = Map.TileKind.ObjectPassable;
        try { Assert.Equal("GRAAL_TRY_ON_CLEAR", g.Apply(new DigCmd(h.Id) { Player = p.Index }).Error); }
        finally { fl.Kind[ti] = kind; }
        // 0098eb30: a hole tile of an object (its shared's holeTiles, turned with it; object list vf 0xd8) is not clear.
        var other = g.Map.Objects.First(o => o.Kind != Map.ObjectKind.Hero && o.Pos.Floor == h.Pos.Floor && !g.S.Obj(o.Index).Removed);
        var holes = other.Shared.Hole;
        (int, int) d = (h.Pos.X - other.Pos.X, h.Pos.Y - other.Pos.Y);
        var off = new[] { d, (-d.Item2, d.Item1), (-d.Item1, -d.Item2), (d.Item2, -d.Item1) }.First(c => Map.Footprint.Place(other.Pos, c, other.Rot) == h.Pos);
        other.Shared.Hole = new() { off };
        try { Assert.Equal("GRAAL_TRY_ON_CLEAR", g.Apply(new DigCmd(h.Id) { Player = p.Index }).Error); }
        finally { other.Shared.Hole = holes; }
        h.MovePoints = h.MaxMovePoints - 1;
        // 005a4860: the button asks only when 0098ec30's byte 0 holds.
        Assert.False(g.CanDig(h));
        var refused = g.Apply(new DigCmd(h.Id) { Player = p.Index });
        Assert.False(refused.Ok);
        Assert.Equal("GRAAL_NOT_ENOUGH_MOVEMENT", refused.Error);
        h.MovePoints = h.MaxMovePoints;
        Assert.True(g.CanDig(h));
        var r = g.Apply(new DigCmd(h.Id) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(r.Events, e => e is ObjectVisited { What: "dig:GRAAL_HINT_WEST" });
        Assert.Equal(0, h.MovePoints);
        h.MovePoints = h.MaxMovePoints;
        Assert.False(g.CanDig(h)); // a hole (0098db40)
        Assert.False(g.S.GrailFound);
        // Digging the same hole again only says so.
        var again = g.Apply(new DigCmd(h.Id) { Player = p.Index });
        Assert.Contains(again.Events, e => e is ObjectVisited { What: "dig:GRAAL_HAS_HOLE" });
        h.Pos = grail;
        h.MovePoints = h.MaxMovePoints;
        r = g.Apply(new DigCmd(h.Id) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.True(g.S.GrailFound);
        // Received through hero vf 0x84 (00b4b610): the grail has no paper-doll slot type, so it goes to the bag.
        Assert.Contains(Engine.Adventure.GrailArtifact, h.Backpack);
    }

    [Fact]
    public void DiggingNeedsATileWithoutWaterCover()
    {
        // 00bcc2b0 needs the passability byte +0xc clear: 00990800 sets it from 00c0f100 (00c10450: the strongest
        // TT_SMALL_WATER / TT_BIG_WATER layer at the tile centre counts above 32).
        var g = f.NewGame("A2M13");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var fl = g.Map.Floor(h.Pos.Floor)!;
        Assert.False(Map.TerrainPassability.WaterCovered(fl.Data!, fl.LayerTypes, g.S.Grail!.Value.X, g.S.Grail!.Value.Y));
        var spot = Enumerable.Range(0, fl.Width * fl.Height)
            .Select(i => new Map.Tile(i % fl.Width, i / fl.Width, h.Pos.Floor))
            .First(t => fl.Kind[t.Y * fl.Width + t.X] == Map.TileKind.Land && !fl.IsBlocked(t.X, t.Y)
                && Map.TerrainPassability.WaterCovered(fl.Data!, fl.LayerTypes, t.X, t.Y)
                && !g.Map.Objects.Any(o => o.Pos == t || o.BlockedTiles.Contains(t) || o.ActiveTiles.Contains(t)));
        h.Pos = spot;
        h.MovePoints = h.MaxMovePoints;
        Assert.Equal("GRAAL_TRY_ON_CLEAR", g.Apply(new DigCmd(h.Id) { Player = p.Index }).Error);
    }

    [Fact]
    public void MapWithoutGraalHasNoGrail() => Assert.Null(f.NewGame("A2M1").S.Grail);

    [Theory]
    // 00a7f8c0: each visit opens (36 - open) / (obelisks left).
    [InlineData(8, new[] { 4, 8, 12, 16, 21, 26, 31, 36 })]
    [InlineData(5, new[] { 7, 14, 21, 28, 36 })]
    [InlineData(3, new[] { 12, 24, 36 })]
    public void PuzzlePiecesPerObelisk(int obelisks, int[] expected)
    {
        for (int v = 1; v <= obelisks; v++) Assert.Equal(expected[v - 1], Engine.Adventure.PuzzlePiecesFor(v, obelisks));
        Assert.Equal(0, Engine.Adventure.PuzzlePiecesFor(1, obelisks, hasGrail: false));
    }

    [Theory]
    [InlineData(0, 3, "GRAAL_HINT_NORTH")]
    [InlineData(0, -3, "GRAAL_HINT_SOUTH")]
    [InlineData(3, 0, "GRAAL_HINT_EAST")]
    [InlineData(-3, 0, "GRAAL_HINT_WEST")]
    [InlineData(3, 3, "GRAAL_HINT_NORTH_EAST")]
    [InlineData(-3, -3, "GRAAL_HINT_SOUTH_WEST")]
    [InlineData(5, 1, "GRAAL_HINT_EAST")]   // 1*26 <= 5*10
    [InlineData(2, 1, "GRAAL_HINT_NORTH_EAST")]
    public void HintDirections(int dx, int dy, string hint) =>
        Assert.Equal(hint, Engine.Adventure.GrailHint(new Map.Tile(10, 10), new Map.Tile(10 + dx, 10 + dy)));

    [Fact]
    public void ObelisksUncoverPuzzlePieces()
    {
        var g = f.NewGame("A2M13");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var obelisks = g.Map.Objects.Where(o => o.Shared.Type == "BUILDING_OBELISK").ToList();
        Assert.Equal(0, g.PuzzlePiecesOpen(p));
        Assert.NotEmpty(obelisks);
        h.Pos = obelisks[0].ActiveTiles.First();
        var ev = g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Events.ToList();
        Assert.Equal(Engine.Adventure.PuzzlePiecesFor(1, obelisks.Count), g.PuzzlePiecesOpen(p));
        // 00b02740: the log entry carries the pieces this visit opened (00a7f880's delta); a second visit flies message [3]
        Assert.Contains(ev.OfType<ObjectVisited>(), e => e.What == "obelisk:" + g.PuzzlePiecesOpen(p));
        ev = g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Events.ToList();
        Assert.Contains(ev.OfType<ObjectVisited>(), e => e.What == "fly:3");
        foreach (var o in obelisks) g.InteractWithObject(h, o.Index);
        Assert.Equal(Engine.Adventure.PuzzlePieces, g.PuzzlePiecesOpen(p));
    }

    /// <summary>
    /// 00b02740: the visit is marked first; with no puzzle (a map without Graal spots, 00b053cb) or the puzzle's Tear of
    /// Asha no longer live (00b0535d) message [3] flies instead of the puzzle log entry.
    /// </summary>
    [Fact]
    public void ObelisksWithoutALiveTearFlyTheMessage()
    {
        var g = f.NewGame("A2M13");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var obelisks = g.Map.Objects.Where(o => o.Shared.Type == "BUILDING_OBELISK").ToList();
        Assert.True(obelisks.Count >= 2);
        Assert.NotNull(g.S.Grail);
        List<ObjectVisited> Visit(Map.MapObject o)
        {
            h.Pos = o.ActiveTiles.First();
            return g.Apply(new MoveHeroCmd(h.Id, h.Pos) { Player = h.Owner }).Events.OfType<ObjectVisited>().ToList();
        }
        // Dug up and carried: still counts.
        g.S.GrailFound = true;
        h.Artifacts.Add(Engine.Adventure.GrailArtifact);
        var ev = Visit(obelisks[0]);
        Assert.Contains(ev, e => e.What.StartsWith("obelisk:"));
        // Built into a town (no hero holds it): the message, the visit marked.
        h.Artifacts.Remove(Engine.Adventure.GrailArtifact);
        ev = Visit(obelisks[1]);
        Assert.Contains(ev, e => e.What == "fly:3");
        Assert.DoesNotContain(ev, e => e.What.StartsWith("obelisk:"));
        Assert.Contains(obelisks[1].Index, p.VisitedObjects);
        // 00a7f880 not reached: the puzzle's count (and its pieces) stays at the one counted visit.
        Assert.Equal(1, g.PuzzleVisitCount(p));
        Assert.Equal(Engine.Adventure.PuzzlePiecesFor(1, g.PuzzleObelisks), g.PuzzlePiecesOpen(p));
        // The Tear carried again: the next visit counts from there.
        h.Artifacts.Add(Engine.Adventure.GrailArtifact);
        if (obelisks.Count >= 3)
        {
            ev = Visit(obelisks[2]);
            Assert.Contains(ev, e => e.What.StartsWith("obelisk:"));
            Assert.Equal(2, g.PuzzleVisitCount(p));
        }
        h.Artifacts.Remove(Engine.Adventure.GrailArtifact);
        // No puzzle at all.
        g.S.Grail = null;
        g.S.GrailFound = false;
        p.VisitedObjects.Remove(obelisks[0].Index);
        ev = Visit(obelisks[0]);
        Assert.Contains(ev, e => e.What == "fly:3");
        Assert.Contains(obelisks[0].Index, p.VisitedObjects);
    }
}

/// <summary>Seer Hut quests (A2S4: bring an artifact; A2S2: assemble an army).</summary>
[Collection("adv")]
public class SeerHutTests(Fixture f)
{
    [Theory]
    [InlineData("A2S4")]
    [InlineData("A2S2")]
    public void QuestIsCompletedWhenMet(string map)
    {
        var g = f.NewGame(map);
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest?.Objective.Kind is "OBJECTIVE_KIND_OBTAIN_ARTIFACT" or "OBJECTIVE_KIND_ASSEMBLE_ARMY");
        var (kind, id, amount, _) = g.QuestRequirement(hut.Quest!);
        Assert.NotNull(id);
        h.Pos = hut.ActiveTiles.FirstOrDefault(hut.Pos);
        Assert.False(g.SeerQuestMet(h, hut.Index));
        Assert.False(g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
        // The quest must be taken first (Accept in mode 1), once.
        Assert.True(g.Apply(new AcceptSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
        Assert.False(g.Apply(new AcceptSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
        Assert.False(g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
        if (kind == "artifact") { Assert.True(f.Core.Artifacts.ContainsKey(id!)); h.Artifacts.Add(id!); }
        // 00b43c60: the hero must keep a creature beyond the requirement.
        else { Assert.True(f.Core.Creatures.ContainsKey(id!)); for (int i = 0; i < 7; i++) h.Army[i] = null; h.Army[0] = new Stack(id!, amount + 1); }
        Assert.True(g.SeerQuestMet(h, hut.Index));
        var r = g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Contains(p.Index, g.S.Obj(hut.Index).QuestDoneBy);
        Assert.False(g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
    }

    [Fact]
    public void ObjectiveChecksFollowTheExeConditions()
    {
        var g = f.NewGame("A2S4");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest != null);
        var saved = hut.Quest;
        bool Met(string kind, params string[] prm)
        {
            hut.Quest = new Map.SeerQuest { Objective = new Map.MapObjective { Kind = kind, Parameters = prm.ToList() } };
            return g.SeerQuestMet(h, hut.Index);
        }
        try
        {
            // 00b45420 / 00b42690: (number of heroes, level, name) over the player's heroes.
            var mine = g.S.Heroes.Where(x => x.Alive && x.Owner == p.Index).ToList();
            foreach (var x in mine) x.Level = 1;
            Assert.False(Met("OBJECTIVE_KIND_ADVANCE_HEROES", "1", "5"));
            h.Level = 5;
            Assert.True(Met("OBJECTIVE_KIND_ADVANCE_HEROES", "1", "5"));
            foreach (var x in mine) x.Level = 5;
            Assert.True(Met("OBJECTIVE_KIND_ADVANCE_HEROES", mine.Count.ToString(), "5"));
            Assert.False(Met("OBJECTIVE_KIND_ADVANCE_HEROES", (mine.Count + 1).ToString(), "5"));
            Assert.False(Met("OBJECTIVE_KIND_ADVANCE_HEROES", "1", "6"));
            // 00b44ab0 / 00b41850: the amount defaults to 1.
            p.Purse[6] = 0;
            Assert.False(Met("OBJECTIVE_KIND_COLLECT_RESOURCES", "6"));
            p.Purse[6] = 1;
            Assert.True(Met("OBJECTIVE_KIND_COLLECT_RESOURCES", "6"));
            // 00b41fd0 / 00b41f50: every named monster must be defeated.
            var named = g.Map.Objects.Where(o => o.Kind == Map.ObjectKind.Monster && o.Name.Length > 0 && !g.S.Obj(o.Index).Removed)
                .GroupBy(o => o.Name).Select(x => x.Key).Take(2).ToList();
            Assert.Equal(2, named.Count);
            foreach (var o in g.Map.Objects.Where(o => o.Kind == Map.ObjectKind.Monster && o.Name == named[0])) g.S.Obj(o.Index).Removed = true;
            Assert.True(Met("OBJECTIVE_KIND_DEFEAT_NEUTRALS", named[0]));
            Assert.False(Met("OBJECTIVE_KIND_DEFEAT_NEUTRALS", named[0], named[1]));
            // 00b44950 / 00b43c60: every (creature, count) pair, and the hero's creature total above their sum.
            string Num(string cr) => g.Core.Creatures[cr].Number.ToString();
            for (int i = 0; i < h.Army.Length; i++) h.Army[i] = null;
            h.Army[0] = new State.Stack("CREATURE_PEASANT", 10);
            h.Army[1] = new State.Stack("CREATURE_ARCHER", 5);
            Assert.True(Met("OBJECTIVE_KIND_ASSEMBLE_ARMY", Num("CREATURE_PEASANT"), "10"));
            Assert.False(Met("OBJECTIVE_KIND_ASSEMBLE_ARMY", Num("CREATURE_PEASANT"), "10", Num("CREATURE_ARCHER"), "6"));
            Assert.False(Met("OBJECTIVE_KIND_ASSEMBLE_ARMY", Num("CREATURE_PEASANT"), "10", Num("CREATURE_ARCHER"), "5"));
            Assert.True(Met("OBJECTIVE_KIND_ASSEMBLE_ARMY", Num("CREATURE_PEASANT"), "9", Num("CREATURE_ARCHER"), "5"));
            // 00b455a0 / 00b42840: the player's heroes' kills of the creature minus the baseline taken with the quest.
            foreach (var x in mine) x.Kills.Clear();
            h.Kills["CREATURE_PEASANT"] = 4;
            g.S.Obj(hut.Index).QuestKillBaseline[p.Index] = 0;
            Assert.False(Met("OBJECTIVE_KIND_KILL_CREATURES", Num("CREATURE_PEASANT"), "5"));
            h.Kills["CREATURE_PEASANT"] = 5;
            Assert.True(Met("OBJECTIVE_KIND_KILL_CREATURES", Num("CREATURE_PEASANT"), "5"));
            g.S.Obj(hut.Index).QuestKillBaseline[p.Index] = 1;
            Assert.False(Met("OBJECTIVE_KIND_KILL_CREATURES", Num("CREATURE_PEASANT"), "5"));
            g.S.Obj(hut.Index).QuestKillBaseline.Clear();
        }
        finally { hut.Quest = saved; }
    }

    [Theory]
    [InlineData("AWARD_SPELL_POINTS")]
    [InlineData("AWARD_MORALE")]
    [InlineData("AWARD_LUCK")]
    public void SpellPointsMoraleAndLuckAwardsGiveNothing(string award)
    {
        // 00a7e2c0 has no case for award types 7, 8, 9.
        var g = f.NewGame("A2S4");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest != null);
        var saved = hut.Quest;
        try
        {
            hut.Quest = new Map.SeerQuest
            {
                Objective = new Map.MapObjective { Kind = "OBJECTIVE_KIND_COLLECT_RESOURCES", Parameters = new() { "6", "1" } },
                AwardType = award, SpellPoints = 10, Morale = 2, Luck = 2,
            };
            h.Pos = hut.ActiveTiles.FirstOrDefault(hut.Pos);
            p.Purse[6] = 10;
            int mana = h.Mana, morale = h.NextBattleMorale, luck = h.NextBattleLuck;
            Assert.True(g.Apply(new AcceptSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
            var r = g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index });
            Assert.True(r.Ok, r.Error);
            Assert.Equal((mana, morale, luck), (h.Mana, h.NextBattleMorale, h.NextBattleLuck));
        }
        finally { hut.Quest = saved; }
    }

    [Theory]
    [InlineData("MASTERY_EXTRA_EXPERT", 0, 0, 3)]
    [InlineData("MASTERY_ADVANCED", 0, 0, 2)]
    [InlineData("MASTERY_EXPERT", 5, 0, 0)]
    [InlineData("MASTERY_BASIC", 4, 2, 1)]
    public void SkillAwardStepsUpToExpertUnlessRefused(string mastery, int regular, int classSkills, int expected)
    {
        // 00b4d380: the free slots are 5 − the skills with neither a SkillType nor a HeroClass, so class skills take none.
        // 00a7e2c0 case 10 steps level by level; 00b4f760 refuses a new skill without a free slot and stops at Expert.
        var g = f.NewGame("A2S4");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest != null);
        var saved = hut.Quest;
        try
        {
            static bool Plain(Data.PerkDef d) => d.HeroClass is "" or "HERO_CLASS_NONE";
            var skills = g.Db.Perks.Values.Where(d => d.IsSkill && Plain(d)).Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var classSkillIds = g.Db.Perks.Values.Where(d => d.IsSkill && !Plain(d)).Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
            h.Skills.Clear();
            foreach (var id in skills.Skip(1).Take(regular)) h.Skills.Add(new SkillEntry(id, Mastery.Basic));
            foreach (var id in classSkillIds.Take(classSkills)) h.Skills.Add(new SkillEntry(id, Mastery.Basic));
            hut.Quest = new Map.SeerQuest
            {
                Objective = new Map.MapObjective { Kind = "OBJECTIVE_KIND_COLLECT_RESOURCES", Parameters = new() { "6", "1" } },
                AwardType = "AWARD_SKILL", Skill = skills[0], Mastery = mastery,
            };
            h.Pos = hut.ActiveTiles.FirstOrDefault(hut.Pos);
            p.Purse[6] = 10;
            Assert.True(g.Apply(new AcceptSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
            var r = g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index });
            Assert.True(r.Ok, r.Error);
            Assert.Equal(expected, (int)h.MasteryOf(skills[0]));
        }
        finally { hut.Quest = saved; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ArtifactAndSpellAwardsAnnounceToTheOwner(bool spellAward)
    {
        // 00a7e2c0 case 4 (00a7e498): the artifact's announcement with TT_ARTIFACT_FOUND; case 5 (00a7e536): the spell's
        // announcement, posted after the learn whatever it did (here the hero knows the spell already).
        var g = f.NewGame("A2S4");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var hut = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.SeerHut && o.Quest != null);
        var saved = hut.Quest;
        try
        {
            const string art = "SWORD_OF_RUINS", spell = "SPELL_MAGIC_ARROW";
            if (!h.Spells.Contains(spell)) h.Spells.Add(spell);
            hut.Quest = new Map.SeerQuest
            {
                Objective = new Map.MapObjective { Kind = "OBJECTIVE_KIND_COLLECT_RESOURCES", Parameters = new() { "6", "1" } },
                AwardType = spellAward ? "AWARD_SPELL" : "AWARD_ARTIFACT", Artifact = art, Spell = spell,
            };
            h.Pos = hut.ActiveTiles.FirstOrDefault(hut.Pos);
            p.Purse[6] = 10;
            Assert.True(g.Apply(new AcceptSeerQuestCmd(h.Id, hut.Index) { Player = p.Index }).Ok);
            var r = g.Apply(new CompleteSeerQuestCmd(h.Id, hut.Index) { Player = p.Index });
            Assert.True(r.Ok, r.Error);
            if (spellAward) Assert.Contains(r.Events, e => e is SpellAwarded sa && sa.Spell == spell && sa.HeroId == h.Id);
            else Assert.Contains(r.Events, e => e is ArtifactGained { Announce: true, Found: true } ag && ag.Artifact == art);
        }
        finally { hut.Quest = saved; }
    }

    [Fact]
    public void RewardResourceSkipsSulfur()
    {
        // exe 006eefe0 tests wood, ore, mercury, crystal, gems, gold — not sulfur.
        Assert.Equal(-1, Engine.Adventure.ShownRewardResource(new[] { 0, 0, 0, 0, 5, 0, 0 }));
        Assert.Equal(5, Engine.Adventure.ShownRewardResource(new[] { 0, 0, 0, 0, 5, 3, 100 }));
        Assert.Equal(0, Engine.Adventure.ShownRewardResource(new[] { 1, 0, 0, 0, 0, 0, 100 }));
    }
}

/// <summary>Sphinx riddles (A2M7 has a random-riddle Sphinx).</summary>
[Collection("adv")]
public class SphinxTests(Fixture f)
{
    [Fact]
    public void RiddleIndexIsChoppedUnderTheGameControlWord()
    {
        // 009cb1e1: f = FILD r · 0.01f (00e15a80) chopped to 24 bits; 00ced7b9: FILD n · f chopped, then truncated.
        // 50 · 0.01f = 0.49999999… chops to 0.49999997 (round-to-nearest gives 0.5): n = 2 picks 0, not 1.
        Assert.Equal(0, Engine.Adventure.RiddleIndex(2, 50));
        Assert.Equal(1, Engine.Adventure.RiddleIndex(4, 50));
        Assert.Equal(9, Engine.Adventure.RiddleIndex(10, 100));
        Assert.Equal(0, Engine.Adventure.RiddleIndex(10, 0));
    }

    [Fact]
    public void RiddlePoolHasTheStockRiddles()
    {
        var g = f.NewGame("A2M7");
        Assert.Equal(30, g.Db.RandomRiddles.Count);
        Assert.All(g.Db.RandomRiddles, r => { Assert.Equal(3, r.Answers.Count); Assert.NotEmpty(r.Question); });
        Assert.Equal(1500, g.Db.RandomRiddles[0].Experience);
        Assert.Equal(3000, g.Db.RandomRiddles[0].Gold);
        Assert.Equal("BOOTS_OF_SPEED", g.Db.RandomRiddles[0].Artifact);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 0)]
    public void AnswerRewardsOrStartsTheMirrorBattleAndNeitherUsesTheSphinx(bool right, int reward)
    {
        var g = f.NewGame("A2M7");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var sx = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.Sphinx);
        Assert.True(sx.SphinxRandomRiddle);
        h.Pos = sx.ActiveTiles.FirstOrDefault(sx.Pos);
        g.InteractWithObject(h, sx.Index);
        var r = g.S.Obj(sx.Index).Riddle;
        Assert.NotNull(r);
        Assert.Equal(29, g.S.RiddlePool.Count);
        var riddle = g.Db.RandomRiddles.First(x => x.Question == r!.Question);
        Assert.Equal(riddle.Answers[0], r!.Answers[r.Correct]);
        Assert.Equal(3, r.Answers.Distinct().Count());
        int gold = p.Purse[Purse.Gold];
        long exp = h.Experience;
        int answer = right ? r.Correct : (r.Correct + 1) % 3;
        var res = g.Apply(new AnswerSphinxCmd(h.Id, sx.Index, answer, reward) { Player = p.Index });
        Assert.True(res.Ok, res.Error);
        Assert.False(g.S.Obj(sx.Index).SphinxUsed);
        if (!right)
        {
            // A wrong answer starts the mirror battle (00854aa0): the hero against a copy of himself and his army.
            Assert.Equal(gold, p.Purse[Purse.Gold]);
            Assert.Equal(exp, h.Experience);
            var pb = g.S.Battle!;
            Assert.True(pb.MirrorOfAttacker);
            Assert.Equal(sx.Index, pb.DefenderObject);
            Assert.Equal(-1, pb.DefenderHero);
            Assert.Equal(h.Army.Live().Select(s => (s.Creature, s.Count)), pb.DefenderArmy.Select(s => (s.Creature, s.Count)));
            var battle = g.CreatePendingBattle(1);
            Assert.NotNull(battle.Heroes[1]);
            return;   // hygiene: the wrong-answer case (a theory argument) ends with the checks above
        }
        if (reward == 0) Assert.Equal(gold + riddle.Gold, p.Purse[Purse.Gold]);
        else if (reward == 1) Assert.Contains(riddle.Artifact!, h.Artifacts.Concat(h.Backpack));   // worn, or in the bag without a free position
        else Assert.True(h.Experience > exp);
        // After a right answer the next visit poses the next riddle from the pool.
        g.InteractWithObject(h, sx.Index);
        var next = g.S.Obj(sx.Index).Riddle;
        Assert.NotNull(next);
        Assert.NotEqual(r.Question, next!.Question);
        Assert.Equal(28, g.S.RiddlePool.Count);
    }

    /// <summary>
    /// 00af6680 / 00af3430 / 00af64b0 with the Sphinx on the defender side (vf 0x20 = side +0x60): a win gives no
    /// experience, keeps the hero and leaves the Sphinx unused (its next visit poses a riddle); a loss kills the hero.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheMirrorBattleGivesNoExperienceAndLeavesTheSphinx(bool win)
    {
        var g = f.NewGame("A2M7");
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var sx = g.Map.Objects.First(o => o.Kind == Map.ObjectKind.Sphinx);
        h.Pos = sx.ActiveTiles.FirstOrDefault(sx.Pos);
        g.InteractWithObject(h, sx.Index);
        var r = g.S.Obj(sx.Index).Riddle!;
        Assert.True(g.Apply(new AnswerSphinxCmd(h.Id, sx.Index, (r.Correct + 1) % 3, 0) { Player = p.Index }).Ok);
        long exp = h.Experience;
        var survivors = h.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList();
        var res = g.Apply(new ResolveBattleCmd(win ? 0 : 1, win ? survivors : new(), win ? new() : survivors) { Player = p.Index });
        Assert.True(res.Ok, res.Error);
        Assert.Null(g.S.Battle);
        Assert.False(g.S.Obj(sx.Index).SphinxUsed);
        Assert.Equal(win, h.Alive);
        if (!win) return;   // hygiene: the lost battle (a theory argument) is checked above; the rest is the winner's
        Assert.Equal(exp, h.Experience);
        g.InteractWithObject(h, sx.Index);
        Assert.NotNull(g.S.Obj(sx.Index).Riddle);
    }
}

/// <summary>The map player's end texts (record +0x68 / +0x74, reader 00a007f0; game start 00c9fa80).</summary>
[Collection("adv")]
public class MapPlayerTextTests(Fixture f)
{
    [Fact]
    public void StockMapsLeaveTheEndMessagesToTheDefaults()
    {
        // Every stock map writes <VictoryMessageRef href=""/> and <DefeatMessageRef href=""/>: empty, so the exe
        // substitutes RPGRoot DEFAULT_VICTORY_MESSAGE / DEFAULT_DEFEAT_MESSAGE.
        var g = f.NewGame("A2M7");
        Assert.NotEmpty(g.Map.Players);
        Assert.All(g.Map.Players, p => { Assert.Null(p.VictoryMessage); Assert.Null(p.DefeatMessage); });
    }
}
