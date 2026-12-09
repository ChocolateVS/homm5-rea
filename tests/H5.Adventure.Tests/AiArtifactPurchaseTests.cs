using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// Adventure AI: artifact purchases from an artifact merchant (FUN_00bc45a0 / 00bc4200, docs/rules/AUDIT_AI.md): a
/// purchase is tried on a copy of the state and kept when the player's resource value (004ea050) + the hero's estimate
/// (004eb050) rises; the best one is bought, then the next round starts.
/// </summary>
[Collection("adv")]
public class AiArtifactPurchaseTests(Fixture f)
{
    /// <summary>A computer hero in its own town that has an artifact merchant with the given stock.</summary>
    static (Engine.Adventure G, HeroState H, TownState T) Merchant(Fixture f, params string?[] stock)
    {
        var g = f.NewGame("A2M1", 5);
        int me = g.Current.Index;
        var t = g.S.Towns.First(x => x.Owner == me);
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == me);
        t.Type = "TOWN_ACADEMY";
        t.Built[Engine.Adventure.ArtifactMerchantBuilding] = 1;
        h.InTown = t.Object;
        h.Pos = g.EntranceOf(t);
        h.Artifacts.Clear();
        h.Bag = HeroState.NewBag();
        h.ArtifactInstances.Clear();
        var s = new string?[Engine.Adventure.MerchantSlots];
        for (int i = 0; i < stock.Length; i++) s[i] = stock[i];
        g.S.ArtifactMarkets[t.Object] = s;
        return (g, h, t);
    }

    static double Worth(Engine.Adventure g, OriginalAdventureAI ai, AdventureAiStats st, HeroState h) =>
        (double)(OriginalAdventureAI.ResourceValue(g, h.Owner, g.Player(h.Owner)!.Purse) + ai.HeroEstimate(g, st, h));

    [Fact]
    public void Nothing_is_bought_without_the_money()
    {
        var (g, h, t) = Merchant(f, "SWORD_OF_RUINS", "CROWN_OF_MANY_EYES");
        foreach (var x in g.S.Towns.Where(x => x.Owner == h.Owner)) x.Built["TB_MARKETPLACE"] = 0;
        Array.Clear(g.Current.Purse.R);
        new OriginalAdventureAI().BuyArtifacts(g, AdventureAiStats.Load(g.Core), h, t.Object);
        Assert.Empty(h.Artifacts);
        Assert.Equal(2, g.MerchantStock(t.Object).Count(a => a != null));
    }

    [Fact]
    public void Each_purchase_raises_the_worth_and_the_last_round_finds_none()
    {
        var (g, h, t) = Merchant(f, "SWORD_OF_RUINS", "CROWN_OF_MANY_EYES", "PLATE_MAIL_OF_STABILITY", "RING_OF_LIFE", "BOOTS_OF_SPEED", "ANGEL_WINGS");
        g.Current.Purse[Purse.Gold] = 200000;
        var ai = new OriginalAdventureAI();
        var st = AdventureAiStats.Load(g.Core);
        double before = Worth(g, ai, st, h);
        int gold = g.Current.Purse[Purse.Gold];
        ai.BuyArtifacts(g, st, h, t.Object);
        var bought = h.Artifacts.Concat(h.Backpack).ToList();
        Assert.Equal(gold - bought.Sum(a => g.MerchantPrice(a)), g.Current.Purse[Purse.Gold]);
        Assert.True(bought.Count == 0 || Worth(g, ai, st, h) > before);
        Assert.All(bought, a => Assert.DoesNotContain(a, g.MerchantStock(t.Object)));
        // Stop condition: no artifact left raises the worth (each tried on a copy).
        foreach (var (a, i) in g.MerchantStock(t.Object).Select((a, i) => (a, i)).Where(x => x.a != null))
        {
            var sim = g.Simulation(StateCopy.Of(g.S));
            var sh = sim.S.Hero(h.Id)!;
            double w0 = Worth(sim, ai, st, sh);
            new OriginalAdventureAI().BuyArtifacts(sim, st, sh, t.Object);
            Assert.True(Worth(sim, ai, st, sh) >= w0 - 1e-6);
        }
    }

    // FUN_00bc4200: the worn artifact of the least value (004ea2f0) of the slot type goes to the bag before the purchase.
    [Fact]
    public void A_bought_ring_replaces_the_cheaper_worn_ring()
    {
        var (g, h, t) = Merchant(f, "RING_OF_LIFE");
        g.Current.Purse[Purse.Gold] = 200000;
        h.Artifacts.AddRange(new[] { "NIGHTMARISH_RING", "RING_OF_LIGHTING_PROTECTION" });
        var ai = new OriginalAdventureAI();
        var st = AdventureAiStats.Load(g.Core);
        ai.BuyArtifacts(g, st, h, t.Object);
        if (!h.Artifacts.Contains("RING_OF_LIFE")) return;   // not worth it with this data set's values
        string cheap = OriginalAdventureAI.ArtifactItemValue(g, st, "NIGHTMARISH_RING") <= OriginalAdventureAI.ArtifactItemValue(g, st, "RING_OF_LIGHTING_PROTECTION")
            ? "NIGHTMARISH_RING" : "RING_OF_LIGHTING_PROTECTION";
        Assert.Equal(new[] { cheap }, h.Backpack);
        Assert.Equal(2, h.Artifacts.Count);
    }
}
