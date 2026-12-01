using H5.Core.Data;
using H5.Adventure.State;
using Towns = H5.Combat.Towns;

namespace H5.Adventure.Tests;

/// <summary>
/// The hero attribute getters the hero screen (006c3220 → 006be820) and the adventure tooltip (00b584f0) both show:
/// hero vf 0x10 / 0x14 / 0x18 / 0x1c / 0xc / 8 (00b4cc50, 00b4ccc0, 00b4ccf0, 00b4cd80, 00b4cae0, 00b4ca10) against the
/// bases of vf 0x23c (00b4c190).
/// </summary>
[Collection("adv")]
public class HeroStatGetterTests(Fixture f)
{
    static HeroState Bare(Engine.Adventure g)
    {
        var h = g.S.Heroes.First(x => x.Alive && x.Owner == g.Current.Index);
        h.Artifacts.Clear();
        h.Skills.Clear();
        h.Perks.Clear();
        (h.Attack, h.Defence, h.SpellPower, h.Knowledge, h.ScriptMorale, h.ScriptLuck) = (2, 3, 1, 1, 0, 0);
        foreach (var t in g.S.Towns) t.Owner = -1;
        return h;
    }

    [Fact]
    public void WornArtifactsCountAndTheBasesDoNot()
    {
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        var art = g.Core.Artifacts.First(kv => kv.Value.Attack > 0 && kv.Value.Defence >= 0);
        h.Artifacts.Add(art.Key);
        Assert.Equal(2 + art.Value.Attack, g.HeroAttack(h));
        Assert.Equal(2, Engine.Adventure.HeroStatBases(h).Attack);
        h.Attack = -20;
        Assert.Equal(0, g.HeroAttack(h));                      // below 1 → 0
        h.SpellPower = 0;
        Assert.Equal(1, g.HeroSpellPower(h));                  // below 2 → 1
        Assert.Equal(1, Engine.Adventure.HeroStatBases(h).SpellPower);
    }

    [Fact]
    public void BookOfPowerAddsTheLearningMasteryToSpellPowerAndKnowledge()
    {
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        (h.SpellPower, h.Knowledge) = (5, 5);
        int sp = g.HeroSpellPower(h), kn = g.HeroKnowledge(h);
        h.Artifacts.Add("ARTIFACT_BOOK_OF_POWER");
        var d = g.Core.Artifacts["ARTIFACT_BOOK_OF_POWER"];
        Assert.Equal(sp + d.SpellPower + 1, g.HeroSpellPower(h));   // no Learning → 1
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEARNING", Mastery.Advanced));
        Assert.Equal(kn + d.Knowledge + 2, g.HeroKnowledge(h));
    }

    [Fact]
    public void EdgeOfBalanceSwapsAttackAndDefenceForEvilRaces()
    {
        // 00b5a410: type 0x5a, hero vf 0x254 race in 0045a0e0 group 2 → the record's attack / defence swapped.
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        (h.Attack, h.Defence) = (5, 5);
        var d = g.Core.Artifacts["ARTIFACT_EDGE_OF_BALANCE"];
        h.Artifacts.Add(d.Id);
        h.Town = Towns.Haven;
        Assert.Equal((5 + d.Attack, 5 + d.Defence), (g.HeroAttack(h), g.HeroDefence(h)));
        foreach (var evil in new[] { "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_STRONGHOLD" })
        {
            h.Town = evil;
            Assert.Equal((5 + d.Defence, 5 + d.Attack), (g.HeroAttack(h), g.HeroDefence(h)));
        }
    }

    [Fact]
    public void KingdomBuildingsAddToTheOwnersHeroes()
    {
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        var t = g.S.Towns.First();
        t.Owner = h.Owner;
        t.Type = Towns.Stronghold;
        t.Built["TB_GRAIL"] = 1;
        Assert.Equal(2 + 4, g.HeroAttack(h));                  // Tower of the Khan, once
        t.Type = Towns.Haven;
        Assert.Equal(2, g.HeroAttack(h));
        Assert.Equal(2, g.HeroLuckStat(h));                    // Heaven_GrailLuckBoost × 1
        if (g.S.Towns.Count > 1)
        {
            var t2 = g.S.Towns[1];
            (t2.Owner, t2.Type) = (h.Owner, Towns.Haven);
            t2.Built["TB_GRAIL"] = 1;
            Assert.Equal(2, g.HeroLuckStat(h));                // 004fcc70: record +8 is a flag (= 1), not a count
        }
        Assert.Equal(0, Engine.Adventure.HeroStatBases(h).Luck);
        h.Owner = -1;
        Assert.Equal(0, g.HeroLuckStat(h));                    // no player (+0x128), no kingdom terms
    }

    [Fact]
    public void MoraleCountsLeadershipAndPariah()
    {
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        h.Skills.Add(new SkillEntry("HERO_SKILL_LEADERSHIP", Mastery.Expert));
        Assert.Equal(3, g.HeroMoraleStat(h));
        h.Perks.Add("HERO_SKILL_PARIAH");
        Assert.Equal(2, g.HeroMoraleStat(h));
    }
    [Fact]
    public void TheAiAndTheForgeReadTheGetters()
    {
        // 00869770 (0x008698d6) and 004e9f60 call hero vf 0x1c / 0x18 / 0x14 / 0x10; 00c0a8f0 / 00b4f200 vf 0x1c.
        var g = f.NewGame("A2M1");
        var h = Bare(g);
        (h.Attack, h.Defence, h.SpellPower, h.Knowledge) = (5, 2, 3, 4);
        h.Town = "TOWN_DUNGEON";
        h.Artifacts.Add("ARTIFACT_EDGE_OF_BALANCE");
        h.Artifacts.Add("ARTIFACT_BOOK_OF_POWER");
        int sum = g.HeroAttack(h) + g.HeroDefence(h) + g.HeroSpellPower(h) + g.HeroKnowledge(h);
        Assert.Equal(sum, H5.Adventure.AI.OriginalAdventureAI.PrimarySum(g, h));
        var st = H5.Adventure.AI.AdventureAiStats.Load(f.Core);
        Assert.Equal((long)g.HeroAttack(h) * st.ValueOfAttributeAttack + (long)g.HeroDefence(h) * st.ValueOfAttributeDefence
                     + (long)g.HeroSpellPower(h) * st.ValueOfAttributeSpellPower + (long)g.HeroKnowledge(h) * st.ValueOfAttributeKnowledge,
            H5.Adventure.AI.OriginalAdventureAI.HeroAttributeValue(g, st, h));
        Assert.Equal(g.HeroKnowledge(h), g.ForgeKnowledge(h));
        Assert.NotEqual(Math.Max(1, h.Knowledge), g.ForgeKnowledge(h));   // the Book of Power counts
    }
}
