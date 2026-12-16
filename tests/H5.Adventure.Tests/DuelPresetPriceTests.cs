using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// The duel preset price 009ab5e0 (Maps/DuelPresets/dpcoeff.xdb) and the custom-presets filter 007c56e0
/// (docs/rules/AUDIT_UI.md "Custom presets price combo"). Expected prices were worked out by hand from the paks
/// (war machine / creature / artifact / spell PresetPrice, else Power × count / 10, CostOfGold / 10, Level × 0).
/// </summary>
[Collection("adv")]
public class DuelPresetPriceTests(Fixture f)
{
    [Theory]
    [InlineData(0, 20974, 19226)]    // AdvMapHero1
    [InlineData(3, 21640, 19280)]    // InfernoPreset1
    [InlineData(13, 22401, 16921)]   // AcademyPreset2
    [InlineData(15, 23092, 19047)]   // DungeonPreset1
    [InlineData(21, 14919, 19052)]   // StrongHoldPreset1
    public void PresetPriceFollowsTheExe(int index, int stock, int mmh55)
    {
        var p = f.Core.DuelPresets.Single(d => d.Index == index);
        Assert.Equal(DataFixture.Pick(stock, mmh55), DuelPresetPrice.Cost(f.Core, p));
    }

    [Fact]
    public void FilterKeepsThePresetsInTheBand()
    {
        var db = f.Core;
        Assert.Equal(db.DuelPresets.Select(p => p.Index), DuelPresetPrice.Filter(db, 0, 0));
        var band = DuelPresetPrice.Filter(db, 15001, 22000);
        Assert.Equal(db.DuelPresets.Where(p => DuelPresetPrice.Cost(db, p) is >= 15001 and <= 22000 && DuelPresetPrice.IsValid(db, p))
            .Select(p => p.Index), band);
        // MMH 5.5's presets have 22 attribute points: the preset check (sum < 20) drops every one from a custom list
        Assert.Equal(DataFixture.Pick(true, false), band.Count > 0);
        Assert.Empty(DuelPresetPrice.Filter(db, 1, 1000));
        // max < 0: no upper bound
        Assert.Equal(db.DuelPresets.Where(p => DuelPresetPrice.IsValid(db, p)).Select(p => p.Index), DuelPresetPrice.Filter(db, 1, -1));
    }

    /// <summary>
    /// 009ab440 on every preset. Stock: 16 valid; AdvMapHero1 / InfernoPreset3 / DungeonPreset3 miss a class
    /// prerequisite of a perk (Skills.xdb SkillPrerequisites of their class), AdvMapHero2 / NecropolisPreset1, 2 /
    /// AcademyPreset3 / RunemagePreset1 hold a level ≥ 3 spell without its school skill at mastery level − 2. MMH 5.5:
    /// all 24 presets (one Ranger shared hero, 22 attribute points, six Editable skills) fail on the attributes; past
    /// that their spells would pass and the skill tree fail (6 skills + the primary = 7 entries &gt; 6).
    /// </summary>
    [Theory]
    [InlineData(0, "Invalid skill ( has no all prerequisites: HERO_SKILL_ENCOURAGE needs HERO_SKILL_HOLY_CHARGE )")]
    [InlineData(1, "Spell SPELL_RESURRECT (level 5) without its school skill HERO_SKILL_LIGHT_MAGIC")]
    [InlineData(5, "Invalid skill ( has no all prerequisites: HERO_SKILL_GATING_MASTERY needs HERO_SKILL_RECRUITMENT )")]
    [InlineData(9, "Spell SPELL_TELEPORT (level 4) without its school skill HERO_SKILL_LIGHT_MAGIC")]
    [InlineData(10, "Spell SPELL_PHANTOM (level 3) without its school skill HERO_SKILL_SUMMONING_MAGIC")]
    [InlineData(14, "Spell SPELL_DEFLECT_ARROWS (level 3) without its school skill HERO_SKILL_LIGHT_MAGIC")]
    [InlineData(17, "Invalid skill ( has no all prerequisites: HERO_SKILL_QUICKNESS_OF_MIND needs HERO_SKILL_SCOUTING )")]
    [InlineData(18, "Spell SPELL_TELEPORT (level 4) without its school skill HERO_SKILL_LIGHT_MAGIC")]
    [InlineData(2, null)] [InlineData(3, null)] [InlineData(4, null)] [InlineData(6, null)] [InlineData(7, null)]
    [InlineData(8, null)] [InlineData(11, null)] [InlineData(12, null)] [InlineData(13, null)] [InlineData(15, null)]
    [InlineData(16, null)] [InlineData(19, null)] [InlineData(20, null)] [InlineData(21, null)] [InlineData(22, null)]
    [InlineData(23, null)]
    public void PresetCheckFollowsTheExe(int index, string? stock)
    {
        var db = f.Core;
        var p = db.DuelPresets.Single(d => d.Index == index);
        if (DataFixture.Pick(true, false))
        {
            if (stock == null) Assert.Null(DuelPresetPrice.Invalid(db, p));
            else Assert.StartsWith(stock, DuelPresetPrice.Invalid(db, p));
        }
        else
        {
            Assert.Equal("Too many Attributes: 22 ( 19 max).", DuelPresetPrice.Invalid(db, p));
            Assert.Null(DuelPresetPrice.SpellsInvalid(db, p));
            Assert.Equal("Too many basic skills: 7 ( 5 max).", DuelPresetPrice.SkillTreeInvalid(db, p));
        }
    }

    static DuelPreset Variant(DuelPreset p, Action<DuelPreset> change)
    {
        var h = p.Hero;
        var copy = new DuelPreset
        {
            Index = p.Index, Name = p.Name, EditableSkills = new(p.EditableSkills), EditablePerks = new(p.EditablePerks),
            PrimarySkillMastery = p.PrimarySkillMastery,
            Hero = new HeroInstance
            {
                Shared = h.Shared, Attack = h.Attack, Defence = h.Defence, SpellPower = h.SpellPower, Knowledge = h.Knowledge,
                Skills = new(h.Skills), Perks = new(h.Perks), Spells = new(h.Spells),
            },
        };
        change(copy);
        return copy;
    }

    /// <summary>The branches the shipped presets do not reach: 00b5e020's two specializations, Wisdom for a level 3
    /// spell, the class's primary skill as the school skill, the perk count per skill mastery, non-common skills.</summary>
    [SkippableFact]
    public void PresetCheckBranches()
    {
        Require.That(DataFixture.Pick(true, false), "built on the stock presets (MMH 5.5's fail on their attributes)");
        var db = f.Core;
        var runemage = db.DuelPresets.Single(d => d.Index == 19);   // RunemagePreset2, valid
        Assert.Null(DuelPresetPrice.Invalid(db, runemage));
        foreach (var spec in new[] { "HERO_SPEC_TIME_SHIFT", "HERO_SPEC_AVATAR_OF_DEATH" })
        {
            var v = Variant(runemage, d => d.Hero.Shared = new HeroDef { Class = d.Hero.Shared!.Class, Specialization = spec });
            Assert.StartsWith("Specialization", DuelPresetPrice.Invalid(db, v));
        }
        Assert.Equal("No shared hero.", DuelPresetPrice.Invalid(db, Variant(runemage, d => d.Hero.Shared = null)));

        // a level 3 Light spell: no Light Magic → invalid; with Wisdom (0x29) it passes, level 3 only
        var l3 = db.Spells.Values.First(s => s.Level == 3 && s.School == "MAGIC_SCHOOL_LIGHT" && s.PresetPrice >= 0).Id;
        var l4 = db.Spells.Values.First(s => s.Level == 4 && s.School == "MAGIC_SCHOOL_LIGHT" && s.PresetPrice >= 0).Id;
        var noLight = Variant(runemage, d => { d.EditableSkills.RemoveAll(s => s.SkillId == "HERO_SKILL_LIGHT_MAGIC"); d.Hero.Spells.Clear(); });
        Assert.NotNull(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => d.Hero.Spells.Add(l3))));
        Assert.Null(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => { d.Hero.Spells.Add(l3); d.EditablePerks.Add("HERO_SKILL_WISDOM"); })));
        Assert.NotNull(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => { d.Hero.Spells.Add(l4); d.EditablePerks.Add("HERO_SKILL_WISDOM"); })));
        Assert.Null(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => { d.Hero.Spells.Add(l4); d.EditableSkills.Add(new("HERO_SKILL_LIGHT_MAGIC", Mastery.Advanced)); })));

        // a level 5 rune: the Runemage's primary skill Runelore at PrimarySkillMastery ≥ 3
        var rune5 = db.Spells.Values.FirstOrDefault(s => s.Level == 5 && s.School == "MAGIC_SCHOOL_RUNIC" && s.PresetPrice >= 0)?.Id;
        Require.That(rune5 != null, "a level 5 rune");
        Assert.Equal("HERO_SKILL_RUNELORE", DuelPresetPrice.ClassPrimarySkill(runemage.Hero.Shared!.Class));
        Assert.Null(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => { d.Hero.Spells.Add(rune5!); d.PrimarySkillMastery = Mastery.Expert; })));
        Assert.NotNull(DuelPresetPrice.SpellsInvalid(db, Variant(noLight, d => { d.Hero.Spells.Add(rune5!); d.PrimarySkillMastery = Mastery.Advanced; })));

        // perks per skill ≤ its mastery: a Basic skill with two of its perks
        var skill = runemage.EditableSkills.First(s => s.Mastery >= Mastery.Advanced);
        var basic = Variant(runemage, d => d.EditableSkills[d.EditableSkills.FindIndex(s => s.SkillId == skill.SkillId)] = skill with { Mastery = Mastery.Basic });
        Assert.True(runemage.EditablePerks.Count(p => db.Skills[p].BasicSkillId == skill.SkillId) >= 2);
        Assert.Equal($"Too many perks for skill {skill.SkillId}.", DuelPresetPrice.SkillTreeInvalid(db, basic));

        // a class skill (Skills.xdb HeroClass set) among the Editable skills
        var classSkill = db.Skills.Values.First(s => !s.IsPerk && s.HeroClass is { Length: > 0 } c && c != "HERO_CLASS_NONE").Id;
        Assert.StartsWith("Non-common skill", DuelPresetPrice.SkillTreeInvalid(db, Variant(runemage, d => d.EditableSkills.Add(new(classSkill, Mastery.Basic)))));
    }
}
