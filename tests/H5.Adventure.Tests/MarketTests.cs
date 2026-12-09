using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>Resource exchange and artifact selling, against the tables in H5_Game.exe (00dc64a0..).</summary>
[Collection("adv")]
public class MarketTests(Fixture f)
{
    [Fact]
    public void RatesMatchTheExeTables()
    {
        Assert.Equal(new[] { 10, 10, 20, 20, 20, 20, 25 }, Engine.Adventure.MarketRates(Purse.Wood, 1));
        Assert.Equal(new[] { 2, 2, 4, 4, 4, 4, 120 }, Engine.Adventure.MarketRates(Purse.Ore, 9));
        Assert.Equal(new[] { 3, 3, 5, 5, 5, 5, 100 }, Engine.Adventure.MarketRates(Purse.Crystal, 3));
        Assert.Equal(new[] { 1250, 1250, 2500, 2500, 2500, 2500, 0 }, Engine.Adventure.MarketRates(Purse.Gold, 3));
        // More than nine marketplaces trade like nine; none means no trading.
        Assert.Equal(Engine.Adventure.MarketRates(Purse.Gem, 9), Engine.Adventure.MarketRates(Purse.Gem, 14));
        Assert.All(Engine.Adventure.MarketRates(Purse.Wood, 0), r => Assert.Equal(0, r));
    }

    [Fact]
    public void WeekOfTradeHalvesEveryRate()
    {
        // 008e7b80 → 00bcdf70 with MoonWeekID 0x34: rate / 2 (009d0e00), below 2 → 1.
        Assert.Equal(new[] { 5, 5, 10, 10, 10, 10, 12 }, Engine.Adventure.MarketRates(Purse.Wood, 1, Engine.Adventure.WeekOfTrade));
        Assert.Equal(new[] { 1, 1, 2, 2, 2, 2, 60 }, Engine.Adventure.MarketRates(Purse.Ore, 9, Engine.Adventure.WeekOfTrade));
        Assert.Equal(new[] { 1, 1, 1, 1, 1, 1, 125 }, Engine.Adventure.MarketRates(Purse.Crystal, 9, Engine.Adventure.WeekOfTrade));
        Assert.Equal(new[] { 625, 625, 1250, 1250, 1250, 1250, 1 }, Engine.Adventure.MarketRates(Purse.Gold, 3, Engine.Adventure.WeekOfTrade));
        Assert.Equal(Engine.Adventure.WeekOfTrade, f.Db.MoonWeekIndex("WEEK_OF_TRADE"));
        // The command reads the world's week (004f4c10 gets it from 0062bb40).
        var g = f.NewGame();
        var p = g.Current;
        var town = g.S.Towns.First(t => t.Owner == p.Index);
        foreach (var t in g.S.Towns.Where(t => t.Owner == p.Index)) { t.Built.Remove("TB_MARKETPLACE"); t.Specialization = ""; }
        town.Built["TB_MARKETPLACE"] = 1;
        g.S.MoonWeek = "WEEK_OF_TRADE";
        p.Purse = new Purse(new Resources(30, 30, 10, 10, 10, 10, 20000));
        Assert.True(g.Apply(new ExchangeResourcesCmd(Purse.Gold, Purse.Ore, 2500) { Player = p.Index }).Ok);
        Assert.Equal(32, p.Purse[Purse.Ore]);
        Assert.Equal(20000 - 2500, p.Purse[Purse.Gold]);
    }

    [Fact]
    public void MarketplaceCountIsThePlayersF8Count()
    {
        // FUN_004fbd80: +1 per town with a marketplace, +1 per town with TOWN_BONUS_MARKETPLACE (marketplace or not).
        var g = f.NewGame();
        var p = g.Current;
        var mine = g.S.Towns.Where(t => t.Owner == p.Index).ToList();
        foreach (var t in mine) { t.Built.Remove("TB_MARKETPLACE"); t.Specialization = ""; }
        Assert.Equal(0, g.MarketplaceCount(p));
        mine[0].Specialization = "/GameMechanics/TownSpecialization/Fortress/Random/Market.xdb";
        Assert.Equal("TOWN_BONUS_MARKETPLACE", g.SpecializationBonus(mine[0]));
        Assert.Equal(1, g.MarketplaceCount(p));
        mine[0].Built["TB_MARKETPLACE"] = 1;
        Assert.Equal(2, g.MarketplaceCount(p));
    }

    [Fact]
    public void QuotesFollowTheExchangeCommand()
    {
        // 1 marketplace: 25 wood buy 2 ore at 10:1 (5 wood kept back), 3 wood sell for 75 gold.
        Assert.Equal((2, 20), Engine.Adventure.MarketQuote(Purse.Wood, Purse.Ore, 25, 1));
        Assert.Equal((75, 3), Engine.Adventure.MarketQuote(Purse.Wood, Purse.Gold, 3, 1));
        // Gold buys rare resources at 5000 each with one marketplace.
        Assert.Equal((2, 10000), Engine.Adventure.MarketQuote(Purse.Gold, Purse.Sulfur, 12000, 1));
        Assert.Equal((0, 0), Engine.Adventure.MarketQuote(Purse.Gold, Purse.Gold, 100, 1));
        Assert.Equal((0, 0), Engine.Adventure.MarketQuote(Purse.Mercury, Purse.Gem, 9, 1));
    }

    [Fact]
    public void ExchangeNeedsAMarketplaceAndMovesResources()
    {
        var g = f.NewGame();
        var p = g.Current;
        foreach (var t in g.S.Towns.Where(t => t.Owner == p.Index)) t.Built.Remove("TB_MARKETPLACE");
        p.Purse = new Purse(new Resources(30, 30, 10, 10, 10, 10, 20000));
        Assert.False(g.Apply(new ExchangeResourcesCmd(Purse.Wood, Purse.Gold, 10) { Player = p.Index }).Ok);

        var town = g.S.Towns.First(t => t.Owner == p.Index);
        town.Built["TB_MARKETPLACE"] = 1;
        int n = g.MarketplaceCount(p);
        Assert.InRange(n, 1, 2);
        var (received, cost) = Engine.Adventure.MarketQuote(Purse.Wood, Purse.Gold, 10, n);
        var r = g.Apply(new ExchangeResourcesCmd(Purse.Wood, Purse.Gold, 10) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(30 - cost, p.Purse[Purse.Wood]);
        Assert.Equal(20000 + received, p.Purse[Purse.Gold]);
        Assert.False(g.Apply(new ExchangeResourcesCmd(Purse.Wood, Purse.Wood, 1) { Player = p.Index }).Ok);
        Assert.False(g.Apply(new ExchangeResourcesCmd(Purse.Gem, Purse.Gold, 999) { Player = p.Index }).Ok);
    }

    [Fact]
    public void ArtifactsSellFromTheirSlotAtAMarketplaceOrATradingPost()
    {
        var g = f.NewGame();
        var p = g.Current;
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == p.Index);
        var town = g.S.Towns.First(t => t.Owner == p.Index);
        var art = f.Db.Core.Artifacts.Values.First(a => a.CostOfGold > 0);
        h.Bag = HeroState.NewBag();
        Engine.Adventure.BagAdd(h, art.Id);
        int slot = Engine.Adventure.BagSlot(0, 0);
        h.InTown = -1;
        Assert.False(g.Apply(new SellArtifactCmd(h.Id, slot) { Player = p.Index }).Ok);   // no marketplace, no trading post
        h.InTown = town.Object;
        town.Built["TB_MARKETPLACE"] = 1;
        Assert.False(g.Apply(new SellArtifactCmd(h.Id, Engine.Adventure.BagSlot(1, 0)) { Player = p.Index }).Ok);   // empty slot
        int gold = p.Purse[Purse.Gold];
        var r = g.Apply(new SellArtifactCmd(h.Id, slot) { Player = p.Index });
        Assert.True(r.Ok, r.Error);
        Assert.Equal(gold + g.ArtifactSellGold(art.Id), p.Purse[Purse.Gold]);
        Assert.DoesNotContain(art.Id, h.Backpack);
        // A worn artifact sells from its paper-doll position.
        h.Artifacts.Add(art.Id);
        int pos = Enumerable.Range(0, 10).First(i => g.ArtifactAtSlot(h, i) == art.Id);
        Assert.True(g.Apply(new SellArtifactCmd(h.Id, pos) { Player = p.Index }).Ok);
        Assert.DoesNotContain(art.Id, h.Artifacts);
    }

    [Fact]
    public void SalePaysFloorOfPricePlusHalfWhileThePageShowsTheTruncatedPrice()
    {
        var g = f.NewGame();
        float coef = DataFixture.Pick(0.5f, 0.250001f);
        foreach (var a in f.Db.Core.Artifacts.Values.Where(a => a.CostOfGold > 0))
        {
            // 00623160 / 00622650: FISTP (chop) of cost · coef; 0042cc10: floor(cost · coef + 0.5).
            Assert.Equal((int)(a.CostOfGold * (double)coef), g.ArtifactSellPrice(a.Id));
            Assert.Equal((int)Math.Floor(a.CostOfGold * (double)coef + 0.5), g.ArtifactSellGold(a.Id));
        }
        if (!DataFixture.Mmh55 && f.Db.Core.Artifacts.Values.FirstOrDefault(a => a.CostOfGold % 4 == 3) is { } odd)
            Assert.Equal(g.ArtifactSellPrice(odd.Id) + 1, g.ArtifactSellGold(odd.Id));
        // FUN_00ca6410 halves the cost in the Week of Trade (00bce000).
        var art = f.Db.Core.Artifacts.Values.First(a => a.CostOfGold >= 1000);
        int before = g.ArtifactSellGold(art.Id);
        g.S.MoonWeek = "WEEK_OF_TRADE";
        Assert.Equal((int)Math.Floor(art.CostOfGold / 2 * (double)coef + 0.5), g.ArtifactSellGold(art.Id));
        Assert.True(g.ArtifactSellGold(art.Id) < before);
    }
}
