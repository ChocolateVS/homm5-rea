using H5.Core.Numerics;
using H5.Adventure.State;

namespace H5.Adventure.Engine;

/// <summary>
/// Exchange resources at a marketplace (town building TB_MARKETPLACE) or a Trading Post map object
/// (MarketObject = that object's index; the hero must be standing on it).
/// From/To are Purse indices (0 Wood … 6 Gold); Amount is how much of From the player offers.
/// </summary>
public sealed record ExchangeResourcesCmd(int From, int To, int Amount, int MarketObject = -1) : AdvCommand;

/// <summary>
/// Sell the artifact at a hero's slot (exe NWorld::CSellArtifactInTownMarket, vtable 0xe0ee1c, built by 00624d50 with the
/// hero and the slot code 00b4d870 gives for the selected artifact, execute 0042cc10). <paramref name="Slot"/> uses the
/// hero screen's encoding: 0..9 = paper-doll position, (row + 1) * 1024 + column = a backpack entry.
/// </summary>
public sealed record SellArtifactCmd(int HeroId, int Slot) : AdvCommand;

/// <summary>A hero sold an artifact at a marketplace for <paramref name="Gold"/>.</summary>
public sealed record ArtifactSold(int HeroId, string Artifact, int Gold) : AdvEvent;

// Resource exchange exactly as H5_Game.exe 3.1 does it.
//
// Rates: FUN_008e7b80(give, marketplaces) copies one row of seven ints (one per resource received)
// from three static tables chosen by what is given — wood/ore (give < 2), mercury..gems (2..5), gold
// (6) — with the marketplace count clamped to 1..9. The tables are built at start-up by the static
// initialiser at 00dc64a0.. (rows 0xff7648 + 0x1c·(n-1) etc., seven pushed values per row, first
// argument = wood). Exchange: CExchangeResourcesCmd::Execute (FUN_004f4c10): for a non-gold target,
// received = offered / rate and the cost is received × rate (the remainder stays with the player);
// for gold, received = offered × rate and the cost is the whole offer.
//
// Marketplace count: the town market screen (0062d690 → 0062c870 → model 0062b870 +0x2c) takes
// max(1, CPlayer vf 0xf8 = FUN_004fbd80): over the player's towns (vf 0xc4) +1 for a built marketplace
// (town vf 0x34(2)) and +1 for the specialisation TOWN_BONUS_MARKETPLACE (town vf 0xdc = 6), the latter
// whether or not that town has a marketplace. A Trading Post trades at the 3-marketplace rates (fan
// manual "Adventure Map Locations"; its opener 005a5d90 → 0062d770 passes the count, not traced here).
// Week: the rate row gets the world's week (vf 0xb0, MoonWeekID) — the screen (0062b760) and the
// command (0062bb40 stores it at +0x20, 004f4c10 passes it) alike; 0x34 WEEK_OF_TRADE (00bcdf70) halves
// every rate (009d0e00, integer division) and raises any result below 2 to 1.
//
// Artifact selling: see ArtifactSellPrice (what the screen shows) and ArtifactSellGold (what the command pays).
public sealed partial class Adventure
{
    static readonly int[][] RatesCommon =
    {
        new[] { 10, 10, 20, 20, 20, 20, 25 }, new[] { 7, 7, 14, 14, 14, 14, 37 }, new[] { 5, 5, 10, 10, 10, 10, 50 },
        new[] { 5, 5, 9, 9, 9, 9, 62 }, new[] { 4, 4, 7, 7, 7, 7, 75 }, new[] { 3, 3, 6, 6, 6, 6, 87 },
        new[] { 3, 3, 5, 5, 5, 5, 100 }, new[] { 3, 3, 5, 5, 5, 5, 112 }, new[] { 2, 2, 4, 4, 4, 4, 120 },
    };

    static readonly int[][] RatesRare =
    {
        new[] { 5, 5, 10, 10, 10, 10, 50 }, new[] { 4, 4, 7, 7, 7, 7, 75 }, new[] { 3, 3, 5, 5, 5, 5, 100 },
        new[] { 2, 2, 4, 4, 4, 4, 125 }, new[] { 2, 2, 4, 4, 4, 4, 150 }, new[] { 2, 2, 3, 3, 3, 3, 175 },
        new[] { 2, 2, 3, 3, 3, 3, 200 }, new[] { 2, 2, 3, 3, 3, 3, 225 }, new[] { 1, 1, 2, 2, 2, 2, 250 },
    };

    static readonly int[][] RatesGold =
    {
        new[] { 2500, 2500, 5000, 5000, 5000, 5000, 0 }, new[] { 1667, 1667, 3333, 3333, 3333, 3333, 0 },
        new[] { 1250, 1250, 2500, 2500, 2500, 2500, 0 }, new[] { 1000, 1000, 2000, 2000, 2000, 2000, 0 },
        new[] { 834, 834, 1667, 1667, 1667, 1667, 0 }, new[] { 715, 715, 1429, 1429, 1429, 1429, 0 },
        new[] { 625, 625, 1250, 1250, 1250, 1250, 0 }, new[] { 556, 556, 1111, 1111, 1111, 1111, 0 },
        new[] { 500, 500, 1000, 1000, 1000, 1000, 0 },
    };

    /// <summary>
    /// Marketplaces counted for the exchange rates (CPlayer vf 0xf8 = FUN_004fbd80, the same count the Slave Market
    /// uses): +1 per owned town with a marketplace, +1 per owned town with TOWN_BONUS_MARKETPLACE. 0 = no trading.
    /// </summary>
    public int MarketplaceCount(PlayerState p) => SlaveMarketMarketplaces(p);

    /// <summary>MoonWeekID 0x34, the week whose rates 00bcdf70 halves.</summary>
    public const int WeekOfTrade = 0x34;

    /// <summary>
    /// Rate row for giving <paramref name="give"/> with <paramref name="marketplaces"/> counted in week
    /// <paramref name="week"/> (MoonWeekID; FUN_008e7b80 → 00bcdf70).
    /// </summary>
    public static int[] MarketRates(int give, int marketplaces, int week = 0)
    {
        if (give is < 0 or > 6 || marketplaces < 1) return new int[7];
        int row = Math.Min(marketplaces, 9) - 1;
        var table = give < 2 ? RatesCommon : give < 6 ? RatesRare : RatesGold;
        var r = (int[])table[row].Clone();
        if (week == WeekOfTrade)
            for (int i = 0; i < 7; i++) r[i] = r[i] / 2 < 2 ? 1 : r[i] / 2;
        return r;
    }

    /// <summary>
    /// What an exchange yields: how much of <paramref name="to"/> is received and how much of
    /// <paramref name="from"/> it costs (FUN_004f4c10). Received is 0 when the offer is too small.
    /// </summary>
    public static (int Received, int Cost) MarketQuote(int from, int to, int amount, int marketplaces, int week = 0)
    {
        if (from == to || amount <= 0) return (0, 0);
        int rate = MarketRates(from, marketplaces, week)[to];
        if (rate <= 0) return (0, 0);
        if (to == Purse.Gold) return (amount * rate, amount);
        int received = amount / rate;
        return (received, received * rate);
    }

    /// <summary>Marketplace count that applies to an exchange (a Trading Post fixes it at 3).</summary>
    int ExchangeMarketplaces(PlayerState p, int marketObject, out string? error)
    {
        error = null;
        if (marketObject >= 0)
        {
            var o = Map.Objects.ElementAtOrDefault(marketObject);
            if (o == null || o.Shared.Type != "BUILDING_TRADING_POST" || S.Obj(marketObject).Removed) { error = "not a trading post"; return 0; }
            if (!S.Heroes.Any(h => h.Alive && h.Owner == p.Index && HeroAt(h, o))) { error = "no hero at the trading post"; return 0; }
            return 3;
        }
        int n = MarketplaceCount(p);
        if (n < 1) error = "no marketplace";
        return n;
    }

    string? DoExchange(ExchangeResourcesCmd c)
    {
        var p = Current;
        if (c.From is < 0 or > 6 || c.To is < 0 or > 6 || c.From == c.To) return "bad resources";
        int markets = ExchangeMarketplaces(p, c.MarketObject, out var err);
        if (err != null) return err;
        if (c.Amount <= 0 || c.Amount > p.Purse[c.From]) return "not enough resources";
        var (received, cost) = MarketQuote(c.From, c.To, c.Amount, markets, CurrentMoonWeekIndex);
        if (received <= 0) return "offer too small";
        var d = new int[7];
        d[c.From] = -cost;
        d[c.To] = received;
        p.Purse[c.From] -= cost;
        p.Purse[c.To] += received;
        // CExchangeResourcesCmd (004f4c10): two vf 0xdc calls (004f4cdc / 004f4cfb); only the gain logs.
        var gain = new int[7];
        gain[c.To] = received;
        LogPurseChange(p, gain);
        Emit(new ResourcesChanged(p.Index, d, (int[])p.Purse.R.Clone()));
        return null;
    }

    /// <summary>
    /// The price the marketplace's artifact page shows (jog-dial tooltip TT_ARTIFACT_SELL_FORMAT 00623160, confirmation
    /// ARTIFACT_SELL_FORMAT 00622650): FILD the artifact's cost FUN_00ca6410 (CostOfGold, halved in the Week of Trade —
    /// <see cref="MerchantPrice"/>) · Marketplace_ArtifactSellCostOfGoldCoef (RPGStats +0x1c8; stock 0.5, MMH55 0.250001),
    /// a plain FISTP — truncated under the game's chop control word.
    /// </summary>
    public int ArtifactSellPrice(string artifact)
    {
        if (!Core.Artifacts.ContainsKey(artifact)) return 0;
        return (int)X87.Mul(MerchantPrice(artifact), SellCoef);
    }

    /// <summary>
    /// The gold the sale pays (CSellArtifactInTownMarket execute 0042cc10 at 0042cd80..0042cdb9, and the page's gold strip
    /// 006240b0): floor(cost · coef + 0.5) — FILD cost, FMUL the float coefficient, FADD the double 0.5 at 00e0f470, both
    /// chopped to a float by the control word, then floor. With an odd half-price (stock coefficient 0.5, cost 4m + 3) the
    /// sale pays one more than the tooltip and the confirmation show. Shared by the human command and the AI.
    /// </summary>
    public int ArtifactSellGold(string artifact)
    {
        if (!Core.Artifacts.ContainsKey(artifact)) return 0;
        return (int)Math.Floor(X87.AddExact(X87.Mul(MerchantPrice(artifact), SellCoef), 0.5));
    }

    float SellCoef => (float)Core.Stats.Get("adventure/Marketplace_ArtifactSellCostOfGoldCoef", 0.5);

    /// <summary>
    /// Where the artifact pages of UI/MarketplaceAndMail sell: the town marketplace (006183c0, a town of the hero's owner
    /// with TB_MARKETPLACE, the hero in it) or a Trading Post the hero stands at (005a5d90 → 0062d770). The execute 0042cc10
    /// checks neither — the screen is the only sender — so this is the command's guard for commands from the network.
    /// </summary>
    public bool CanSellArtifacts(HeroState h)
    {
        if (h.InTown != -1 && S.Town(h.InTown) is { } t) return t.Owner == h.Owner && t.Level("TB_MARKETPLACE") >= 1;
        return Map.Objects.Any(o => o.Shared.Type == "BUILDING_TRADING_POST" && !S.Obj(o.Index).Removed && HeroAt(h, o));
    }

    /// <summary>
    /// 0042cc10: the hero must be alive (command +0xc); the slot (+0x10) is a paper-doll position 0..9 or a backpack entry
    /// inside its row (00433da0); the artifact there must be live (006cbbf0). Hero vf 0x90 takes it (00b543d0), the
    /// owner gains <see cref="ArtifactSellGold"/> (player vf 0xd8 with the gold, then vf 0xdc logs it).
    /// </summary>
    string? DoSellArtifact(SellArtifactCmd c)
    {
        var h = S.Hero(c.HeroId);
        if (h == null || !h.Alive || h.Owner != Current.Index) return "not your hero";
        if (!CanSellArtifacts(h)) return "no marketplace here";
        if (ArtifactAtSlot(h, c.Slot) is not { } art) return "no artifact there";
        int gold = ArtifactSellGold(art);
        bool worn = c.Slot is >= 0 and < 10;
        TakeInstance(h, art, worn);
        TakeFromSlot(h, c.Slot);
        Emit(new ArtifactSold(h.Id, art, gold));
        GiveOne(Current, Purse.Gold, gold);
        return null;
    }
}
