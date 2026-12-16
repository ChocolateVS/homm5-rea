using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.State;

namespace H5.Adventure.AI;

// The AI's artifact purchases from an artifact merchant (exe FUN_00bc45a0 with the trial / purchase FUN_00bc4200): a
// town's merchant during the town stay (FUN_009c4710 → 009c3130) and the map's Artifact Merchant wagon after a visit
// (004e6d30 case 0x19, followed by FUN_00bc4a80(world, hero, 0)).
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// FUN_00bc45a0(world, hero, market, town): rounds until nothing is worth buying. A round's base is the player's
    /// resource value (004ea050 over the purse, player vf 0xd8) + the hero's estimate (004eb050), a 64-bit sum taken as
    /// a double; every stock entry holding an artifact (00ca6a50, hero vf 0x80) is tried on the world's state saver
    /// (world vf 0x98: vf 0 save … vf 8 restore — here a copy of the state) with the trial purchase
    /// <see cref="BuyArtifact"/>; a trial that succeeds is worth (resources + estimate) − base, and the strictly best
    /// one above 0.0 (DAT_00e0be18, the first on ties) is then bought for real; none → the end.
    /// </summary>
    public void BuyArtifacts(Engine.Adventure g, AdventureAiStats st, HeroState h, int market)
    {
        int me = h.Owner;
        for (int round = 0; round < Engine.Adventure.MerchantSlots + 1 && h.Alive; round++)
        {
            if (g.Player(me) is not { } p) return;
            double baseV = (double)unchecked(ResourceValue(g, me, p.Purse) + HeroEstimate(g, st, h));
            int best = -1;
            double bestGain = 0.0;
            var stock = g.MerchantStock(market);
            for (int i = 0; i < stock.Count; i++)
            {
                if (stock[i] == null) continue;
                var sim = Simulation(g);
                if (sim.S.Hero(h.Id) is not { } sh || !BuyArtifact(sim, st, sh, market, i)) continue;
                double gain = X87.AddExact(unchecked(ResourceValue(sim, me, sim.Player(me)!.Purse) + HeroEstimate(sim, st, sh)), -baseV);   // 00bc4705: FILD qword, FSUB — chopped
                if (gain > bestGain) { bestGain = gain; best = i; }
            }
            if (best == -1) return;
            if (!BuyArtifact(g, st, h, market, best)) return;
        }
    }

    /// <summary>
    /// FUN_00bc4200(world, hero, market, entry, town, simulated): the gold price (market vf 4 → 00ca6410 / 00bce000) is
    /// fitted with the AI market exchange (008e70d0, <see cref="MarketTrade"/>), failing → false; then, among the paper-doll
    /// positions of the artifact's slot type (00ca63f0 == 00b4b5d0(d)), the first empty one, else the worn artifact of
    /// the least value (004ea2f0, strict &lt;, the first on ties) is taken off into the bag (hero vf 0x90, vf 0x88 = the
    /// bag's 00ca8360); the purchase is
    /// CBuyBlackMarketArtifactCmd (006bb490 → vtable 00e0e270, executed at once by 00b0f550), with the town for a town's
    /// merchant (the Trade Guild bonus). True.
    /// </summary>
    bool BuyArtifact(Engine.Adventure g, AdventureAiStats st, HeroState h, int market, int slot)
    {
        if (g.MerchantStock(market).ElementAtOrDefault(slot) is not { } art) return false;
        int me = h.Owner;
        var cost = new int[7];
        cost[Purse.Gold] = g.MerchantPrice(art);
        if (!MarketTrade(g, me, cost)) return false;
        int type = g.ArtifactSlotType(art), pos = -1;
        long worst = 0;
        for (int d = 0; d < 10; d++)
        {
            if (Engine.Adventure.DollSlotTypes[d] != type) continue;
            if (g.DollAt(h, d) is not { } worn) { pos = d; break; }
            long v = ArtifactItemValue(g, st, worn);
            if (pos == -1 || v < worst) { worst = v; pos = d; }
        }
        if (pos >= 0 && g.DollAt(h, pos) is { } off)
            Send(g, new MoveArtifactCmd(h.Id, off, FromBackpack: false, h.Id, ToBackpack: true) { Player = me });
        // The exe's debug log line ("AI buys artifact %s for %s from black market.", not a simulation) is not kept.
        Send(g, new BuyMerchantArtifactCmd(h.Id, market, slot) { Player = me });
        return true;
    }
}
