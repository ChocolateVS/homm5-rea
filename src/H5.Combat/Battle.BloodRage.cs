using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// Blood Rage against the blow (docs/rules/AUDIT_COMBAT.md HERO_SKILL_DEMONIC_RAGE): the absorbed blow the hero perk extras
// and Deadly Strike are measured on, and the attack prediction's order of terms.
public sealed partial class Battle
{
    /// <summary>
    /// Arcane Armor's share of <paramref name="amount"/> without spending it (exe FUN_00a595b0): min(trunc(chop(f · amount)),
    /// the pool), f the effect's fraction.
    /// </summary>
    internal static int ArcaneArmorShare(Unit t, int amount) =>
        t.GetEffect("SPELL_CELESTIAL_SHIELD") is { } armor && armor.Value2 > 0 ? (int)Math.Min(armor.Value2, amount * armor.Value) : 0;

    /// <summary>
    /// The blow as the hero perk extras see it (exe FUN_00a5bbf0 with the clamp flag; inline in Cold Steel 00a5c000, Fire /
    /// Magma Shield 00a5bcf0 / 00a5bdd0 and 00a5beb0): 0 for a blow under 1; else the blow less Arcane Armor's share
    /// (00a595b0), less what Blood Rage would absorb of the rest (00a5b8b0), Last Stand's cap (00a59490: a stack of 2+
    /// whose health it reaches keeps 1), and at most the stack's health (vf 0x1dc). Nothing is spent.
    /// </summary>
    internal int PerkBasis(Unit t, int blow)
    {
        if (blow < 1) return 0;
        int x = blow - ArcaneArmorShare(t, blow);
        x -= BloodRageAbsorbed(t, x);
        int total = t.TotalHealth;
        if (x >= total && t.Count >= 2 && t.Kind == UnitKind.Creature && HeroOf(t).HasPerk(Sk.LastStand)) x = total - 1;
        return Math.Min(x, total);
    }

    /// <summary>
    /// One target's predicted damage (exe 00a63020, 00a634a1..00a6361a) from its share <paramref name="blow"/>: Cold Steel on
    /// the blow (00a5c000, prediction flag), Fiery Wrath on the blow plus that cold part (00a634fb: EDI = blow + cold before
    /// the 00a5ed90 call), both added; × <paramref name="shots"/> (a Ballista's shots, vf 0x1c0); then Arcane Armor's share
    /// and Blood Rage's absorption of that total are taken off (00a635e8..00a6361a).
    /// </summary>
    internal int PredictedTargetDamage(Unit a, Unit target, int blow, int shots, int flat = 0)
    {
        int cold = 0, fire = 0;
        if (blow > 0 && !target.IsObject)
        {
            var ah = HeroOf(a);
            if (ah.HasPerk(Sk.ColdSteel) && !a.IsWarMachine)
                cold = PerkElementalAmount(X87.Mul(PerkBasis(target, blow), 0.1f), target, "SPELL_ICE_BOLT", simulate: true);
            // Fiery Wrath needs a creature striker (00a5edd7: vf 0 == 1); Hellfire's roll is not part of the prediction.
            if ((ah.HasPerk(Sk.FieryWrath) || ah.HasPerk(Sk.BarbFieryWrath)) && !a.IsWarMachine)
                fire = PerkElementalAmount(X87.Mul(PerkBasis(target, blow + cold), 0.1f), target, "SPELL_FIREBALL", simulate: true);
        }
        // flat: Axe of Slaughter's per-target amount, added after the two perks (00a63540).
        int total = unchecked((blow + cold + fire + flat) * shots);
        if (total < 1) return 0;
        total -= ArcaneArmorShare(target, total);
        return total - BloodRageAbsorbed(target, total);
    }
}
