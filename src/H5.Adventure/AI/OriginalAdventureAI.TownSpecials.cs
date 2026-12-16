using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.AI;

// Two parts of the AI's town stay (exe FUN_009c4710 at 0x009c4901 / 0x009c490c, after the grail building 009c3080):
// the town's creature transformer (FUN_00cdef70) and the Academy Arcane Forge (FUN_00bc4e80).
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// FUN_00cdef70(world, town, hero, flag): the town's creature transformer (town vf 0x90 = CAdvMapTown +0x120,
    /// vtable 00e957e0) over its four modes 0 Haven training, 1 Inferno sacrifice for experience, 2 Dungeon sacrifice
    /// for growth, 3 Necropolis turn to undead. A mode is used when its vf 0 (00cceb70) holds: the town has the mode's
    /// ability (vf 4 = 00cceb20: 0, 9, 0x1c, 0x12, through the town's ability check vf 0x44) and, mode 0, the hero's
    /// vf 0x258 == 1, mode 1, a hero. The building argument is then −1 (town vf 0x44 of that same ability holds), so the
    /// flag's "build it first" branch (cost town vf 0x50, build vf 0x54 inside 00cdad20) is never reached.
    /// Per mode, repeat: V0 = the player value (004eb790(world, player, 0) = <see cref="PlayerValue"/>); for every army
    /// slot i (army vf 8 size) on a snapshot (world vf 0x94 → vf 0 / vf 8): FUN_00cdad20(…, mode, player, army, i, hero,
    /// −1, 1) — the transformer's quote vf 0xc (00cd36c0) must be 0 or 8 (no money), the market trade 008e70d0 for its
    /// cost, the transformer's execute vf 0x10 (00cd07f0) and the payment player vf 0xe0 — then V1; the largest
    /// V1 − V0 &gt; 0.0 (00e0be18, strict, the first slot on ties) runs for real (00cdad20 …, 0; it fails → the function
    /// returns at once); none gains → the next mode. Last, the hero's army is arranged (00cddfd0, <see cref="Arrange"/>).
    /// Ours runs the trial on a simulation and executes with the town commands (Train / SacrificeForExperience /
    /// SacrificeForGrowth / TransformCreature), whose quotes are the same 00cd36c0 checks.
    /// </summary>
    void TownCreatureTransforms(Engine.Adventure g, AdventureAiStats st, AdventureDifficulty diff, HeroState h, TownState t)
    {
        if (!h.Alive || g.Player(h.Owner) is null) return;
        int me = h.Owner;
        for (int mode = 0; mode < 4; mode++)
        {
            if (!TransformUsable(t, h, mode)) continue;
            while (true)
            {
                double v0 = PlayerValue(g, st, diff, me);
                int best = -1;
                double bestD = 0.0;
                for (int i = 0; i < h.Army.Length; i++)
                {
                    if (h.Army[i] is not { Count: > 0 }) continue;   // the quote's status 1: no trial
                    var sim = Simulation(g);
                    if (sim.S.Hero(h.Id) is not { } sh || sim.S.Town(t.Object) is not { } stn) continue;
                    if (!TransformStack(sim, stn, sh, mode, i)) continue;
                    double d = X87.AddExact(PlayerValue(sim, st, diff, me), -v0);   // 00cdf0f8: FILD qword, FSUB — chopped
                    if (bestD < d) { bestD = d; best = i; }
                }
                if (best == -1) break;
                if (!TransformStack(g, t, h, mode, best)) return;
            }
        }
        Arrange(g, h, real: true);
    }

    /// <summary>
    /// Transformer vf 0 (00cceb70): the mode's town ability (the quote's building test) and, mode 0, hero vf 0x258 == 1
    /// (taken as the quote's Knight test, HERO_CLASS_KNIGHT), mode 1 a hero.
    /// </summary>
    static bool TransformUsable(TownState t, HeroState h, int mode) => mode switch
    {
        0 => t.Type == "TOWN_HEAVEN" && t.Level(Engine.Adventure.TrainingGrounds) >= 1 && h.Class == "HERO_CLASS_KNIGHT",
        1 => t.Type == "TOWN_INFERNO" && t.Level(Engine.Adventure.SacrificialPit) >= 1,
        2 => t.Type == "TOWN_DUNGEON" && t.Level(Engine.Adventure.RitualPit) >= 1,
        _ => t.Type == "TOWN_NECROMANCY" && t.Level(Engine.Adventure.ShrineOfTheNetherworld) >= 1,
    };

    static TrainStatus QuoteStatus(Engine.Adventure g, TownState t, HeroState h, int mode, int slot) => mode switch
    {
        0 => g.TrainingQuote(t, h, slot).Status,
        1 => g.SacrificeQuote(t, h, slot, growth: false).Status,
        2 => g.SacrificeQuote(t, h, slot, growth: true).Status,
        _ => g.TransformQuote(t, h, slot).Status,
    };

    /// <summary>
    /// FUN_00cdad20 for one slot: the quote 0 or 8, the market trade (008e70d0) for the training cost (the other modes
    /// are free), then the command.
    /// </summary>
    static bool TransformStack(Engine.Adventure g, TownState t, HeroState h, int mode, int slot)
    {
        int me = h.Owner;
        int[] cost = new int[7];
        switch (mode)
        {
            case 0:
                var q = g.TrainingQuote(t, h, slot);
                if (q.Status is not (TrainStatus.Ok or TrainStatus.NoResources)) return false;
                cost = new Purse(q.Cost).R;
                break;
            default:
                if (QuoteStatus(g, t, h, mode, slot) is not (TrainStatus.Ok or TrainStatus.NoResources)) return false;
                break;
        }
        if (!MarketTrade(g, me, cost)) return false;
        AdvCommand c = mode switch
        {
            0 => new TrainCreatureCmd(t.Object, h.Id, slot),
            1 => new SacrificeForExperienceCmd(t.Object, h.Id, slot),
            2 => new SacrificeForGrowthCmd(t.Object, h.Id, slot),
            _ => new TransformCreatureCmd(t.Object, h.Id, slot),
        };
        return Send(g, c with { Player = me }).Ok;
    }

    /// <summary>
    /// FUN_00bc4e80(world, town, hero, flag): the Arcane Forge. Without the flag the town must have ability 0x16 (Academy
    /// TB_SPECIAL_2, town vf 0x44); the hero needs Artificer (vf 0x174(0x11) &gt; 0). The army's slots in the order of
    /// 004eb340 (stack value 004e9b90 descending, equal values in reverse slot order), each live (006cbbf0) Academy
    /// stack (004ba910 == 5): V0 = its stack value + the purse value (004ea050); on a snapshot (world vf 0x98 → vf 0 /
    /// vf 8): the forge is bought when missing (00bc3ff0: town vf 0x50(0x16) cost, trade 008e70d0, build vf 0x54(0x16),
    /// payment vf 0xe0; it fails → the whole function ends); then once (the outer loop's bound is 1) for each effect
    /// 2..10 (00acb3a0 = 11 effects; 0 and 1 are skipped) on a second snapshot 00bc40b0 on a fresh artifact: the effect
    /// may be added (00c0a700), the market trade for its price (00c0a450: table price × (effects + 1), halved (c + 1) / 2
    /// with Artificer mastery &gt; 3), 00c0a700 again, the effect added (00c0a8f0) and the artifact copied onto the
    /// stack (004bcb50) — V1 = the stack's value + the purse value; the largest V1 − V0 &gt; 0.0 (strict, the first on
    /// ties) is recorded. The snapshot is restored (the forge purchase too); a recorded effect is then made for real by
    /// 00bc40b0(world, slot, world vf 0x138) on a new artifact: the trade, the effect, the copy onto the stack — no
    /// payment and no command (00b60320's branch only builds the artifact's name, c0ae80, and frees it).
    /// The real artifact's shell (+0x1c, <see cref="MicroArtifact.Shell"/>) = {1, 3, 4, 2}[(stack +0x1c creature (types.xml
    /// CreatureType) + stack +0x20 count + order index) &amp; 3] (0x00bc5039..0x00bc5059, table [ESP+0x78], 0x00bc5209).
    /// x87: V0 is FILD → FSTP double (exact); each trial's V1 − V0 is FILD qword − double, chopped to 24 bits by the FSUB
    /// (0x00bc514e..0x00bc5152), and compared (strict, FCOM / TEST AH 0x41) with the best so far, stored as that float.
    /// </summary>
    void ForgeMicroArtifacts(Engine.Adventure g, AdventureAiStats st, HeroState h, TownState t, bool flag)
    {
        if (!h.Alive || g.Player(h.Owner) is not { } p) return;
        if (!flag && !TownHasForge(t)) return;
        if (Engine.Adventure.ArtificerMastery(h) <= 0) return;
        int me = h.Owner;
        var order = Enumerable.Range(0, h.Army.Length).Where(i => h.Army[i] is { Count: > 0 })
            .Select(i => (Slot: i, Value: StackValue(g, st, h.Army[i]!, h)))
            .OrderByDescending(x => x.Value).ThenByDescending(x => x.Slot).Select(x => x.Slot).ToList();
        for (int i = 0; i < order.Count; i++)
        {
            int slot = order[i];
            if (h.Army[slot] is not { Count: > 0 } s || !g.CanCarryMicroArtifact(s.Creature)) continue;
            double v0 = (double)(StackValue(g, st, s, h) + ResourceValue(g, me, p.Purse));
            int shell = ForgeShells[((g.Core.Creatures.TryGetValue(s.Creature, out var cd) ? cd.Number : -1) + s.Count + i) & 3];
            var sim = Simulation(g);
            if (sim.S.Hero(h.Id) is not { } sh || sim.S.Town(t.Object) is not { } stn) return;
            if (!BuyForge(sim, stn, me)) return;
            var best = MicroEffect.None;
            double bestD = 0.0;
            for (int e = 2; e < 11; e++)
            {
                var sim2 = Simulation(sim);
                if (sim2.S.Hero(h.Id) is not { } h2) continue;
                if (!ForgeEffect(sim2, h2, new MicroArtifact(), (MicroEffect)e, slot)) continue;
                double d = X87.AddExact(StackValue(sim2, st, h2.Army[slot]!, h2) + ResourceValue(sim2, me, sim2.Player(me)!.Purse), -v0);
                if (bestD < d) { bestD = d; best = (MicroEffect)e; }
            }
            if (best == MicroEffect.None) continue;
            // The recording call on the snapshot (00bc51c2) starts from the trial's state, so it records exactly `best`.
            ForgeEffect(g, h, new MicroArtifact { Shell = shell }, best, slot);
        }
    }

    /// <summary>The shell table of FUN_00bc4e80 ([ESP+0x78..0x84]).</summary>
    static readonly int[] ForgeShells = { 1, 3, 4, 2 };

    static bool TownHasForge(TownState t) =>
        t.Type == "TOWN_ACADEMY" && t.Level(Engine.Adventure.ArcaneForgeBuilding) >= 1;

    /// <summary>FUN_00bc3ff0: the forge (ability 0x16) or its purchase: trade for its cost, build.</summary>
    static bool BuyForge(Engine.Adventure g, TownState t, int me)
    {
        if (TownHasForge(t)) return true;
        if (t.Type != "TOWN_ACADEMY") return false;
        if (!MarketTrade(g, me, NextLevelCost(g, t, Engine.Adventure.ArcaneForgeBuilding))) return false;
        return g.Apply(new BuildCmd(t.Object, Engine.Adventure.ArcaneForgeBuilding) { Player = me }).Ok;
    }

    /// <summary>FUN_00bc40b0: add effect <paramref name="e"/> to <paramref name="a"/> (trade for its price first) and put a copy on the stack.</summary>
    static bool ForgeEffect(Engine.Adventure g, HeroState h, MicroArtifact a, MicroEffect e, int slot)
    {
        int mastery = Engine.Adventure.ArtificerMastery(h);
        if (!Engine.Adventure.CanAddMicroEffect(a, e, mastery)) return false;
        var c = Purse.Scale(g.Db.MicroArtifactEffectCost(e), a.Effects.Count + 1);
        if (mastery > 3)
            c = new Resources((c.Wood + 1) / 2, (c.Ore + 1) / 2, (c.Mercury + 1) / 2, (c.Crystal + 1) / 2, (c.Sulfur + 1) / 2,
                (c.Gem + 1) / 2, (c.Gold + 1) / 2);
        if (!MarketTrade(g, h.Owner, new Purse(c).R)) return false;
        if (!Engine.Adventure.CanAddMicroEffect(a, e, mastery)) return false;
        if (!g.AddMicroEffect(a, e, h)) return false;
        if (h.Army[slot] is not { } s) return false;
        s.Artifact = a.Clone();
        return true;
    }

    /// <summary>Test hook: <see cref="TownCreatureTransforms"/>.</summary>
    public void TownCreatureTransformsForTest(Engine.Adventure g, HeroState h, TownState t)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        TownCreatureTransforms(g, _stats, _stats.Difficulty[Math.Clamp(g.S.Difficulty, 0, 3)], h, t);
    }

    /// <summary>Test hook: <see cref="ForgeMicroArtifacts"/>.</summary>
    public void ForgeMicroArtifactsForTest(Engine.Adventure g, HeroState h, TownState t, bool flag)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        ForgeMicroArtifacts(g, _stats, h, t, flag);
    }
}
