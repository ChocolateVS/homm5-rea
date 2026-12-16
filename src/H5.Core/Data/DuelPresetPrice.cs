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
    /// The preset check 009ab440 (custom lists only); null = valid, else the reason in the exe's log wording (its log
    /// argument; the exe names skills by their text where this gives the ID). In order:
    /// <list type="number">
    /// <item>00b5e020 on the record's shared hero (004a6740 resolves +0x00 Shared to its SAdvMapHeroShared): the object
    /// is valid (+0x07 bit 0x80 clear: the engine's "invalid object" bit, tested the same way at some 1400 other sites;
    /// a loaded shared hero never has it, so here: the shared resolves) and its Specialization (+0xfc) is neither
    /// HERO_SPEC_TIME_SHIFT (0x39) nor HERO_SPEC_AVATAR_OF_DEATH (0x51).</item>
    /// <item>Offence + Defence + Spellpower + Knowledge &lt; 20 ("Too many Attributes").</item>
    /// <item>The Editable skills' mastery sum + the non-empty perks &lt; 19 ("Too many skills").</item>
    /// <item>00b5e0d0(spells, skills, perks, Class (shared +0xf8), PrimarySkillMastery): see <see cref="SpellsInvalid"/>.</item>
    /// <item>00b5e3c0(perks, skills, Class, PrimarySkillMastery): see <see cref="SkillTreeInvalid"/>.</item>
    /// </list>
    /// </summary>
    public static string? Invalid(GameDatabase db, DuelPreset preset)
    {
        var h = preset.Hero;
        if (h.Shared is not { } shared) return "No shared hero.";
        if (shared.Specialization is "HERO_SPEC_TIME_SHIFT" or "HERO_SPEC_AVATAR_OF_DEATH")
            return $"Specialization {shared.Specialization} (00b5e020).";
        int attributes = h.Attack + h.Defence + h.SpellPower + h.Knowledge;
        if (attributes >= 20) return $"Too many Attributes: {attributes} ( 19 max).";
        int skills = preset.EditableSkills.Sum(s => (int)s.Mastery)
            + preset.EditablePerks.Count(p => p != "HERO_SKILL_NONE");
        if (skills >= 19) return $"Too many skills: {skills} ( 18 max).";
        return SpellsInvalid(db, preset) ?? SkillTreeInvalid(db, preset);
    }

    public static bool IsValid(GameDatabase db, DuelPreset preset) => Invalid(db, preset) == null;

    /// <summary>00875550: the class's primary skill (HERO_CLASS_* 1..8 → skill enum 0xd, 0x10, 0x11, 0xe, 0xf, 0x12,
    /// 0x97, 0xac), else HERO_SKILL_NONE (0).</summary>
    public static string ClassPrimarySkill(string heroClass) => heroClass switch
    {
        "HERO_CLASS_KNIGHT" => "HERO_SKILL_TRAINING",
        "HERO_CLASS_RANGER" => "HERO_SKILL_AVENGER",
        "HERO_CLASS_WIZARD" => "HERO_SKILL_ARTIFICIER",
        "HERO_CLASS_DEMON_LORD" => "HERO_SKILL_GATING",
        "HERO_CLASS_NECROMANCER" => "HERO_SKILL_NECROMANCY",
        "HERO_CLASS_WARLOCK" => "HERO_SKILL_INVOCATION",
        "HERO_CLASS_RUNEMAGE" => "HERO_SKILL_RUNELORE",
        "HERO_CLASS_BARBARIAN" => "HERO_SKILL_DEMONIC_RAGE",
        _ => "HERO_SKILL_NONE",
    };

    /// <summary>00b5e0d0's school skill (switch on the spell's MagicSchool +0x88): DESTRUCTIVE / DARK / LIGHT / SUMMONING
    /// (0..3) → skill 9..12, RUNIC (5) → 0x97 RUNELORE, WARCRIES (6) → 0xac (the enum's HERO_SKILL_DEMONIC_RAGE, as the
    /// exe has it), else HERO_SKILL_NONE (0).</summary>
    public static string SchoolSkill(string school) => school switch
    {
        "MAGIC_SCHOOL_DESTRUCTIVE" => "HERO_SKILL_DESTRUCTIVE_MAGIC",
        "MAGIC_SCHOOL_DARK" => "HERO_SKILL_DARK_MAGIC",
        "MAGIC_SCHOOL_LIGHT" => "HERO_SKILL_LIGHT_MAGIC",
        "MAGIC_SCHOOL_SUMMONING" => "HERO_SKILL_SUMMONING_MAGIC",
        "MAGIC_SCHOOL_RUNIC" => "HERO_SKILL_RUNELORE",
        "MAGIC_SCHOOL_WARCRIES" => "HERO_SKILL_DEMONIC_RAGE",
        _ => "HERO_SKILL_NONE",
    };

    static string SkillId(string id) => id.Length == 0 ? "HERO_SKILL_NONE" : id;

    /// <summary>
    /// 00b5e0d0: each non-empty spell (+0x68; 008496a0 → its SSpell): PresetPrice (+0xe8) &lt; 0 → "Invalid spell".
    /// Level (+0x84) &lt; 3 passes; else it passes when the perks hold 0x29 HERO_SKILL_WISDOM and the level is 3, or an
    /// Editable skill entry is the school skill (<see cref="SchoolSkill"/>) with mastery ≥ level − 2, or the class's
    /// primary skill (<see cref="ClassPrimarySkill"/>) is the school skill and PrimarySkillMastery ≥ level − 2.
    /// (A spell ID without a record is skipped here; the exe would read a record for it.)
    /// </summary>
    public static string? SpellsInvalid(GameDatabase db, DuelPreset preset)
    {
        var h = preset.Hero;
        string cls = h.Shared?.Class ?? "";
        foreach (var id in h.Spells)
        {
            if (db.Spell(id) is not { } sp || sp.Index == 0) continue;
            if (sp.PresetPrice < 0) return $"Invalid spell: {id}.";
            int level = sp.Level;
            if (level < 3) continue;
            if (level == 3 && preset.EditablePerks.Contains("HERO_SKILL_WISDOM")) continue;
            string school = SchoolSkill(sp.School);
            bool found = preset.EditableSkills.Any(s => SkillId(s.SkillId) == school && (int)s.Mastery >= level - 2);
            if (found || (ClassPrimarySkill(cls) == school && (int)preset.PrimarySkillMastery >= level - 2)) continue;
            return $"Spell {id} (level {level}) without its school skill {school} at mastery {level - 2}.";
        }
        return null;
    }

    /// <summary>
    /// 00b5e3c0: the list = the Editable skills (0xc-byte entries: +4 Mastery, +8 SkillID) + (PrimarySkillMastery,
    /// <see cref="ClassPrimarySkill"/>). An Editable skill whose Skills.xdb row has a HeroClass (+0x4c ≠ 0) →
    /// "Non-common skill"; more than 6 entries → "Too many basic skills". Then each perk entry (+0x5c, empty ones too):
    /// the last list entry whose skill is the perk's BasicSkillID (+0x5c) — none → "basic skill is not in preset"; that
    /// entry's perk count + 1 &gt; its mastery → "Too many perks for skill"; every SkillPrerequisites entry (+0x60) of the
    /// hero's class (+4) must have each dependency (+8) among the perks → "has no all prerequisites".
    /// </summary>
    public static string? SkillTreeInvalid(GameDatabase db, DuelPreset preset)
    {
        string cls = preset.Hero.Shared?.Class ?? "";
        SkillDef? Row(string id) => db.Skills.TryGetValue(id, out var s) ? s : null;
        foreach (var s in preset.EditableSkills)
            if (Row(SkillId(s.SkillId)) is { } r && r.HeroClass is { Length: > 0 } c && c != "HERO_CLASS_NONE")
                return $"Non-common skill {s.SkillId} in skills list.";
        var list = preset.EditableSkills.Select(s => (Id: SkillId(s.SkillId), Mastery: (int)s.Mastery)).ToList();
        list.Add((ClassPrimarySkill(cls), (int)preset.PrimarySkillMastery));
        if (list.Count > 6) return $"Too many basic skills: {list.Count} ( 5 max).";
        var perkCount = new int[list.Count];
        var perks = preset.EditablePerks;
        foreach (var perk in perks)
        {
            var row = Row(perk);
            string basic = SkillId(row?.BasicSkillId ?? "");
            int at = list.FindLastIndex(e => e.Id == basic);
            if (at < 0) return $"Invalid perk {perk}: basic skill is not in preset.";
            if (++perkCount[at] > list[at].Mastery) return $"Too many perks for skill {list[at].Id}.";
            foreach (var (c, deps) in row?.PrerequisitesByClass ?? new())
                if (c == cls && deps.FirstOrDefault(d => !perks.Contains(d)) is { } missing)
                    return $"Invalid skill ( has no all prerequisites: {perk} needs {missing} ).";
        }
        return null;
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
                if (cost < min || (max >= 0 && cost > max) || !IsValid(db, p)) continue;
            }
            kept.Add(p.Index);
        }
        return kept;
    }
}
