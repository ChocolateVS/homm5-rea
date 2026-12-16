using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Town build check (exe 00cd6a90 / 00cd0e20) and town income (00cd43f0 / 00cd31b0).</summary>
[Collection("adv")]
public class TownBuildRulesTests(Fixture f)
{
    static Purse Rich() => new(new Resources(999, 999, 999, 999, 999, 999, 999999));

    (Engine.Adventure G, TownState T) Town()
    {
        var g = f.NewGame();
        var t = g.S.Towns.First(x => x.Owner == g.Current.Index);
        g.Current.Purse = Rich();
        return (g, t);
    }

    static void Max(Engine.Adventure g, TownState t, string type)
    {
        t.MaxLevel[type] = g.Db.MaxLevel(t.Type, type);
        t.Built.TryAdd(type, 0);
    }

    [Fact]
    public void TownPointsComeBeforePrerequisites()
    {
        var (g, t) = Town();
        // A building whose town level requirement is unmet: town_points even if its prerequisites are missing too.
        foreach (var k in t.Built.Keys.ToList()) t.Built[k] = 0;
        t.Built["TB_TOWN_HALL"] = 1;
        var def = f.Db.Buildings[t.Type].Where(d => d.DevLevelNeeded > t.DevLevel && d.Level == 1 && d.Dependencies.Count > 0).OrderBy(d => d.DevLevelNeeded).FirstOrDefault();
        Assert.NotNull(def);
        Max(g, t, def!.Type);
        t.Built[def.Type] = 0;
        Assert.Equal(BuildDenial.TownPoints, g.BuildCheck(t, def.Type, g.Current.Purse));
    }

    static void NextDay(Engine.Adventure g)
    {
        int day = g.S.Day;
        for (int i = 0; i < 20 && g.S.Day == day; i++) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
    }

    [StockFact]   // MMH55's TownBuildPeriodInDays is 1 on every difficulty: no computer town ever waits
    public void ComputerTownsWaitTheirBuildPeriodAfterAPaidBuild()
    {
        // 00cd6460: counter (CAdvMapTown +0x178) = vf 0x80 (00ccedf0) at placement; 00cd4a40 at 00cd4e0f clears it on a
        // paid build; 00cce2b0 (new day 009949d0) raises it to at most the period; 00cce4e0: counter < period → code 6.
        var (g, t) = Town();   // every player is a computer here
        var p = g.Current;
        Assert.False(p.Human);
        int period = H5.Adventure.AI.AdventureAiStats.Load(f.Core).Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)].TownBuildPeriodInDays;
        Assert.True(period > 1);
        Assert.Equal(period, g.TownBuildPeriod(t));
        Assert.Equal(period, t.BuildCounter);   // placed for a computer owner
        p.Human = true;
        Assert.Equal(1, g.TownBuildPeriod(t));
        p.Human = false;
        var open = t.MaxLevel.Keys.OrderBy(k => k).Where(k => g.BuildCheck(t, k, p.Purse) == BuildDenial.CanBuild).ToList();
        Assert.True(open.Count >= 2);
        Assert.True(g.Apply(new BuildCmd(t.Object, open[0]) { Player = p.Index }).Ok);
        var type = open[1];
        Assert.Equal(0, t.BuildCounter);
        for (int day = 1; day < period; day++)
        {
            NextDay(g);   // the engine runs no AI on its own
            Assert.Equal(day, t.BuildCounter);
            Assert.False(t.BuiltToday);
            Assert.Equal(BuildDenial.BuiltThisTurn, g.BuildCheck(t, type, p.Purse));
        }
        NextDay(g);
        Assert.Equal(period, t.BuildCounter);
        Assert.NotEqual(BuildDenial.BuiltThisTurn, g.BuildCheck(t, type, p.Purse));
        // The period is read at each tick: under a human owner (period 1) the counter is capped at 1.
        p.Human = true;
        NextDay(g);
        Assert.Equal(1, t.BuildCounter);
    }

    [Fact]
    public void MoneyIsCheckedBeforeBuiltToday()
    {
        var (g, t) = Town();
        var type = t.MaxLevel.Keys.First(k => g.BuildCheck(t, k, g.Current.Purse) == BuildDenial.CanBuild);
        t.BuiltToday = true;
        Assert.Equal(BuildDenial.BuiltThisTurn, g.BuildCheck(t, type, g.Current.Purse));
        var cost = f.Db.Building(t.Type, type, t.Level(type) + 1)!.Cost;
        if (cost.Gold > 0)
        {
            g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 0));
            Assert.Equal(BuildDenial.NoMoney, g.BuildCheck(t, type, g.Current.Purse));
        }
    }

    [Fact]
    public void LastLevelIsAlreadyBuiltAndTheMapLimitIsLimitUpgrade()
    {
        var (g, t) = Town();
        Max(g, t, "TB_TOWN_HALL");
        int max = f.Db.MaxLevel(t.Type, "TB_TOWN_HALL");
        t.Built["TB_TOWN_HALL"] = 1;
        t.MaxLevel["TB_TOWN_HALL"] = 1;
        Assert.Equal(BuildDenial.LimitUpgrade, g.BuildCheck(t, "TB_TOWN_HALL", g.Current.Purse));
        t.MaxLevel["TB_TOWN_HALL"] = max;
        t.Built["TB_TOWN_HALL"] = max;
        Assert.Equal(BuildDenial.AlreadyBuilt, g.BuildCheck(t, "TB_TOWN_HALL", g.Current.Purse));
        Assert.Equal(BuildDenial.CantBuild, g.BuildCheck(t, "TB_NO_SUCH_BUILDING", g.Current.Purse));
    }

    [Fact]
    public void OnlyOneCapitolPerPlayer()
    {
        var (g, t) = Town();
        var other = new TownState { Object = -77, Type = t.Type, Owner = t.Owner };
        other.Built["TB_TOWN_HALL"] = 4;
        g.S.Towns.Add(other);
        Max(g, t, "TB_TOWN_HALL");
        t.Built["TB_TOWN_HALL"] = 3;
        Assert.Equal(BuildDenial.OnlyOneCapitol, g.BuildCheck(t, "TB_TOWN_HALL", g.Current.Purse));
        g.S.Towns.Remove(other);
        Assert.NotEqual(BuildDenial.OnlyOneCapitol, g.BuildCheck(t, "TB_TOWN_HALL", g.Current.Purse));
    }

    [Fact]
    public void GrailNeedsATearOfAshaInTheTownAndUsesItUp()
    {
        var (g, t) = Town();
        Assert.True(f.Db.MaxLevel(t.Type, "TB_GRAIL") > 0);
        Max(g, t, "TB_GRAIL");
        t.BuiltToday = false;
        Assert.Equal(BuildDenial.Grail, g.BuildCheck(t, "TB_GRAIL", g.Current.Purse));
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == t.Owner);
        h.InTown = t.Object;
        h.Garrisoned = false;
        global::H5.Adventure.Engine.Adventure.BagAdd(h, Engine.Adventure.GrailArtifact);
        var why = g.BuildCheck(t, "TB_GRAIL", g.Current.Purse);
        Assert.NotEqual(BuildDenial.Grail, why);
        Assert.Equal(BuildDenial.CanBuild, why);
        var r = g.Apply(new BuildCmd(t.Object, "TB_GRAIL") { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.DoesNotContain(Engine.Adventure.GrailArtifact, h.Backpack);
    }

    [Fact]
    public void ShipyardNeedsWater()
    {
        var (g, t) = Town();
        Assert.True(f.Db.MaxLevel(t.Type, "TB_SHIPYARD") > 0);
        Max(g, t, "TB_SHIPYARD");
        var why = g.BuildCheck(t, "TB_SHIPYARD", g.Current.Purse);
        if (!g.TownShipyardHasWater(t.Object)) Assert.Equal(BuildDenial.NoWater, why);
        else Assert.NotEqual(BuildDenial.NoWater, why);
    }

    [Fact]
    public void TownShipyardTableHasSixtyFourShipOffsetsBuiltFromEightRows()
    {
        // 00dde8b0 fills 010d9620 with eight rows; 00c5a480 tries eight orientations of each.
        var p = Engine.Adventure.TownShipPatterns().ToList();
        Assert.Equal(64, p.Count);
        Assert.Equal(((1, 8), (1, 7)), p[0]);                     // row (0, 8, 0, 7), first orientation
        Assert.Equal(((-8, 0), (-7, 0)), p[7]);                   // (−b, a | −d, c)
        Assert.Contains(p, x => x.Ship == (4, -8));               // row (3, 7, 2, 7), third orientation
    }

    [Fact]
    public void TownShipyardNeedsItsShipTileInTheTableWithWaterThereAndLandAtTheShore()
    {
        // A2M1's Sylvan town #2007: ShipTile (4, −8) is a table offset (row (3, 7, 2, 7)); water at +(4, −8), land at
        // +(3, −8). The plain slipway test also needs the ShipTile in the table.
        var map = f.Loader.Load(H5.Adventure.Map.MapCatalog.Find(f.Fs, f.Install, "A2M1")!);
        var g = Engine.Adventure.NewGame(f.Db, map, GameSetup.AllPlayers(map, 0, 1)).Game;
        var o = map.Objects.First(x => x.Kind == H5.Adventure.Map.ObjectKind.Town && x.ShipTile == (4, -8));
        Assert.True(g.TownShipyardHasWater(o.Index));
        o.ShipTile = (4, -7);                                      // not a ship offset of the table
        Assert.False(g.TownShipyardHasWater(o.Index));
        // 00c0f720: a value above 0 in the terrain's second float grid (chunk 13) at the tile's vertex is no water
        // for the ship pattern — at the ship tile the pattern fails.
        o.ShipTile = (4, -8);
        var floor = map.Floor(o.Pos.Floor)!;
        var t = floor.Data!;
        var keep = t.Heights2;
        var raised = new float[(t.TilesX + 1) * (t.TilesY + 1)];
        int sx = Math.Clamp(o.Pos.X + 4, 0, t.TilesX - 1), sy = Math.Clamp(o.Pos.Y - 8, 0, t.TilesY - 1);   // clamped as 00c0f720 does
        raised[sy * (t.TilesX + 1) + sx] = 0.5f;
        t.Heights2 = new H5.Assets.Terrain.Grid<float>(t.TilesX + 1, t.TilesY + 1, raised);
        Assert.False(g.TownShipyardHasWater(o.Index));
        t.Heights2 = keep;
        Assert.True(g.TownShipyardHasWater(o.Index));
    }

    [Fact]
    public void TownIncomePerHallLevelGrailAndTaxpayers()
    {
        var (g, t) = Town();
        Array.Fill(t.Garrison, null);
        t.Specialization = null;
        t.Built["TB_MARKETPLACE"] = 0;
        t.Built["TB_GRAIL"] = 0;
        foreach (var (lvl, gold) in new[] { (0, 0), (1, 500), (2, 1000), (3, 2000), (4, 4000) })
        {
            t.Built["TB_TOWN_HALL"] = lvl;
            Assert.Equal(gold, g.TownIncome(t)[Purse.Gold]);
        }
        t.Built["TB_GRAIL"] = 1;
        Assert.Equal(9000, g.TownIncome(t)[Purse.Gold]);
        t.Built["TB_GRAIL"] = 0;
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 30);
        bool tax = f.Core.Creatures["CREATURE_PEASANT"].Has("ABILITY_TAXPAYER");
        Assert.Equal(4000 + (tax ? 30 : 0), g.TownIncome(t)[Purse.Gold]);
        // No town hall: nothing at all, not even the silo or the grail.
        t.Built["TB_TOWN_HALL"] = 0;
        t.Built["TB_GRAIL"] = 1;
        t.Built["TB_MARKETPLACE"] = 2;
        Assert.All(g.TownIncome(t).R, v => Assert.Equal(0, v));
    }

    [SkippableFact]
    public void IncomeSourcesSplitAsTheExeRecord()
    {
        // 00cd43f0 / 00b4e100 fill the player's income record by source (the resource tooltip 00671fa0 reads it): hall gold
        // 500 / 1000 / 2000 to the town halls and level 4's second 2000 to the capitol, the grail 5000, garrison taxpayers
        // to peasants; heroes' Suzerain / Estates to abilities, sacks of gold to artifacts. Each part has its moon factor;
        // the festival halving (paid purse only) is not in the record.
        var (g, t) = Town();
        var p = g.S.Players.First(x => x.Index == t.Owner);
        foreach (var x in g.S.Towns.Where(x => x.Owner == p.Index && x != t)) x.Owner = -1;
        foreach (var idx in ((IReadOnlyDictionary<int, ObjState>)g.S.Objects).Where(e => e.Value.Owner == p.Index).Select(e => e.Key).ToList()) g.S.Objects[idx].Owner = -1;
        foreach (var h in g.S.Heroes.Where(h => h.Owner == p.Index)) h.Alive = false;
        var hero = Require.Found(g.S.Heroes.FirstOrDefault(), "a hero");
        hero.Owner = p.Index;
        hero.Alive = true;
        Array.Fill(t.Garrison, null);
        t.Specialization = null;
        t.Built["TB_MARKETPLACE"] = 0;
        t.Built["TB_TOWN_HALL"] = 4;
        t.Built["TB_GRAIL"] = 1;
        t.Garrison[0] = new Stack("CREATURE_PEASANT", 30);
        bool tax = f.Core.Creatures["CREATURE_PEASANT"].Has("ABILITY_TAXPAYER");
        hero.Specialization = "HERO_SPEC_SUZERAIN";
        hero.Artifacts.RemoveAll(a => a is "ENDLESS_SACK_OF_GOLD" or "ENDLESS_BAG_OF_GOLD");
        hero.Artifacts.Add("ENDLESS_SACK_OF_GOLD");
        Array.Fill(hero.Army, null);
        g.S.MoonWeek = "WEEK_OF_NOTHING";
        var src = g.ExpectedIncomeSources(p);
        Assert.Equal(2000, src.TownHalls[Purse.Gold]);
        Assert.Equal(2000, src.Capitol[Purse.Gold]);
        Assert.Equal(5000, src.Grail[Purse.Gold]);
        Assert.Equal(tax ? 30 : 0, src.Peasants[Purse.Gold]);
        Assert.Equal(250 + (hero.HasPerk("HERO_SKILL_ESTATES") ? 250 * (hero.HasArtifact("ARTIFACT_CROWN_OF_LEADER") ? 2 : 1) : 0), src.Abilities[Purse.Gold]);
        Assert.Equal(1000, src.Artifacts[Purse.Gold]);
        for (int i = 0; i < 7; i++) Assert.Equal(g.ExpectedIncome(p)[i], src.Total[i]);
        g.S.MoonWeek = "WEEK_OF_GOLD";
        src = g.ExpectedIncomeSources(p);
        Assert.Equal(4000, src.Capitol[Purse.Gold]);
        Assert.Equal(2000, src.Artifacts[Purse.Gold]);
        g.S.MoonWeek = "WEEK_OF_FESTIVALS";
        src = g.ExpectedIncomeSources(p);
        Assert.Equal(2000, src.TownHalls[Purse.Gold]);
        Assert.True(src.Total[Purse.Gold] > g.ExpectedIncome(p)[Purse.Gold]);
    }

    [Fact]
    public void MoonWeekIncomeFactorsFollowTheExeHelpers()
    {
        // 00bcda40 (gold: 0x3a ×2), 00bcda60 / 00bcda80 (wood, ore: 0x3c ×2), 00bcdaa0 (crystal, gems 0x38; mercury,
        // sulfur 0x39 ×2), every one ×3 for 0x37. Callers 00cd43f0 (town) / 00b08b20 (mine). WEEK_OF_FESTIVALS (0x3b) is not
        // a factor: the income rebuild 0098ef10 halves each flagged object's purse (00bcd9a0 → 009d0e90(2), integer).
        var (g, t) = Town();
        t.Built["TB_TOWN_HALL"] = 1;
        var p = g.S.Players.First(x => x.Index == t.Owner);
        foreach (var h in g.S.Heroes.Where(h => h.Owner == p.Index)) h.Alive = false;
        g.S.MoonWeek = "WEEK_OF_NOTHING";
        var plain = g.ExpectedIncome(p);
        Assert.True(plain[Purse.Gold] > 0);
        g.S.MoonWeek = "WEEK_OF_FESTIVALS";
        Assert.Equal(g.S.Towns.Where(x => x.Owner == p.Index).Sum(x => g.TownIncome(x)[Purse.Gold] / 2), g.ExpectedIncome(p)[Purse.Gold]);
        g.S.MoonWeek = "WEEK_OF_GOLD";
        Assert.Equal(plain[Purse.Gold] * 2, g.ExpectedIncome(p)[Purse.Gold]);
        g.S.MoonWeek = "WEEK_OF_CONJUNCTION";
        for (int i = 0; i < 7; i++) Assert.Equal(plain[i] * 3, g.ExpectedIncome(p)[i]);
    }

    [Fact]
    public void SiloIncomeNeedsTheSilo()
    {
        var (g, t) = Town();
        t.Built["TB_TOWN_HALL"] = 1;
        t.Built["TB_MARKETPLACE"] = 1;
        var one = g.TownIncome(t);
        t.Built["TB_MARKETPLACE"] = 2;
        var two = g.TownIncome(t);
        var silo = new Purse(f.Db.SiloIncome[t.Type]);
        for (int i = 0; i < 6; i++) Assert.True(two[i] - one[i] >= silo[i]);
    }
    [Fact]
    public void TradeGuildDrawsAWeeklyResourceAndRareSpecialisationsAddTwo()
    {
        // FUN_00cce410: ability 0x1d (Dungeon TB_SPECIAL_4) → resource = 008e7840(H(world seed, town id, week), 0, 5),
        // amount 2 for wood / ore else 1; without it −1 / 0. FUN_00cd2b90 (IAdvMapWeeklyUpdate vf 0, run by the new
        // week 00993cd0) pays it (00cce3c0) and +2 for TOWN_BONUS_MERCURY / _SULFUR / _GEMS / _CRYSTALS, then draws
        // again; nothing of it on other days.
        var (g, t) = Town();
        t.Type = "TOWN_DUNGEON";
        t.Built["TB_SPECIAL_4"] = 0;
        g.RollTradeGuild(t);
        Assert.Equal((-1, 0), (t.TradeGuildResource, t.TradeGuildAmount));
        t.Built["TB_SPECIAL_4"] = 1;
        g.RollTradeGuild(t);
        int want = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(t.Object), g.Db.MoonWeekIndex(g.S.MoonWeek)), 0, 5);
        Assert.Equal(want, t.TradeGuildResource);
        Assert.Equal(want <= Purse.Ore ? 2 : 1, t.TradeGuildAmount);
        t.Specialization = "GameMechanics/TownSpecialization/Dungeon/Random/Balvalak.xdb";
        string bonus = g.SpecializationBonus(t)!;
        int rare = bonus switch { "TOWN_BONUS_GEMS" => Purse.Gem, "TOWN_BONUS_MERCURY" => Purse.Mercury, _ => -1 };
        Assert.True(rare >= 0);
        var p = g.Current;
        var before = (int[])p.Purse.R.Clone();
        var expected = g.ExpectedIncome(p);
        int res = t.TradeGuildResource, amt = t.TradeGuildAmount;
        int day = g.S.Day;
        while (g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        for (int i = 0; i < 6; i++) Assert.Equal(before[i] + expected[i], p.Purse[i]);   // day 2: income only
        g.S.Moon = null;          // keep the week (and the income factors) fixed across the new week
        g.S.Day = 7;
        before = (int[])p.Purse.R.Clone();
        expected = g.ExpectedIncome(p);
        res = t.TradeGuildResource; amt = t.TradeGuildAmount;
        while (g.S.Day == 7) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        var extra = new int[7];
        extra[rare] += 2;
        extra[res] += amt;
        for (int i = 0; i < 6; i++) Assert.Equal(before[i] + expected[i] + extra[i], p.Purse[i]);
    }

    [Fact]
    public void MysticPondGivesAWeeklyRandomResource()
    {
        // FUN_00cce350 (town vf 0x84, from the weekly 00cd2b90): ability 0xc (Preserve TB_SPECIAL_2 level 1):
        // r = 008e7840(H(world seed, town +8, week), 0, 5), +10 for wood / ore, else +5.
        var (g, t) = Town();
        t.Type = "TOWN_PRESERVE";
        t.Specialization = null;
        var inc = new Purse();
        g.MysticPond(t, inc);
        Assert.All(inc.R, v => Assert.Equal(0, v));
        t.Built["TB_SPECIAL_2"] = 1;
        g.MysticPond(t, inc);
        int r = ExeHashRandom.Range(ExeHashRandom.Hash(g.S.WorldSeed, g.WorldId(t.Object), g.Db.MoonWeekIndex(g.S.MoonWeek)), 0, 5);
        Assert.Equal(r <= Purse.Ore ? 10 : 5, inc[r]);
        Assert.Equal(inc[r], inc.R.Sum());
    }

    [Fact]
    public void TradeGuildIsAnArtifactMerchantAndPurchasesRaiseItsBonus()
    {
        // FUN_00cce140: abilities 0x17 / 0x1d give the town a CBlackMarket (stocked on a build, 00cd4a40 at 00cd4db7).
        // CBuyBlackMarketArtifactCmd 00432640 → town vf 0x8c = FUN_00cd0190: minor +25 gold (+1 amount for wood / ore),
        // major +50 / +1, relic +100 / +2; the gold is paid with the town income (00cd43f0 → vf 0x88 at 00cd4521).
        var (g, t) = Town();
        t.Type = "TOWN_DUNGEON";
        t.Built["TB_SPECIAL_4"] = 1;
        Assert.True(Engine.Adventure.TownHasArtifactMerchant(t));
        g.StockArtifactMerchants();
        var stock = g.MerchantStock(t.Object);
        Assert.Equal(6, stock.Count);
        g.RollTradeGuild(t);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.InTown = t.Object;
        var incomeBefore = g.TownIncome(t)[Purse.Gold];
        int gold = 0, amount = t.TradeGuildAmount;
        bool woodOre = t.TradeGuildResource <= Purse.Ore;
        for (int slot = 0; slot < 6; slot++)
        {
            if (stock[slot] is not { } art) continue;
            Assert.True(g.Apply(new BuyMerchantArtifactCmd(h.Id, t.Object, slot) { Player = g.Current.Index }).Ok);
            switch (f.Db.ArtifactClass[art])
            {
                case "ARTF_CLASS_MINOR": gold += 25; if (woodOre) amount += 1; break;
                case "ARTF_CLASS_MAJOR": gold += 50; amount += 1; break;
                case "ARTF_CLASS_RELIC": gold += 100; amount += 2; break;
            }
        }
        Assert.True(gold > 0);
        Assert.Equal((gold, amount), (t.TradeGuildGold, t.TradeGuildAmount));
        Assert.Equal(incomeBefore + gold, g.TownIncome(t)[Purse.Gold]);
    }

    [Fact]
    public void TownStablesAndTheDailyManaRefillFollowTheExe()
    {
        // 00cd2390 → 00cd2230 on building the Haven Stables (ability 3): stables flag + VisitStablesMovementBonus once;
        // 00b50880 keeps the flag at a new week for a hero in such a town; 00b50470 refills mana in a town with a
        // guild or ability 0x27 (Stronghold TB_SPECIAL_1) at the hero's new day.
        var (g, t) = Town();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.InTown = t.Object;
        h.StablesThisWeek = false;
        t.Type = "TOWN_HEAVEN";
        int mp = h.MovePoints, bonus = DataFixture.Pick(600, 400);   // VisitStablesMovementBonus
        g.ScriptUpgradeBuilding(t, "TB_SPECIAL_4");
        Assert.True(h.StablesThisWeek);
        Assert.Equal(mp + bonus, h.MovePoints);
        g.ScriptUpgradeBuilding(t, "TB_SPECIAL_4");
        Assert.Equal(mp + bonus, h.MovePoints);                // once per week
        g.S.Day = 7;
        while (g.S.Day == 7) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.True(h.StablesThisWeek);                       // still in the Stables town at the new week

        t.Type = "TOWN_STRONGHOLD";
        t.Built["TB_MAGIC_GUILD"] = 0;
        t.Built["TB_SPECIAL_1"] = 0;
        h.Mana = 0;
        int day = g.S.Day;
        while (g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.True(h.Mana < g.MaxMana(h) || g.MaxMana(h) == 0);
        t.Built["TB_SPECIAL_1"] = 1;
        day = g.S.Day;
        while (g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Equal(g.MaxMana(h), h.Mana);
    }

    [Theory]
    [InlineData(false, false, 7)]
    [InlineData(true, false, 14)]
    [InlineData(false, true, 14)]
    [InlineData(true, true, 28)]
    public void DailyManaRegenerationFollowsTheExe(bool meditation, bool mysticism, int expected)
    {
        // 00b50470: mana += knowledge (vf 0x1c), ×2 for week 0x35 (00bcdc80, WEEK_OF_MEDITATION), ×2 with vf 0x174(0x28)
        // (HERO_SKILL_MYSTICISM), only below the maximum and capped at it.
        var (g, t) = Town();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.InTown = -1;
        h.Knowledge = 7;
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_MYSTICISM");
        h.Perks.RemoveAll(p => p is "HERO_SKILL_MYSTICISM" or "HERO_SKILL_BARBARIAN_MYSTICISM");
        if (mysticism) h.Perks.Add("HERO_SKILL_MYSTICISM");
        g.S.Day = 2;
        g.S.MoonWeek = meditation ? "WEEK_OF_MEDITATION" : "WEEK_OF_NOTHING";
        h.Mana = 0;
        int day = g.S.Day;
        while (g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Equal(Math.Min(g.MaxMana(h), expected), h.Mana);
        h.Mana = g.MaxMana(h) - 1;
        day = g.S.Day;
        while (g.S.Day == day) Assert.True(g.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok);
        Assert.Equal(g.MaxMana(h), h.Mana);
    }
    [Fact]
    public void MaxManaCountsWornKnowledgeArtifacts()
    {
        // Max mana = vf 0x130(vf 0x1c): the effective knowledge (00b4cd80) includes worn artifacts, the same value
        // GetHeroStat(STAT_KNOWLEDGE) reports — MMH55's H55_GetMaxMana (10 × that knowledge) must agree with the cap
        // ChangeHeroStat(STAT_MANA_POINTS) applies (005c3620 case 8), or its refill loop shows its sign forever.
        var (g, _) = Town();
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Perks.RemoveAll(p => p == "HERO_SKILL_INTELLIGENCE");
        h.Artifacts.Clear();
        h.Knowledge = 1;
        var art = g.Core.Artifacts.First(kv => kv.Value.Knowledge > 0);
        Assert.Equal(10, g.MaxMana(h));
        h.Artifacts.Add(art.Key);
        Assert.Equal(1 + art.Value.Knowledge, g.HeroKnowledge(h));
        Assert.Equal(10 * (1 + art.Value.Knowledge), g.MaxMana(h));
        h.Knowledge = 0;
        h.Artifacts.Clear();
        Assert.Equal(10, g.MaxMana(h));                    // knowledge below 2 reads 1
    }
}
