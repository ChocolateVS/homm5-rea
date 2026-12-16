using H5.Adventure.Engine;
using H5.Adventure.State;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// A defeated hero's artifacts go to the winner (H5_Game.exe CFinishCombat 00af64b0 case 1 → 00af60c0): paper doll then
/// bag, grail-class and the map's untransferable ones left out, each received with hero vf 0x84 (00b4b610: a free
/// position of its slot type, else the bag), the rest given back to the generator; hero vf 0x1a0 (00b4d290) follows.
/// </summary>
[Collection("adv")]
public class BattleLootTests(Fixture f)
{
    (Engine.Adventure G, HeroState Att, HeroState Def) Setup(int humans = 0)
    {
        var g = f.NewGame(humans: humans);
        var att = g.S.Heroes.First(h => h.Alive && h.Owner == g.Current.Index);
        var def = g.S.Heroes.First(h => h.Alive && h.Owner != g.Current.Index && h.Owner >= 0);
        foreach (var h in new[] { att, def })
        {
            h.Artifacts.Clear();
            h.Bag = HeroState.NewBag();
            h.ArtifactInstances.Clear();
            h.BoundArtifacts.Clear();
        }
        g.S.Battle = new PendingBattle
        {
            AttackerHero = att.Id, DefenderHero = def.Id, DefenderObject = -1, Where = def.Pos,
            DefenderArmy = def.Army.Live().Select(s => new Stack(s.Creature, s.Count)).ToList(),
        };
        return (g, att, def);
    }

    static List<ArmySlot> Army(HeroState h) => h.Army.Live().Select(s => new ArmySlot(s.Creature, s.Count)).ToList();

    static AdvResult Win(Engine.Adventure g, HeroState att, HeroState def, int winner, string reason = "") =>
        g.Apply(new ResolveBattleCmd(winner, winner == 0 ? Army(att) : new(), winner == 1 ? Army(def) : new())
        { Player = g.Current.Index, EndReason = reason });

    [Fact]
    public void AttackerTakesTheDollThenTheBag()
    {
        var (g, att, def) = Setup();
        def.Artifacts.AddRange(new[] { "SWORD_OF_RUINS", "CROWN_OF_MANY_EYES" });
        Engine.Adventure.BagAdd(def, "FOUR_LEAF_CLOVER");
        var r = Win(g, att, def, 0);
        Assert.True(r.Ok, r.Error);
        Assert.False(def.Alive);
        Assert.Equal(new[] { "CROWN_OF_MANY_EYES", "SWORD_OF_RUINS", "FOUR_LEAF_CLOVER" }, att.Artifacts);
        Assert.Empty(att.Backpack);
        Assert.Empty(def.Artifacts);
        Assert.Empty(def.Backpack);
        // Order: doll positions (Helm 0 … Weapon 5), then the bag.
        var got = r.Events.OfType<ArtifactGained>().Where(e => e.FromHero == def.Id).Select(e => e.Artifact).ToList();
        Assert.Equal(new[] { "CROWN_OF_MANY_EYES", "SWORD_OF_RUINS", "FOUR_LEAF_CLOVER" }, got);
        Assert.Contains(r.Events, e => e is EnemyArtifactsTaken t && t.HeroId == att.Id && t.FromHero == def.Id);
        // Computer winner (player vf 0x18c): the AI rearranges (00bc4a80) when it next runs; no announcement.
        Assert.Contains(att.Id, g.AiArtifactRearrange);
        Assert.All(r.Events.OfType<ArtifactGained>(), e => Assert.False(e.Announce));
    }

    [Fact]
    public void ATakenPositionSendsTheArtifactToTheBag()
    {
        var (g, att, def) = Setup();
        att.Artifacts.Add("TITANS_TRIDENT");
        def.Artifacts.AddRange(new[] { "SWORD_OF_RUINS", "RING_OF_LIFE", "NIGHTMARISH_RING" });
        att.Artifacts.Add("RING_OF_LIGHTING_PROTECTION");
        Assert.True(Win(g, att, def, 0).Ok);
        // Weapon taken → bag; one ring finger free (Ring_2) → the first ring worn, the second carried.
        Assert.Equal(new[] { "SWORD_OF_RUINS", "NIGHTMARISH_RING" }, att.Backpack);
        Assert.Contains("RING_OF_LIFE", att.Artifacts);
        Assert.Equal(3, att.Artifacts.Count);
    }

    [Fact]
    public void DefenderWinnerTakesTheAttackersArtifacts()
    {
        var (g, att, def) = Setup();
        att.Artifacts.Add("ICEBERG_SHIELD");
        Engine.Adventure.BagAdd(att, "GOLDEN_SEXTANT");
        Assert.True(Win(g, att, def, 1).Ok);
        Assert.False(att.Alive);
        Assert.Equal(new[] { "ICEBERG_SHIELD", "GOLDEN_SEXTANT" }, def.Artifacts);
    }

    // 00af64b0 cases 2 / 3: a hero that fled or surrendered keeps everything.
    [Theory]
    [InlineData("fled")]
    [InlineData("surrender")]
    public void ARetreatingHeroKeepsHisArtifacts(string reason)
    {
        var (g, att, def) = Setup();
        def.Artifacts.Add("SWORD_OF_RUINS");
        foreach (var t in g.S.Towns.Where(t => t.Owner == def.Owner)) t.Built["TB_TAVERN"] = 1;
        g.S.Players.First(p => p.Index == def.Owner).Purse[Purse.Gold] = 100000;
        Assert.True(Win(g, att, def, 0, reason).Ok);
        Assert.Equal(new[] { "SWORD_OF_RUINS" }, def.Artifacts);
        Assert.Empty(att.Artifacts);
    }

    // Hero vf 0xac (+0x218, SetHeroLootable): an unlootable loser gives nothing.
    [Fact]
    public void UnlootableHeroGivesNothing()
    {
        var (g, att, def) = Setup();
        def.Artifacts.Add("SWORD_OF_RUINS");
        def.Lootable = false;
        var r = Win(g, att, def, 0);
        Assert.Empty(att.Artifacts);
        Assert.DoesNotContain(r.Events, e => e is EnemyArtifactsTaken);
    }

    // FUN_00ca63d0 == 3 (grail class) and the map's isUntransferable set (009cfba0) stay; the rest is given back to the
    // generator (009cf320).
    [Fact]
    public void GrailAndUntransferableArtifactsStayAndAreReleased()
    {
        var (g, att, def) = Setup();
        var ids = g.Map.ArtifactIds.ToList();
        var flags = g.Map.UntransferableFlags.ToList();
        try
        {
            g.Map.ArtifactIds.Clear();
            g.Map.ArtifactIds.AddRange(new[] { "SWORD_OF_RUINS", "CROWN_OF_MANY_EYES" });
            g.Map.UntransferableFlags.Clear();
            g.Map.UntransferableFlags.AddRange(new[] { "0", "1" });
            def.Artifacts.AddRange(new[] { "SWORD_OF_RUINS", "CROWN_OF_MANY_EYES" });
            Engine.Adventure.BagAdd(def, "GRAAL");
            g.S.ArtifactsGenerated["CROWN_OF_MANY_EYES"] = 1;
            var r = Win(g, att, def, 0);
            Assert.True(r.Ok, r.Error);
            Assert.Equal(new[] { "SWORD_OF_RUINS" }, att.Artifacts);
            Assert.Empty(att.Backpack);
            Assert.Equal(0, g.S.ArtifactsGenerated["CROWN_OF_MANY_EYES"]);
            Assert.True(g.IsUntransferable("CROWN_OF_MANY_EYES"));
            Assert.False(g.IsUntransferable("SWORD_OF_RUINS"));
        }
        finally
        {
            g.Map.ArtifactIds.Clear(); g.Map.ArtifactIds.AddRange(ids);
            g.Map.UntransferableFlags.Clear(); g.Map.UntransferableFlags.AddRange(flags);
        }
    }

    // The artifact object moves: a wand keeps its spell and charges, a GiveArtefact bond stays.
    [Fact]
    public void ArtifactObjectKeepsItsDataAndHumanWinnerIsAnnounced()
    {
        var (g, att, def) = Setup(humans: 1);
        Assert.True(g.Current.Human);
        def.Artifacts.Add("WAND_OF_X");
        def.ArtifactInstances.Add(new ArtifactInstance { Artifact = "WAND_OF_X", Worn = true, Spell = "SPELL_LIGHTNING_BOLT", Charges = 2, MaxCharges = 6 });
        def.BoundArtifacts.Add("WAND_OF_X");
        var r = Win(g, att, def, 0);
        var inst = Assert.Single(att.ArtifactInstances);
        Assert.Equal(("SPELL_LIGHTNING_BOLT", 2, 6, true), (inst.Spell, inst.Charges, inst.MaxCharges, inst.Worn));
        Assert.Contains("WAND_OF_X", att.BoundArtifacts);
        Assert.Contains(r.Events, e => e is ArtifactGained { FromHero: >= 0, Announce: true, Artifact: "WAND_OF_X" });
        Assert.DoesNotContain(att.Id, g.AiArtifactRearrange);
    }

    // Hero vf 0x84 for any gain: the first empty position of the slot type, else the bag (was: always worn).
    [Fact]
    public void ScriptGiftOfASecondWeaponGoesToTheBag()
    {
        var (g, att, _) = Setup();
        att.Artifacts.Add("SWORD_OF_RUINS");
        g.ScriptGiveArtifact(att, "TITANS_TRIDENT");
        Assert.Equal(new[] { "SWORD_OF_RUINS" }, att.Artifacts);
        Assert.Equal(new[] { "TITANS_TRIDENT" }, att.Backpack);
    }

    // CFinishCombat 00af64b0 case 1 → world vf 0xf4 → 004fe5b0: the beaten hero's flee handler (one creature) and the
    // SAME object back to the pool, so a rehire brings his level, skills and the artifacts the winner did not take.
    [Fact]
    public void ABeatenHeroReturnsAsHimselfWithOneCreature()
    {
        var (g, att, def) = Setup();
        def.Level = 9;
        def.Skills.Add(new SkillEntry("HERO_SKILL_LUCK", H5.Core.Data.Mastery.Advanced));
        def.ArtifactInstances.Clear();
        var r = Win(g, att, def, 0);
        Assert.True(r.Ok, r.Error);
        Assert.False(def.Alive);
        Assert.Contains(r.Events, e => e is HeroRemoved { Reason: "defeated" } hr && hr.HeroId == def.Id && hr.KillerId == att.Id);   // 004fe000 → PLAYER_REMOVE_HERO(hero, winner)
        Assert.Single(def.Army.Live());
        Assert.Equal(1, def.Retreat);
        Assert.False(def.TavernHold);
        Assert.Contains(def.DefId, g.S.HeroPool);
        var back = g.TavernHeroPreview(def.DefId, def.Owner, def.Pos);
        Assert.Same(def, back);
        Assert.Equal(9, back.Level);
        Assert.Contains(back.Skills, s => s.SkillId == "HERO_SKILL_LUCK" && s.Mastery == H5.Core.Data.Mastery.Advanced);
    }

    // The attacker beaten by the defending hero: the same death path (the loot 00af60c0 first, then 004fe5b0).
    [Fact]
    public void ABeatenAttackerIsKeptForARehireToo()
    {
        var (g, att, def) = Setup();
        att.Level = 5;
        var r = Win(g, att, def, 1);
        Assert.True(r.Ok, r.Error);
        Assert.False(att.Alive);
        Assert.Single(att.Army.Live());
        var back = g.TavernHeroPreview(att.DefId, att.Owner, att.Pos);
        Assert.Same(att, back);
        Assert.Equal(5, back.Level);
    }

    /// <summary>00af6680: the finish has no army-count test on the winner, so a winning attacker left without stacks stays.</summary>
    [Fact]
    public void AWinnerWithNoStacksLeftStaysOnTheMap()
    {
        var (g, att, def) = Setup();
        var r = g.Apply(new ResolveBattleCmd(0, new(), new()) { Player = g.Current.Index });
        Assert.True(r.Ok, r.Error);
        Assert.True(att.Alive);
        Assert.Equal(0, att.Army.StackCount());
        Assert.False(def.Alive);
    }
}
