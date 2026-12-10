using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// Hero development per H5_Game.exe: experience table 00b4c6b0, level-up offer 00b52810 (new skill 00b50db0, upgrade
/// 00b4f400, perk 00b4f5c0, open perks 00b50ff0), attribute 00b50a50, on-learn effects 00b54770 / undo 00b55d80.
/// </summary>
[Collection("adv")]
public class LevelUpRulesTests(Fixture f)
{
    [Fact]
    public void ExperienceTableIsTheExeRecurrence()
    {
        var t = new ExperienceTable();
        Assert.Equal(0, t.For(1));
        Assert.Equal(1000, t.For(2));
        Assert.Equal(20600, t.For(12));
        Assert.Equal(24320, t.For(13));
        Assert.Equal(34140, t.For(15));        // 4464 × 1.2 = 5356.8 → 5356: FISTP under OR AH,0xc truncates (00b4c773)
        Assert.Equal(48279, t.For(17));
        Assert.Equal(57533, t.For(18));        // (the round-to-nearest reading gave 57540, the Editor PDF 57539)
        Assert.Equal(167782, t.For(24));
        Assert.Equal(200933, t.For(25));       // trunc(chop(chop((25 − 13) · step) · 0.1f)) from here (00b4c7b7..00b4c7d9)
        Assert.Equal(785826, t.For(30));
        Assert.Equal(32960630, t.For(36));
        Assert.Equal(1215939194, t.For(40));   // single-precision products (the game's _PC_24 control word)
        Assert.Equal(int.MaxValue, t.For(41));
        Assert.Equal(17, t.LevelFor(57532));
        Assert.Equal(18, t.LevelFor(57533));
        Assert.Equal(40, t.LevelFor(int.MaxValue));
    }

    [Fact]
    public void SpellpowerRollTurnsIntoKnowledgeForLowSpellpower()
    {
        Assert.Equal("Attack", Engine.Adventure.LevelUpAttribute(0, 0, 0));
        Assert.Equal("Defence", Engine.Adventure.LevelUpAttribute(1, 0, 0));
        Assert.Equal("Knowledge", Engine.Adventure.LevelUpAttribute(3, 9, 0));
        Assert.Equal("Defence", Engine.Adventure.LevelUpAttribute(-1, 0, 0));
        // Spellpower stays Spellpower when it exceeds 2 or Knowledge + 1 <= 4 · Spellpower.
        Assert.Equal("SpellPower", Engine.Adventure.LevelUpAttribute(2, 3, 50));
        Assert.Equal("SpellPower", Engine.Adventure.LevelUpAttribute(2, 1, 3));
        Assert.Equal("Knowledge", Engine.Adventure.LevelUpAttribute(2, 1, 4));
        Assert.Equal("Knowledge", Engine.Adventure.LevelUpAttribute(2, 0, 0));
        Assert.Equal("SpellPower", Engine.Adventure.LevelUpAttribute(2, 2, 7));
        Assert.Equal("Knowledge", Engine.Adventure.LevelUpAttribute(2, 2, 8));
    }

    static HeroState Knight(Engine.Adventure g)
    {
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.PendingLevelUps.Clear();
        h.Class = "HERO_CLASS_KNIGHT";
        h.Town = "TOWN_HEAVEN";
        h.Skills.Clear();
        h.Perks.Clear();
        h.Artifacts.Clear();
        return h;
    }

    [SkippableFact]
    public void ClassPerksGoToTheStandardSlotAndTheUltimateOpensWithItsPrerequisites()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        var ult = g.Db.Perks["HERO_SKILL_ABSOLUTE_CHARGE"];
        // MMH 5.5 has no SKILLTYPE_UINQUE_PERK at all: its HERO_SKILL_ABSOLUTE_CHARGE is a SKILLTYPE_SPECIAL_PERK of 24 classes.
        Require.That(ult.IsUltimate, $"no ultimate perk in the {Require.DataSet} data (HERO_SKILL_ABSOLUTE_CHARGE is a {ult.Type})");
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Basic));
        var open = g.OpenPerks(h);
        // Class perks of the knight's racial skill are open; another class's are not.
        Assert.Contains("HERO_SKILL_HOLY_CHARGE", open);
        h.Skills.Add(new SkillEntry("HERO_SKILL_AVENGER", Mastery.Basic));
        Assert.DoesNotContain("HERO_SKILL_MULTISHOT", g.OpenPerks(h));
        h.Skills.RemoveAll(s => s.SkillId == "HERO_SKILL_AVENGER");

        // Expert Training with its three class perks: the 4th slot (limit 4 for perks with a hero class) needs the
        // ultimate's prerequisites.
        h.Skills.Clear();
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Expert));
        h.Perks.AddRange(new[] { "HERO_SKILL_HOLY_CHARGE", "HERO_SKILL_PRAYER", "HERO_SKILL_EXPERT_TRAINER" });
        Assert.DoesNotContain("HERO_SKILL_ABSOLUTE_CHARGE", g.OpenPerks(h));
        foreach (var dep in ult.PrereqByClass["HERO_CLASS_KNIGHT"])
        {
            var parent = g.Db.Perks[dep].BasicSkill;
            if (h.Skills.All(s => s.SkillId != parent)) h.Skills.Add(new SkillEntry(parent, Mastery.Expert));
            h.Perks.Add(dep);
        }
        Assert.Contains("HERO_SKILL_ABSOLUTE_CHARGE", g.OpenPerks(h));
    }

    [Fact]
    public void StandardPerksLockAtTheSkillsMastery()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        const string skill = "HERO_SKILL_LOGISTICS";
        h.Skills.Add(new SkillEntry(skill, Mastery.Basic));
        var std = g.Db.Perks.Values.Where(p => p.IsStandardPerk && p.BasicSkill == skill).Select(p => p.Id).ToList();
        Assert.NotEmpty(std);
        Assert.Contains(std[0], g.OpenPerks(h));
        h.Perks.Add(std[0]);
        Assert.DoesNotContain(g.OpenPerks(h), p => g.Db.Perks[p].BasicSkill == skill);
        h.Skills[0] = new SkillEntry(skill, Mastery.Advanced);
        Assert.Contains(g.OpenPerks(h), p => g.Db.Perks[p].BasicSkill == skill);
    }

    [Fact]
    public void OfferHasTwoUpgradesWhenNoNewSkillAndNoSkillsWhenAllExpert()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        var six = g.Db.Perks.Values.Where(p => p.IsSkill && (p.HeroClass is "" or "HERO_CLASS_NONE")).Take(6).Select(p => p.Id).ToList();
        foreach (var s in six) h.Skills.Add(new SkillEntry(s, Mastery.Basic));
        h.Experience = 0; h.Level = 1;
        g.GainExperience(h, 1000, modifiersApplied: true);
        var o = Assert.Single(h.PendingLevelUps);
        Assert.Equal(2, o.Skills.Count);
        Assert.All(o.Skills, s => Assert.Equal(Mastery.Advanced, s.Mastery));
        Assert.NotEqual(o.Skills[0].SkillId, o.Skills[1].SkillId);

        h.PendingLevelUps.Clear();
        for (int i = 0; i < h.Skills.Count; i++) h.Skills[i] = new SkillEntry(h.Skills[i].SkillId, Mastery.Expert);
        g.GainExperience(h, g.Core.Experience.For(3) - h.Experience, modifiersApplied: true);
        Assert.All(h.PendingLevelUps, x => Assert.Empty(x.Skills));
    }

    [Fact]
    public void NewSkillsComeFirstAndASecondNewSkillReplacesAMissingUpgrade()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Expert));
        h.Experience = 0; h.Level = 1;
        g.GainExperience(h, 1000, modifiersApplied: true);
        var o = Assert.Single(h.PendingLevelUps);
        Assert.Equal(2, o.Skills.Count);
        Assert.All(o.Skills, s => Assert.Equal(Mastery.Basic, s.Mastery));
        Assert.DoesNotContain(o.Skills, s => s.SkillId == "HERO_SKILL_TRAINING");
    }

    [Fact]
    public void AnUpgradedSkillKeepsItsPlaceInTheHerosList()
    {
        // 00b57ab0 (vf 0x1c8, the level-up's 00b575d0 and the cheat alike): the hero's list (+0x90) holds one
        // {mastery, id} entry per skill; a known skill's entry is raised where it stands. The hero screen relies on
        // it: the first skill is the class skill (Racial row 006c74a0), the Abilities rows start at the second
        // (006c3790). Ours removed and re-added the entry, so an upgraded class skill went to the end of the list.
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        h.Skills.Clear();
        h.Skills.Add(new SkillEntry("HERO_SKILL_TRAINING", Mastery.Basic));
        h.Skills.Add(new SkillEntry("HERO_SKILL_LOGISTICS", Mastery.Basic));
        h.PendingLevelUps.Clear();
        h.PendingLevelUps.Add(new LevelUpOffer { NewLevel = h.Level + 1, Skills = { new SkillEntry("HERO_SKILL_TRAINING", Mastery.Advanced) } });
        Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok);
        Assert.Equal(new[] { "HERO_SKILL_TRAINING", "HERO_SKILL_LOGISTICS" }, h.Skills.Select(s => s.SkillId).Take(2));
        Assert.Equal(Mastery.Advanced, h.Skills[0].Mastery);
        h.PendingLevelUps.Clear();
        Assert.True(g.Apply(new GiveSkillCmd(h.Id, "HERO_SKILL_TRAINING") { Player = h.Owner }).Ok);
        Assert.Equal("HERO_SKILL_TRAINING", h.Skills[0].SkillId);
        Assert.Equal(Mastery.Expert, h.Skills[0].Mastery);
    }

    [Fact]
    public void EnlightenmentGivesOneStatPerFourThreeTwoLevelsAndTheMentorTakesThemBack()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        h.Level = 12;
        int Sum() => h.Attack + h.Defence + h.SpellPower + h.Knowledge;
        int before = Sum();
        h.PendingLevelUps.Add(new LevelUpOffer { NewLevel = 12, Skills = { new SkillEntry("HERO_SKILL_LEARNING", Mastery.Basic) } });
        Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok);
        Assert.Equal(before + 3, Sum());          // 12 / 4
        h.PendingLevelUps.Add(new LevelUpOffer { NewLevel = 12, Skills = { new SkillEntry("HERO_SKILL_LEARNING", Mastery.Expert) } });
        Assert.True(g.Apply(new ChooseLevelUpCmd(h.Id, 0) { Player = h.Owner }).Ok);
        Assert.Equal(before + 6, Sum());          // 12 / 2
        Assert.Equal(6, h.LearningStats.Count);

        // Memory Mentor: Expert → Advanced keeps 12 / 3 = 4.
        g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100000));
        Assert.True(g.Apply(new UnlearnHeroSkillCmd(h.Id, "HERO_SKILL_LEARNING") { Player = h.Owner }).Ok);
        Assert.Equal(before + 4, Sum());
    }

    [Fact]
    public void AttributePerksAddTheirStatsAndGraduatePaysExperienceOnce()
    {
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        h.Level = 5; h.Experience = g.Core.Experience.For(5);
        h.Skills.Add(new SkillEntry("HERO_SKILL_DEFENCE", Mastery.Basic));
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Basic));
        int d = h.Defence, k = h.Knowledge;
        g.ScriptLearnPerk(h, "HERO_SKILL_BODYBUILDING");
        Assert.Equal(d + 2, h.Defence);
        long exp = h.Experience;
        g.ScriptLearnPerk(h, "HERO_SKILL_STUDENT_AWARD");
        Assert.True(h.Knowledge >= k + 2);
        Assert.Equal(exp + g.ExperienceModifiers(h, 1000), h.Experience);

        g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100000));
        h.PendingLevelUps.Clear();
        int k2 = h.Knowledge;
        Assert.True(g.Apply(new UnlearnHeroSkillCmd(h.Id, "HERO_SKILL_STUDENT_AWARD") { Player = h.Owner }).Ok);
        Assert.Equal(k2 - 2, h.Knowledge);
        h.PendingLevelUps.Clear();
        long exp2 = h.Experience;
        g.ScriptLearnPerk(h, "HERO_SKILL_STUDENT_AWARD");
        Assert.Equal(exp2, h.Experience);        // the +0x2a8 flag stays set
        Assert.Equal(k2, h.Knowledge);
    }
    [Fact]
    public void AForgottenPerkTakesItsSpellsAlong()
    {
        // 00b55d80 → 00b53fa0(perk): the perk leaves the sources of the book entries; an entry with none left goes.
        var g = f.NewGame("A2M1");
        var h = Knight(g);
        h.Level = 5; h.Experience = g.Core.Experience.For(5);
        h.Skills.Add(new SkillEntry("HERO_SKILL_DESTRUCTIVE_MAGIC", Mastery.Basic));
        h.Spells.Clear(); h.SpellSources.Clear();
        g.ScriptLearnPerk(h, "HERO_SKILL_SECRETS_OF_DESTRUCTION");
        var given = Assert.Single(h.SpellSources).Key;
        Assert.Contains(given, h.Spells);
        // A second source keeps the entry; the hero's own spells stay.
        string own = g.Core.Spells.Values.First(sp => sp.Id != given && sp.Level == 1 && sp.Stock).Id;
        h.Spells.Add(own);
        g.Current.Purse = new Purse(new Resources(0, 0, 0, 0, 0, 0, 100000));
        h.PendingLevelUps.Clear();
        Assert.True(g.Apply(new UnlearnHeroSkillCmd(h.Id, "HERO_SKILL_SECRETS_OF_DESTRUCTION") { Player = h.Owner }).Ok);
        Assert.DoesNotContain(given, h.Spells);
        Assert.Empty(h.SpellSources);
        Assert.Contains(own, h.Spells);
    }
}
