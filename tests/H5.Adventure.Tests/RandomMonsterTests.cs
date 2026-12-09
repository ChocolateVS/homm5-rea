using H5.Adventure.Map;

namespace H5.Adventure.Tests;

/// <summary>Random monsters: map loader 0041d360 → 0041ca20 over the RPGRoot groups MONSTER_1..7 / MONSTER_ANY.</summary>
[Collection("adv")]
public class RandomMonsterTests(Fixture f)
{
    [Fact]
    public void GroupsHoldTheSharedObjectsCreaturesThatAreSubjectOfRandomGeneration()
    {
        var g = f.NewGame("A2M1");
        var l3 = g.Db.MonsterGroups["MONSTER_3"];
        // MapObjects/_(AdvMapSharedGroup)/Monsters/Level_3.xdb: 24 shared monsters, all tier 3.
        Assert.Equal(24, l3.Count);
        Assert.All(l3, c => Assert.Equal(3, g.Core.Creatures[c].Tier));
        Assert.Contains("CREATURE_OBSIDIAN_GOLEM", l3);
        Assert.Contains("MONSTER_ANY", g.Db.MonsterGroups.Keys);
    }

    [Fact]
    public void RandomMonstersComeFromTheirLevelGroupOrTheGroupBelow()
    {
        var g = f.NewGame("A2M1");
        foreach (var o in g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && o.MonsterRandomLevel is >= 1 and <= 7))
        {
            var c = g.S.Obj(o.Index).Creature!;
            var own = g.Db.MonsterGroups[$"MONSTER_{o.MonsterRandomLevel}"];
            var below = o.MonsterRandomLevel > 1 ? g.Db.MonsterGroups[$"MONSTER_{o.MonsterRandomLevel - 1}"] : new List<string>();
            Assert.True(own.Contains(c) || below.Contains(c), $"{o.Index}: {c} not in MONSTER_{o.MonsterRandomLevel}");
        }
    }

    [Fact]
    public void MapModelAndIconFollowTheRolledCreature()
    {
        // A2M1 #214 (Random-Monster-L3) rolled CREATURE_OBSIDIAN_GOLEM (TotE "Magnetic Golem"): its MonsterShared is
        // MapObjects/Academy/Obsidian_Golem (model T3_Obsidian_Golem) and its visual's Icon128 is Obsidian_Golem —
        // the golden, blade-armed golem, not another creature's files.
        var g = f.NewGame("A2M1");
        var cd = g.Core.Creatures["CREATURE_OBSIDIAN_GOLEM"];
        Assert.Equal("MapObjects/Academy/Obsidian_Golem.(AdvMapMonsterShared).xdb", cd.MonsterSharedPath);
        Assert.EndsWith("Academy/3rd/ObsidianGolem.(CreatureVisual).xdb", cd.VisualPath);
    }

    [Fact]
    public void BannedRacesOfTheMapsGroupAreLeftOut()
    {
        // 0041d360: the monster's RacesRandomGroupID (0 on every stock monster) indexes the map's RacesRandomGroups;
        // 0041ca20 drops candidates whose CreatureTown is in the item's BannedRaces. A2C1M2 bans Stronghold, Dungeon,
        // Fortress and Preserve.
        var g = f.NewGame("A2C1M2");
        var banned = Assert.Single(g.Map.RacesRandomGroups);
        Assert.Equal(new[] { "TOWN_DUNGEON", "TOWN_FORTRESS", "TOWN_PRESERVE", "TOWN_STRONGHOLD" }, banned.Order(StringComparer.Ordinal));
        var random = g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && o.MonsterRandomLevel != 0).ToList();
        if (!DataFixture.Mmh55) Assert.NotEmpty(random);   // the MMH 5.5 copy of the map places no random monster
        Assert.All(random, o => Assert.DoesNotContain(g.Core.Creatures[g.S.Obj(o.Index).Creature!].Town, banned));
        // A map with no groups keeps every creature of the group (A2M1).
        Assert.Empty(f.NewGame("A2M1").Map.RacesRandomGroups);
    }
    [Fact]
    public void AGroupThatBansEveryRaceMakesNoMonster()
    {
        // 0041ca20 returns 0 when no candidate passes the BannedRaces filter: 0041d360 then creates no monster.
        var map = f.Map("A2C1M2");
        var group = map.RacesRandomGroups[0];
        var kept = group.ToList();
        try
        {
            foreach (var c in f.Core.Creatures.Values) group.Add(c.Town);
            var g = f.NewGame("A2C1M2");
            var random = g.Map.Objects.Where(o => o.Kind == ObjectKind.Monster && o.Creature == null).ToList();
            if (!DataFixture.Mmh55) Assert.NotEmpty(random);
            Assert.All(random, o => Assert.True(g.S.Obj(o.Index).Removed));
        }
        finally
        {
            group.Clear();
            foreach (var t in kept) group.Add(t);
        }
    }
}
