using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Combat;

// The charge and rune terms of the combat AI's stack bonus FUN_00bfb4b0 (src/H5.Combat/AI/CombatValue.cs ExeBonus); queries only.
public sealed partial class Battle
{
    /// <summary>
    /// The abilities whose use spends the creature's first charge counter (creature interface +0x20, read by vf 0x2c, written
    /// by vf 0x30 = 008ae0d0; set at the unit set-up 008aaec0 from record +0x78 SpellPoints1 = FUN_004bab70). The counter is
    /// spent by Explosion (00987602), Call Storm (00988279), Random Caster / Bless (00987cb1), Luck Gambler (00985705), Repair
    /// (009873b7), Invisibility (0097c320 case 0x13d), Storm Bolt (00988083), Flamestrike (009880e4), Resurrect Allies
    /// (0097f610 case 0x9d), Pack Dive (009882e0), Seduce (00985b4e), Balor summoning (00861d30), Ammo Steal (009865a0),
    /// Rebirth (00a58bb0), Howl (00a5cbc0; the Howl copy starts with vf 0x30(0)), Rage of the Forest (00985a42) and Treeant
    /// Union (00986377) — docs/rules/AUDIT_COMBAT.md. The engine records those uses per ability in
    /// <see cref="Unit.AbilityUses"/>; in both data sets no creature has two of them, so record value − uses is the counter.
    /// </summary>
    static readonly string[] ChargeAbilities =
    {
        Ab.Explosion, Ab.CallStorm, Ab.RandomCaster, Ab.RandomCasterBless, Ab.LuckGambler, Ab.Repair, Ab.Invisibility,
        Ab.StormBolt, Ab.Flamestrike, Ab.ResurrectAllies, Ab.PackDive, "ABILITY_SEDUCE", Ab.BalorSummoning, Ab.AmmoSteal,
        Ab.Rebirth, Ab.Howl, Ab.RageOfForest, Ab.TreeantUnion,
    };

    /// <summary>
    /// The creature's two charge counters as FUN_00bfb4b0 reads them through the creature interface (unit vf 0x6c; null for
    /// war machines and heroes): (record SpellPoints1, charges left vf 0x2c = +0x20) and (record SpellPoints2, gating charge
    /// left vf 0x34 = +0x24, spent by the Gating cast 00861840 vf 0x38(c − 1); a gated-in stack starts at 0, 00861b15).
    /// </summary>
    internal (int Max1, int Left1, int Max2, int Left2) AiCharges(Unit u)
    {
        if (u.Kind != UnitKind.Creature || Db.Creatures.GetValueOrDefault(u.CreatureId) is not { } c) return (0, 0, 0, 0);
        int used = 0;
        foreach (var a in ChargeAbilities) used += u.AbilityUses.GetValueOrDefault(a);
        int used2 = u.AbilityUses.GetValueOrDefault(Ab.Gating);
        return (c.SpellPoints1, Math.Max(0, c.SpellPoints1 - used), c.SpellPoints2, Math.Max(0, c.SpellPoints2 - used2));
    }

    /// <summary>
    /// FUN_00bfb3d0(unit), the rune share: over the unit's spell list (vf 0x248 = 00a73a50: the creature's own list, an empty
    /// one under Phantom, effect 0x28) the runes (FUN_00a345b0: spell record +0x88 = 5) each add 3 to the total and, by their
    /// state FUN_0041a040, 3 (state 0), 1 (states 1 and 2) or 0 (state 3); share = sum / total (x87: chopped), 0 without runes. The runes
    /// in a creature's list are its hero's (FUN_0041a250 from the set-up FUN_00c54f50: a creature of town 9, Fortress, gets
    /// every rune of the hero's book, hero vf 0xcc), so this is 0 for every other stack. See <see cref="AiRuneState"/>.
    /// </summary>
    internal float AiRuneShare(Unit u)
    {
        if (u.Kind != UnitKind.Creature || u.IsClone || u.Town != Towns.Fortress) return 0f;
        var h = HeroOf(u);
        if (!h.Present) return 0f;
        int total = 0, sum = 0;
        foreach (var id in h.Spells)
        {
            if (Db.Spell(id) is not { School: "MAGIC_SCHOOL_RUNIC" } sp) continue;
            total += 3;
            sum += AiRuneState(h, u, sp) switch { 0 => 3, 1 or 2 => 1, _ => 0 };
        }
        return total > 0 ? X87.Div(sum, total) : 0f;   // 00bfb472: FILD sum, FIDIV total, FSTP float (chopped)
    }

    /// <summary>
    /// FUN_0041a040(rune, unit): 3 when the unit's rune record refuses it (FUN_00989190) with no use left, 2 when it refuses it
    /// with uses left (the stack's one rune this turn is spent); else 3 when the unit cannot pay for it (creature vf 0x220 =
    /// FUN_00a6bb10: the rune's cost FUN_00419ad0(hero, 0), without the Fine Rune roll, against the army's resources); else 2
    /// when the rune's handler (registry 00f28ce4, vf 0xc(unit, 1)) refuses the stack; else 1 for a Strong Rune
    /// re-activation (record firsts +8 &lt; 1 and re-activations +0xc &gt; 0) and 0 for a first activation. The record's uses
    /// are the engine's per-stack rune count (<see cref="RuneUsedUp"/>, <see cref="RuneUsedThisTurn"/>); the handler is read as
    /// the engine's target check of the hero's cast (ValidateSpellTarget, Rune of Berserking's casualties).
    /// </summary>
    internal int AiRuneState(HeroState h, Unit u, SpellDef sp)
    {
        if (RuneUsedUp(h, sp, u.Id)) return 3;
        if (RuneUsedThisTurn(u.Id)) return 2;
        if (h.Resources != null && !CanPay(h.Resources, RuneCost(h, sp, u.Id, fineRune: false))) return 3;
        if (ValidateSpellTarget(Actor.Hero(h.Side), h.Side, sp, HeroMastery(h, sp), u.Id, null) != null
            || sp.Id == "SPELL_RUNE_OF_BERSERKING" && u.Count >= u.InitialCount) return 2;
        return h.AbilityUses.ContainsKey($"{sp.Id}:{u.Id}") ? 1 : 0;
    }

    /// <summary>Effect 0x41 on the combat hero: its Counterspell is armed (the hero link the engine keeps for it).</summary>
    internal bool AiCounterspellArmed(HeroState h) => h.Links.ContainsKey(LinkCounterspell);

    /// <summary>
    /// The [5] multiplier's sum: hero unit vf 0x244(an empty spell info, 0) = FUN_00a6a7e0, the hero's cast power for no
    /// particular spell (ours <see cref="HeroSpellPower"/> with a spell of no id and no school), plus hero vf 0x40 =
    /// FUN_00bc0730: the adventure hero's Knowledge (+0x10 vf 0x1c) + the in-combat Knowledge change (+0x50) — ours the
    /// combat hero's Knowledge. GAP-detail: FUN_00a6a7e0's Defile Magic factor (effect 0x146 with +0x28 = 2, RPGStats
    /// +0x51c) is not applied (ours halves the power of the one cast instead).
    /// </summary>
    internal int AiHeroPowerAndKnowledge(HeroState h) => (int)HeroSpellPower(h, NoSpell) + h.Knowledge;

    static readonly SpellDef NoSpell = new();

    /// <summary>
    /// FUN_00a5b780(unit, &amp;ratio, &amp;addend), the Blood Rage health term of the combat value (00bfbcf3..00bfbd56): for a
    /// creature (unit vf 0x70) whose army has a hero and whose rage points (vf 0x2d0) are at least 1, addend = max health
    /// (vf 0x1a8) · count (vf 0x1d8) · RP / HealthToRageTransferCoef (RPGStats +0x4cc; 32-bit, signed division) and ratio =
    /// clamp(DamageAbsorbtionPerHeroSkill[the hero's Blood Rage mastery, vf 0x174(0xac)], 0, 100) · 0.01 (+0x4c0; read
    /// whether or not the hero has the skill). The caller adds max(addend, chop(hp / (1 − ratio))) when ratio ≤ 0.99, else
    /// the addend (the exe takes the larger, so even a 0 % level doubles the health).
    /// </summary>
    internal (int Addend, float Ratio) AiBloodRageHealth(Unit u)
    {
        if (u.Kind != UnitKind.Creature || u.RagePoints < 1) return (0, 0f);
        var h = HeroOf(u);
        if (!h.Present) return (0, 0f);
        int coef = (int)Stats.Get("combat/Creatures/Stronghold/DemonRage/HealthToRageTransferCoef", 2500);
        int addend = unchecked(MaxHealthOf(u) * u.Count * u.RagePoints) / Math.Max(1, coef);
        int pct = Math.Clamp(BloodRageAbsorbPercent((int)h.SkillLevel(Sk.BloodRage)), 0, 100);
        return (addend, pct * 0.01f);
    }
}
