using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.AI;

// The AI's market exchange to afford a cost (exe FUN_008e70d0, "AI exchanges N X for M Y to fit cost"), used by the
// town build (FUN_009c5650, no money) and every creature purchase (FUN_00cdd630). With no marketplace it first builds
// marketplaces (FUN_008e6d60, "AI builded marketplace in town"). The exe applies the result as seven set-resource
// commands (FUN_005d5440, executed at once by FUN_00b0f550); here the purse is set the same way.
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// FUN_008e70d0: have = the purse; already affordable (FUN_009d0500 ≥ 1) → true. Without marketplaces: count the
    /// marketplaces the purse can pay for (<see cref="BuildMarketplaces"/>, nothing built); none → false; else their
    /// cost is taken off <c>have</c>. Then for each resource r in order with a deficit d = cost − have: among the other
    /// resources s with a surplus x = have − cost &gt; 0 and a rate q = MarketRates(s, markets, week)[r] &gt; 0, give
    /// (d − 1) / q + 1 (gold) or q · d (else) — at most x (non-gold rounded down to whole lots, none → skip, and r is
    /// tried again afterwards) — for give · q (gold) or give / q; the source with the highest
    /// weight(s) · max(0, supply − demand)[s] · 0.5 (the AI money values of the day; strict &gt;, the first on ties)
    /// is taken; no source → false. Marketplaces counted before are then built for real (the count must agree, else
    /// false) and the purse is set to <c>have</c>.
    /// The rate row is the exe's shared FUN_008e7b80 (called at 0x008e7264 with the marketplace count), which
    /// runs FUN_00bcdf70: in WEEK_OF_TRADE (MoonWeekID 0x34) every rate is halved, below 2 → 1 — the same function as the
    /// market screen and command (<see cref="Engine.Adventure.MarketRates"/> with the current week).
    /// GAP-details: the exe's two resource values of each trial (004ea050 ×4) are computed and unused, as here.
    /// </summary>
    public static bool MarketTrade(Engine.Adventure g, int player, int[] cost)
    {
        if (g.Player(player) is not { } p) return false;
        var have = (int[])p.Purse.R.Clone();
        if (!(Affordable(new Purse { R = have }, new Purse { R = cost }) < 1.0f)) return true;
        int markets = g.MarketplaceCount(p), built = 0;
        if (markets <= 0)
        {
            var acc = new int[7];
            built = BuildMarketplaces(g, p, acc, build: false);
            if (built <= 0) return false;
            markets += built;
            for (int i = 0; i < 7; i++) have[i] = unchecked(have[i] - acc[i]);
        }
        var surplus = new int[7];
        for (int i = 0; i < 7; i++) surplus[i] = Math.Max(0, unchecked((p.AiSupply?[i] ?? 0) - (p.AiDemand?[i] ?? 0)));
        var w = ResourceWeights(g, player);
        int week = g.CurrentMoonWeekIndex;
        for (int to = 0, guard = 0; to < 7 && guard < 256; to++, guard++)
        {
            int d = cost[to] - have[to];
            if (d <= 0) continue;
            int best = -1, bestGive = 0, bestGet = 0;
            bool bestPartial = false;
            double bestScore = 0.0;
            for (int src = 0; src < 7; src++)
            {
                if (src == to) continue;
                int x = have[src] - cost[src];
                if (x <= 0) continue;
                int q = Engine.Adventure.MarketRates(src, markets, week)[to];
                if (q <= 0) continue;
                bool partial = false;
                int give = to == Purse.Gold ? (d - 1) / q + 1 : unchecked(q * d);
                if (give > x)
                {
                    if (to != Purse.Gold) x = x / q * q;
                    if (x < 1) continue;
                    partial = true;
                    give = x;
                }
                int get = to == Purse.Gold ? unchecked(give * q) : give / q;
                double score = X87.Mul(X87.Mul(w[src], surplus[src]), 0.5);   // 0x008e735f..0x008e736b: FIMUL, FMUL 0.5 — chopped
                if (best == -1 || score > bestScore)
                {
                    bestScore = score; best = src; bestGive = give; bestGet = get; bestPartial = partial;
                }
            }
            if (best == -1) return false;
            have[to] += bestGet;
            have[best] -= bestGive;
            if (bestPartial) to--;
        }
        if (built > 0 && BuildMarketplaces(g, p, new int[7], build: true) != built) return false;
        SetPurse(g, p, have);
        return true;
    }

    /// <summary>
    /// FUN_008e6d60: none when supply − demand of wood is negative and there is no wood income. Otherwise, over the
    /// player's towns without a marketplace whose marketplace can be built now (town vf 0xac with the purse = 0): the
    /// running cost <paramref name="acc"/> plus this one must still be affordable, else stop; count it, and with
    /// <paramref name="build"/> build it (town vf 0x6c). Returns the count.
    /// vf 0x6c = 00cd4a40(world, key, free 0, 1) tests the purse (vf 0xac = 00cd6a90) but charges nothing (the charge of
    /// a build is the command's: 0042fd40, player vf 0xe0 after its vf 0x6c), so every town of the real pass is tested
    /// against the purse as it was before the pass. The CUpgradeTownBuildingCmd the pass also pushes (005e91f0, not free)
    /// is refused when it runs (00cd6a90: built today → 6) and the set-resource commands pushed after it set the purse
    /// to the trade's result, which already paid the marketplaces: ours builds through the charging `BuildCmd` and
    /// <see cref="SetPurse"/> then sets the same purse.
    /// </summary>
    static int BuildMarketplaces(Engine.Adventure g, PlayerState p, int[] acc, bool build)
    {
        int wood = unchecked((p.AiSupply?[Purse.Wood] ?? 0) - (p.AiDemand?[Purse.Wood] ?? 0));
        if (wood < 0 && g.ExpectedIncome(p)[Purse.Wood] < 1) return 0;
        Array.Clear(acc);
        var purse = new Purse { R = (int[])p.Purse.R.Clone() };   // the exe's direct build (vf 0x6c) charges nothing
        var picked = new List<int>();
        foreach (var t in g.S.Towns.Where(t => t.Owner == p.Index).ToList())
        {
            if (t.Level("TB_MARKETPLACE") >= 1) continue;
            if (g.BuildCheck(t, "TB_MARKETPLACE", purse) != BuildDenial.CanBuild) continue;
            var total = new int[7];
            var c = NextLevelCost(g, t, "TB_MARKETPLACE");
            for (int i = 0; i < 7; i++) total[i] = unchecked(acc[i] + c[i]);
            if (Affordable(purse, new Purse { R = total }) < 1.0f) break;
            Array.Copy(total, acc, 7);
            picked.Add(t.Object);
        }
        if (build) foreach (int o in picked) Send(g, new BuildCmd(o, "TB_MARKETPLACE") { Player = p.Index });
        return picked.Count;
    }

    /// <summary>The seven set-resource commands (FUN_005d5440): the purse becomes <paramref name="have"/>.</summary>
    static void SetPurse(Engine.Adventure g, PlayerState p, int[] have)
    {
        var delta = new int[7];
        bool any = false;
        for (int i = 0; i < 7; i++) { delta[i] = have[i] - p.Purse[i]; any |= delta[i] != 0; }
        if (!any) return;
        for (int i = 0; i < 7; i++) g.ScriptGive(p.Index, i, delta[i]);
    }
}
