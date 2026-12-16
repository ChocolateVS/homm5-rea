using System.Xml.Linq;
using H5.Core.Xdb;

namespace H5.Core.Data;

/// <summary>
/// Maps/DuelPresets/dpcoeff.xdb (NDb::SDuelPresetCoefficients, 0x60 bytes): +0x44 MaxPrice, +0x48 HeroLevel,
/// +0x4c ArmyCostDivider, +0x50 WeeklyMultiplier, +0x54 ArtifactCostDivider, +0x58 SpellsMultiplier, +0x5c SkillMultiplier.
/// The preset price (009ab5e0) reads ArmyCostDivider, ArtifactCostDivider and SpellsMultiplier only.
/// </summary>
public sealed record DuelPresetCoefficients(int MaxPrice, int HeroLevel, int ArmyCostDivider, int WeeklyMultiplier,
    int ArtifactCostDivider, int SpellsMultiplier, int SkillMultiplier)
{
    public const string File = "Maps/DuelPresets/dpcoeff.xdb";

    public static DuelPresetCoefficients? Load(XdbLoader x)
    {
        if (!x.FileSystem.Exists(File)) return null;
        var r = x.Load(File).Root;
        return new DuelPresetCoefficients(r.Int("MaxPrice"), r.Int("HeroLevel"), r.Int("ArmyCostDivider"), r.Int("WeeklyMultiplier"),
            r.Int("ArtifactCostDivider"), r.Int("SpellsMultiplier"), r.Int("SkillMultiplier"));
    }
}

/// <summary>
/// The duel preset price and the custom-presets price filter of H5_Game.exe (MPDMWait ComboBoxPanel, see
/// docs/rules/AUDIT_UI.md "Custom presets price combo").
/// <para>The preset record (ctor 00731d60, filled from the AdvMapHero by 009ab2c0): +0x00 Shared (hero +0x7c),
/// +0x08 Experience (+0x88), +0x0c armySlots (+0x8c; 0xc-byte stacks, count at +8), +0x18 artifactIDs (+0x98),
/// +0x24 the AdvMapHero's own Editable (+0xb0, copied as is): +0x40 Offence, +0x44 Defence, +0x48 Spellpower,
/// +0x4c Knowledge, +0x50 skills (0xc-byte entries: +4 Mastery, +8 SkillID), +0x5c perkIDs, +0x68 spellIDs,
/// +0x74 Ballista, +0x75 FirstAidTent, +0x76 AmmoCart; +0x88 OverrideMask (+0x114), +0x8c PrimarySkillMastery (+0x118).
/// The record has no copy of the AdvMapHero's own PresetPrice, so the price never reads it.</para>
/// </summary>
public static class DuelPresetPrice
{
    /// <summary>
    /// 009ab5e0: 0 without coefficients (009ab9e0 null); else
    /// war machines 00b5dd70 (Ballista → SWarMachine 1, FirstAidTent → 3, AmmoCart → 4: each owned one's PresetPrice +0xd8)
    /// + army 00b5e850 (per stack: creature PresetPrice +0xcc × count, or when 0 Power +0x84 (clamped ≥ 1 on load)
    /// × count / ArmyCostDivider, IDIV per stack)
    /// + artifacts 00b5de00 (each entry: PresetPrice +0x68, or when 0 CostOfGold +0x34 (clamped ≥ 0 on load) / ArtifactCostDivider)
    /// + spells (each non-empty entry with a record: PresetPrice +0xe8, or when 0 Level +0x84 × SpellsMultiplier 00b5e010).
    /// </summary>
    public static int Cost(GameDatabase db, DuelPreset preset)
    {
        if (db.DuelPresetCoefficients is not { } k) return 0;
        var h = preset.Hero;
        int MachinePrice(string id) => db.WarMachines.TryGetValue(id, out var m) ? m.PresetPrice : 0;
        int cost = 0;
        if (h.Ballista) cost += MachinePrice("WAR_MACHINE_BALLISTA");
        if (h.FirstAidTent) cost += MachinePrice("WAR_MACHINE_FIRST_AID_TENT");
        if (h.AmmoCart) cost += MachinePrice("WAR_MACHINE_AMMO_CART");
        foreach (var s in h.Army)
        {
            if (!db.Creatures.TryGetValue(s.Creature, out var c)) continue;
            cost += c.PresetPrice != 0 ? c.PresetPrice * s.Count : Math.Max(1, c.Power) * s.Count / k.ArmyCostDivider;
        }
        foreach (var a in h.Artifacts)
        {
            if (!db.Artifacts.TryGetValue(a, out var d)) continue;
            cost += d.PresetPrice != 0 ? d.PresetPrice : Math.Max(0, d.CostOfGold) / k.ArtifactCostDivider;
        }
        foreach (var sp in h.Spells)
        {
            if (db.Spell(sp) is not { } d || d.Index == 0) continue;
            cost += d.PresetPrice != 0 ? d.PresetPrice : d.Level * k.SpellsMultiplier;
        }
        return cost;
    }

    /// <summary>
    /// The traced part of the preset check 009ab440 (custom lists only): Offence + Defence + Spellpower + Knowledge &lt; 20
    /// ("Too many Attributes"), and the Editable skills' mastery sum plus the non-empty perks &lt; 19 ("Too many skills").
    /// Not ported (GAP): the hero check 00b5e020 on the 004a6740 object (+0xfc ≠ 0x39 / 0x51), the spell check 00b5e0d0
    /// (school skill mastery ≥ level − 2) and the skill / perk tree check 00b5e3c0. These only reject more presets.
    /// </summary>
    public static bool PassesTracedChecks(DuelPreset preset)
    {
        var h = preset.Hero;
        if (h.Attack + h.Defence + h.SpellPower + h.Knowledge >= 20) return false;
        int skills = preset.EditableSkills.Sum(s => (int)s.Mastery)
            + h.Perks.Count(p => p.Length > 0 && p != "HERO_SKILL_NONE");
        return skills < 19;
    }

    /// <summary>
    /// 007c56e0(custom = (min, max) ≠ (0, 0), min, max): (0, 0) keeps every preset; else a preset is kept when
    /// min ≤ cost ≤ max (max &lt; 0: no upper bound) and it passes the preset check. Returns the kept presets' indices
    /// (<see cref="DuelPreset.Index"/>) in list order.
    /// </summary>
    public static List<int> Filter(GameDatabase db, int min, int max)
    {
        bool custom = min != 0 || max != 0;
        var kept = new List<int>();
        foreach (var p in db.DuelPresets)
        {
            if (custom)
            {
                int cost = Cost(db, p);
                if (cost < min || (max >= 0 && cost > max) || !PassesTracedChecks(p)) continue;
            }
            kept.Add(p.Index);
        }
        return kept;
    }
}
