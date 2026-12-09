using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>Thieves' guild (CPlayersThievesInfo 00504380 / 005041a0 / 005056b0, words 00503db0).</summary>
[Collection("adv")]
public class ThievesInfoTests(Fixture f)
{
    [Fact]
    public void CountWordsFollowTheExeThresholds()
    {
        int[] at = { 0, 4, 5, 9, 10, 19, 20, 49, 50, 99, 100, 249, 250, 499, 500, 999, 1000, 99999 };
        int[] want = { 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8 };
        Assert.Equal(want, at.Select(Engine.Adventure.ThievesCountWord).ToArray());
    }

    [Fact]
    public void ThresholdsLevelsAndRevealOrder()
    {
        var g = f.NewGame("A2M1");
        int players = g.S.Players.Count(p => p.Alive);
        int n = players > 2 ? 3 : players;
        foreach (var (p, i) in g.S.Players.Where(p => p.Alive).Select((p, i) => (p, i))) p.Purse[Purse.Gold] = 1000 * (i + 1);
        var info = g.BuildThievesInfo(0);

        // Index 0: T[0] - 2 = -1, one reveal step → level 0, nothing shown.
        Assert.Equal(1, info.Thresholds[0]);
        Assert.Equal(0, info.Level);
        Assert.Empty(info.Visible());

        // Each buy reveals one more line; the lowest-ranked line of a category comes first, players only (precision 0).
        Assert.True(info.Buy());
        var v = info.Visible();
        var first = Assert.Single(v);
        Assert.Equal("HeroesCount", first.Name);
        if (first.Entries.Count > 1) Assert.Equal(-1, first.Entries[0].Player);   // the leader stays hidden
        Assert.NotEqual(-1, first.Entries[^1].Player);
        Assert.Equal(-2, first.Entries[^1].CountType);

        // Gold is ranked descending and truncated to N.
        var full = g.BuildThievesInfo(99);
        Assert.Equal(full.Thresholds[^1] - 1, full.Level);       // clamped to the last index
        Assert.False(full.CanBuy);
        var gold = full.Visible().First(c => c.Name == "GoldAmount");
        Assert.Equal(n, gold.Entries.Count);
        Assert.All(gold.Entries, e => Assert.Equal(-1, e.CountType));   // fully revealed: exact values
        Assert.True(gold.Entries.Select(e => e.Value).SequenceEqual(gold.Entries.Select(e => e.Value).OrderByDescending(x => x)));
    }

    [Fact]
    public void BestHeroIsRankedByTheHeroEstimate()
    {
        // 005046c0: FUN_004eb050(hero, 0) per hero, the maximum per player; the list sorts by it (descending, stable).
        var g = f.NewGame("A2M1");
        var owners = g.S.Players.Where(p => p.Alive && g.S.Heroes.Any(h => h.Alive && h.Owner == p.Index)).ToList();
        Assert.True(owners.Count >= 2);
        var ai = new H5.Adventure.AI.OriginalAdventureAI();
        var st = H5.Adventure.AI.AdventureAiStats.Load(g.Core);
        // Experience raises the estimate (its level value) and no army power: the last player's hero gets it.
        var last = g.S.Heroes.Last(h => h.Alive && h.Owner == owners[^1].Index);
        last.Experience += 5_000_000;
        var expected = owners
            .Select(p => (p.Index, Power: g.S.Heroes.Where(h => h.Alive && h.Owner == p.Index)
                .Max(h => (double)ai.HeroEstimate(g, st, h, H5.Adventure.AI.HeroRole.Freelancer))))
            .OrderByDescending(x => x.Power).Select(x => x.Index).Take(owners.Count > 2 ? 3 : owners.Count).ToList();
        Assert.Equal(owners[^1].Index, expected[0]);
        var best = g.BuildThievesInfo(99).Visible().First(c => c.Name == "BestHeroes");
        Assert.Equal(expected, best.Entries.Select(e => e.Player).ToList());
    }

    [Fact]
    public void DenIndexIsDensOwnedPlusOne()
    {
        var g = f.NewGame("A2M1");
        var p = g.Current;
        Assert.Equal(0, g.ThievesDensOwned(p));
        var info = g.BuildThievesInfo(g.ThievesDensOwned(p) + 1);
        Assert.Equal(info.Thresholds[Math.Min(1, info.Thresholds.Count - 1)] - 1, info.Level);
        Assert.Equal(250, ThievesInfo.Cost);
    }

    [Fact]
    public void ThievesLevelCountsDensTaverns()
    {
        // Player vf 0x138 (004fb790) changes only through vf 0x134 (004fb760): a town joining (004feea0) / leaving
        // (004fdea0) ±1 with a tavern (town vf 0x34(4)) and ±1 with TOWN_BONUS_THIEVES_GUILD (vf 0xdc = 5), the tavern
        // built (00cd4a40) +1 / lost (00cd4f30) −1, a den's owner change ±1.
        var g = f.NewGame("A2M1");
        var p = g.Current;
        var mine = g.S.Towns.Where(t => t.Owner == p.Index).ToList();
        Assert.NotEmpty(mine);
        foreach (var t in mine) t.Built["TB_TAVERN"] = 0;
        int baseLevel = g.ThievesLevel(p);
        Assert.Equal(g.ThievesDensOwned(p) + mine.Count(t => g.SpecializationBonus(t) == "TOWN_BONUS_THIEVES_GUILD"), baseLevel);
        mine[0].Built["TB_TAVERN"] = 1;
        Assert.Equal(baseLevel + 1, g.ThievesLevel(p));
        mine[0].Owner = -1;
        Assert.Equal(baseLevel - (g.SpecializationBonus(mine[0]) == "TOWN_BONUS_THIEVES_GUILD" ? 1 : 0), g.ThievesLevel(p));
    }
}
