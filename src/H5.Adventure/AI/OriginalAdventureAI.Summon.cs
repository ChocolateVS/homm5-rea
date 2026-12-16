using H5.Core.Numerics;
using H5.Adventure.Engine;
using H5.Adventure.State;
using HeroState = H5.Adventure.State.HeroState;

namespace H5.Adventure.AI;

// The computer's Summon Creatures: the decision at the start of a search (exe 0086c010 with attempt −1 → 00869430) and
// the answer to the summon dialog (004e6d30 case 0x33 → 00cdf570).
public sealed partial class OriginalAdventureAI
{
    /// <summary>
    /// FUN_00869430 (from 0086c010 while the attempt counter +0x70 is below 0, before the first wave spread): a commander
    /// (vf 0x2bc = 1) held by nothing (vf 0x218 = CHero +0x1d4 null: no map garrison or sanctuary) that knows
    /// SPELL_SUMMON_CREATURES (vf 0xdc(0xea)) and may cast it (008652f0 case 0xea: the cast command's own checks — the
    /// book, the mana, the summon's move cost and a town 00ccf6e0); V0 = its army value (004eaaa0 with the hero); on a
    /// snapshot (world vf 0x98) 00cdf570(world, hero, town) runs, V1 = the army value after, the snapshot is restored;
    /// FISTP qword (truncating) of chop(V1 − V0), only its low dword tested &gt; 0 (0x0086960d..0x0086961a) → the cast
    /// command (00601790, queued by 0086fcb0), whose summon dialog the AI answers with 00cdf570 for real.
    /// </summary>
    void SummonStep(Engine.Adventure g, AdventureAiStats st, HeroState h, HeroRole role)
    {
        const string spell = Engine.Adventure.SpellSummonCreatures;
        if (role != HeroRole.Commander || !h.Alive || h.Garrisoned || h.InGarrison != null || h.InSanctuary != null) return;
        if (!g.BookSpells(h).Contains(spell) || h.Mana < g.AdventureSpellCost(h, spell) || h.MovePoints < g.SummonMoveCost(h)) return;
        if (g.PortalTown(h) is not { } town) return;
        long v0 = ArmyValue(g, st, h.Army, h);
        var sim = Simulation(g);
        if (sim.S.Hero(h.Id) is not { } sh || sim.S.Town(town.Object) is not { } stown) return;
        SummonFromTown(sim, st, sh, stown, real: false);
        float d = X87.AddExact(ArmyValue(sim, st, sh.Army, sh), -v0);
        if (unchecked((int)(long)d) <= 0) return;
        if (!Send(g, new CastAdventureSpellCmd(h.Id, spell) { Player = h.Owner }).Ok) return;
        // The cast posted the summon dialog (CSummonCreaturesDialogLogEntry 00866260: caster, town 00ccf6e0); a computer
        // player answers it in 004e6d30 case 0x33: 00cdf570(world, caster, town, world vf 0x138).
        if (g.PortalTown(h) is { } t) SummonFromTown(g, st, h, t, real: true);
    }

    /// <summary>
    /// FUN_00cdf570(world, caster, town; its last argument is never read): nothing when the town's garrison is blocked
    /// for the AI (town vf 0x114) or its garrison hero (vf 0x18(1)) has role mode 2 (vf 0x2d4). The town side is that
    /// hero's army or, without one, the garrison (vf 0x2c). V0 = the caster's army value (004eaaa0 with the hero); under
    /// the simulation flag (00866600 / 00866630, world vf 0x13c) on a snapshot (world vf 0x98): (a) the purchase 00cde4c0
    /// for the town side (buyer = the garrison hero or the town, money counted), then the summon merge 00cde140(…, 1)
    /// into the caster, D1 = chop(V1 − V0) (FILD qword, FSUB); restore; (b) the merge alone, D2 the same; restore.
    /// best = D2, or D1 when D1 &gt; D2 (strict); best ≤ 0.0 (00e0be18) → nothing; else the purchase when (a) won, then the
    /// merge, for real.
    /// </summary>
    public void SummonFromTown(Engine.Adventure g, AdventureAiStats st, HeroState h, TownState t, bool real)
    {
        if (!h.Alive || t.AiGarrisonBlocked) return;
        HeroState? Holder(Engine.Adventure w) => w.S.Heroes.Find(x => x.Alive && x.Garrisoned && x.InTown == t.Object);
        var gh = Holder(g);
        if (gh != null && gh.AiRoleMode == 2) return;
        long v0 = ArmyValue(g, st, h.Army, h);
        double Trial(bool buy)
        {
            var sim = Simulation(g);
            if (sim.S.Hero(h.Id) is not { } sh || sim.S.Town(t.Object) is not { } stown) return 0.0;
            var sgh = Holder(sim);
            if (buy) Purchase(sim, st, t.Object, sgh, false);
            GreedyMerge(sim, st, sh, sgh != null ? sgh : ArmySide.Of(stown), real: false, summonTown: t.Object);
            return X87.AddExact(ArmyValue(sim, st, sh.Army, sh), -v0);
        }
        double d1 = Trial(true), d2 = Trial(false);
        bool purchase = d1 > d2;
        double best = purchase ? d1 : d2;
        if (!(best > 0.0)) return;
        if (purchase)
        {
            Purchase(g, st, t.Object, gh, false);
            gh = Holder(g);
        }
        if (!h.Alive) return;
        GreedyMerge(g, st, h, gh != null ? gh : ArmySide.Of(t), real, summonTown: t.Object);
    }

    /// <summary>Test hook: <see cref="SummonFromTown"/> for real.</summary>
    public void SummonFromTownForTest(Engine.Adventure g, HeroState h, TownState t)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        SummonFromTown(g, _stats, h, t, real: true);
    }

    /// <summary>Test hook: <see cref="SummonStep"/> for a commander.</summary>
    public void SummonStepForTest(Engine.Adventure g, HeroState h)
    {
        _stats ??= AdventureAiStats.Load(g.Core);
        SummonStep(g, _stats, h, HeroRole.Commander);
    }
}
