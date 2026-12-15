using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// Creature purchase (exe FUN_00cde4c0 with FUN_00cdd630): one greedy routine for a hero in an own town (009c4710), a
// hero at an external dwelling (004e6d30 case 5) and a threatened own town without a garrison hero (phase 6,
// CAIPurchaseCreaturesInTown 00428b40, money ignored). TownCreaturesReserveCoef (+0x280) has no reader in the exe.
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// Greedy purchase (FUN_00cde4c0): each round every offer with creatures is bought on a copy of the game (the whole
    /// affordable amount, FUN_00cdd630) and scored Δ = (V1 − V0) + M1 − M0, V = the buyer hero's estimate (FUN_004eb050)
    /// or, without a hero, the army value of the target, M = the resource value of the purse (0 when money is ignored);
    /// the best Δ &gt; 0 (strict, the lower offer on ties) is bought for real; repeat until nothing gains.
    /// Each trial and the real purchase first trade at the market for the whole stock (<see cref="BuyOffer"/>).
    /// GAP-detail: the stack offload / final arrangement (FUN_00cdcfd0, FUN_00cddfd0) are not ported.
    /// </summary>
    public void Purchase(Engine.Adventure g, AdventureAiStats st, int buyer, HeroState? hero, bool ignoreMoney)
    {
        int me = g.Current.Index;
        for (int round = 0; round < 16; round++)
        {
            long v0 = PurchaseValue(g, st, buyer, hero);
            double m0 = ignoreMoney ? 0.0 : ResourceValue(g, me, g.Current.Purse);
            double best = 0.0;
            (RecruitCmd Cmd, string Creature)? bestCmd = null;
            foreach (var (cmd, creature) in PurchaseOffers(g, buyer, hero))
            {
                // The trial writes no map object's state but the buyer's (a dwelling's stock): the other object states
                // are shared with g (StateCopy.OfSharingObjects).
                var sim = g.Simulation(StateCopy.OfSharingObjects(g.S, buyer));
                if (!BuyOffer(sim, cmd, creature, real: false)) continue;
                var sh = hero == null ? null : sim.S.Hero(hero.Id);
                double d = (double)PurchaseValue(sim, st, buyer, sh) - v0 + (ignoreMoney ? 0.0 : ResourceValue(sim, me, sim.Current.Purse)) - m0;
                if (d > best) { best = d; bestCmd = (cmd, creature); }
            }
            if (bestCmd is not { } bc || !BuyOffer(g, bc.Cmd, bc.Creature, real: true)) break;
        }
    }

    long PurchaseValue(Engine.Adventure g, AdventureAiStats st, int buyer, HeroState? hero)
    {
        if (hero != null) return HeroEstimate(g, st, hero);
        return g.S.Town(buyer) is { } t ? ArmyValue(g, st, t.Garrison, null) : 0;
    }

    /// <summary>
    /// The purchase of one offer (FUN_00cdd630): the whole available count, cut to what the purse affords; a dwelling
    /// with one creature buys it, with two the upgrade; with three (base and two upgrades) FUN_00cdbcc0 picks
    /// the upgrade the army has fewer than half as many of the other (c1 &gt; 0, c2 ≤ c1 / 2 → 1; c2 &gt; 0, c1 ≤ c2 / 2 → 2).
    /// GAP-detail: FUN_00cdbcc0's per-creature rules (and the 0x29 / 0x41 base rule) are not decoded; the first
    /// upgrade is taken otherwise.
    /// </summary>
    /// <summary>
    /// FUN_00cdd630 after the variant choice: total = unit cost × the whole stock; the market exchange for it
    /// (<see cref="MarketTrade"/>, result not checked); then the count is cut to what the purse affords and bought.
    /// </summary>
    static bool BuyOffer(Engine.Adventure g, RecruitCmd cmd, string creature, bool real)
    {
        var p = g.Current;
        if (!g.Core.Creatures.TryGetValue(creature, out var c)) return false;
        var unit = new Purse(c.Cost).R;
        var total = new int[7];
        for (int i = 0; i < 7; i++) total[i] = unchecked(unit[i] * cmd.Count);
        MarketTrade(g, p.Index, total);
        if (Count(g, p, creature, cmd.Count) is not (int k and > 0)) return false;
        var buy = cmd with { Count = k };
        return (real ? Send(g, buy) : g.Apply(buy)).Ok;
    }

    IEnumerable<(RecruitCmd Cmd, string Creature)> PurchaseOffers(Engine.Adventure g, int buyer, HeroState? hero)
    {
        var p = g.Current;
        var army = hero?.Army ?? g.S.Town(buyer)?.Garrison ?? Army.Empty();
        if (g.S.Town(buyer) is { } t)
        {
            for (int tier = 1; tier <= 7; tier++)
            {
                int n = t.Available[tier - 1];
                if (n <= 0) continue;
                var ids = new List<string>();
                for (int v = 0; v <= 2; v++) if (g.DwellingCreature(t, tier, v) is { } c && !ids.Contains(c)) ids.Add(c);
                int idx = ids.Count switch { 0 => -1, 1 => 0, 2 => 1, _ => UpgradeChoice(g, hero, army, ids[1], ids[2]) };
                if (idx < 0) continue;
                yield return (new RecruitCmd(t.Object, tier, n, idx, hero?.Id ?? -1) { Player = p.Index }, ids[idx]);
            }
        }
        else if (g.S.Objects.TryGetValue(buyer, out var os) && g.Map.Objects[buyer] is { Kind: ObjectKind.Dwelling } o)
        {
            for (int i = 0; i < o.Shared.DwellingCreatures.Count && i < os.Available.Length; i++)
                if (os.Available[i] > 0)
                    yield return (new RecruitCmd(buyer, i + 1, os.Available[i]) { Player = p.Index }, o.Shared.DwellingCreatures[i]);
        }
    }

    /// <summary>
    /// FUN_00cdbcc0's count rule (variants 1 / 2 of a creature with two upgrades): the counts are taken from the army of
    /// the buyer, or — a collector / supplier (hero vf 0x2bc 2 / 3) with a valid partner (vf 0x2c0) — the partner's army
    /// (0x00cdbd9c..0x00cdbdf2); c1 &gt; 0, c2 ≤ c1 / 2 → 1; c2 &gt; 0, c1 ≤ c2 / 2 → 2. GAP-details: the creature id
    /// 0x29 / 0x41 rule before it, the per-creature cases after it and the default random pick (rand(0..99) / 50, the
    /// world generator 008e7840) are not decoded: the first upgrade is taken.
    /// </summary>
    static int UpgradeChoice(Engine.Adventure g, HeroState? hero, Stack?[] army, string up1, string up2)
    {
        if (hero != null && RoleOf(hero) is HeroRole.Collector or HeroRole.Supplier && hero.AiPartner >= 0
            && g.S.Hero(hero.AiPartner) is { Alive: true } partner)
            army = partner.Army;
        int c1 = army.Live().Where(s => s.Creature == up1).Sum(s => s.Count), c2 = army.Live().Where(s => s.Creature == up2).Sum(s => s.Count);
        if (c1 > 0 && c2 <= c1 / 2) return 1;
        if (c2 > 0 && c1 <= c2 / 2) return 2;
        return 1;
    }

    /// <summary>
    /// The creature upgrades of a town stay (exe FUN_009c4130(town, army, hero), called by 009c4710 for the visiting hero
    /// and, when the exchange ran with a garrison hero, for that one): FUN_0045ba60 first rates every stack's upgrade
    /// variants with the purse of that moment — the town can upgrade it now (provider vf 0; our TownCanUpgrade): 0
    /// when the cost (vf 4) is affordable (009d0500 ≥ 1.0f, 00e0a7e4), else 2; a regrade (vf 8 / 0xc) 1 or 2; else 3.
    /// Then FUN_00cdeaf0 walks the stacks by stack value 004e9b90 (004eb340: merge sort 004eba00 / 004eb8a0, largest
    /// first, equal values in reverse slot order): variants 1 and 2 both rated 0 → <see cref="UpgradeChoice"/>
    /// (00cdbcc0); one of them → that one; the market trade 008e70d0 for the rated cost, then the upgrade command
    /// (00660680). After any upgrade the arrangement 00cddfd0. GAP-detail: a stack with no variant rated 0 goes to the
    /// per-creature regrade rule 00cdc8a0 (default: none) and its regrade command 00662890 — not ported (no regrades).
    /// </summary>
    void UpgradeInTown(Engine.Adventure g, AdventureAiStats st, HeroState h, TownState t)
    {
        if (!h.Alive || t.Owner != h.Owner || g.Player(h.Owner) is not { } p) return;
        var rated = new List<(int Slot, long Value, int[] Status, int[][] Cost, string[] Ups)>();
        for (int slot = 0; slot < h.Army.Length; slot++)
        {
            if (h.Army[slot] is not { Count: > 0 } s || !g.Core.Creatures.TryGetValue(s.Creature, out var cd) || cd.Upgrade) continue;
            int n = Math.Min(2, cd.Upgrades.Count);
            var status = new[] { 3, 3 };
            var cost = new int[2][];
            for (int i = 1; i <= n; i++)
            {
                if (!g.TownCanUpgrade(t, s.Creature, i)) continue;
                var (target, c) = g.UpgradeQuote(s.Creature, i, s.Count, false);
                if (target == null) continue;
                cost[i - 1] = new Purse(c).R;
                status[i - 1] = Affordable(p.Purse, new Purse(c)) >= 1.0f ? 0 : 2;
            }
            rated.Add((slot, StackValue(g, st, s, h), status, cost, cd.Upgrades.Take(2).ToArray()));
        }
        bool any = false;
        foreach (var r in rated.OrderByDescending(x => x.Value).ThenByDescending(x => x.Slot))
        {
            bool v1 = r.Status[0] == 0, v2 = r.Status[1] == 0;
            if (!v1 && !v2) continue;
            int pick = v1 && v2 ? UpgradeChoice(g, h, h.Army, r.Ups[0], r.Ups[1]) : v1 ? 1 : 2;
            if (!MarketTrade(g, h.Owner, r.Cost[pick - 1])) continue;
            if (Send(g, new UpgradeCreatureCmd(h.Id, t.Object, r.Slot, pick) { Player = h.Owner }).Ok) any = true;
        }
        if (any) Arrange(g, h, real: true);
    }

    static int? Count(Engine.Adventure g, PlayerState p, string creature, int available)
    {
        if (!g.Core.Creatures.TryGetValue(creature, out var c)) return null;
        float a = Affordable(p.Purse, new Purse(c.Cost));
        int k = a >= int.MaxValue ? available : (int)MathF.Floor(a);
        return Math.Min(available, k);
    }

    /// <summary>A private copy of the game to try a command on (see <see cref="StateCopy"/>): no scripts, no observers.</summary>
    static Engine.Adventure Simulation(Engine.Adventure g) => g.Simulation(StateCopy.Of(g.S));
}
