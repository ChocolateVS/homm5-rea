using H5.Adventure.Map;

namespace H5.Adventure.Tests;

/// <summary>Random towns and dwellings resolved at game start (H5_Game.exe 0041d360 → 0041b5e0 / 0041b450 / 0041b9f0).</summary>
[Collection("adv")]
public class RandomTownDwellingTests(Fixture f)
{
    static readonly string[] Races =
        { "TOWN_HEAVEN", "TOWN_PRESERVE", "TOWN_ACADEMY", "TOWN_DUNGEON", "TOWN_NECROMANCY", "TOWN_INFERNO", "TOWN_FORTRESS", "TOWN_STRONGHOLD" };

    [Fact]
    public void RandomTownsTakeTheirOwnersRaceAndDwellingsFollowTheirLinkedTown()
    {
        var g = f.NewGame("A1M4", seed: 11);
        var towns = g.Map.Objects.Where(o => o.Kind == ObjectKind.Town && o.PlacedTownType == "TOWN_RANDOM_TYPE").ToList();
        Assert.NotEmpty(towns);
        foreach (var o in towns)
        {
            var t = g.S.Towns.First(x => x.Object == o.Index);
            Assert.Contains(t.Type, Races);
            // 0041b450: a player's MainTown takes the player's race.
            if (o.Owner >= 0 && g.Map.Players[o.Owner].MainTownUid == o.Uid)
                Assert.Equal(g.S.Players.First(p => p.Index == o.Owner).Race, t.Type);
        }
        var dwellings = g.Map.Objects.Where(o => o.Kind == ObjectKind.Dwelling && o.PlacedShared?.DwellingRandomType is { } rt && rt.StartsWith("DWELLING_TYPE_RANDOM")).ToList();
        Assert.NotEmpty(dwellings);
        foreach (var o in dwellings)
        {
            Assert.NotEqual(o.PlacedSharedPath, o.SharedPath);
            Assert.Equal("DWELLING_TYPE_SPECIFIC", o.Shared.DwellingRandomType);
            // 0041b9f0: RND_TOWN follows the LinkToTown town; the level picks link 0 / 1 / 2, else 3.
            if (o.RndSource == 2 && o.LinkToTownUid is { } uid)
            {
                var town = g.Map.Objects.First(x => x.Uid == uid);
                var race = g.S.Towns.First(x => x.Object == town.Index).Type;
                var group = g.Db.DwellingGroup(race);
                int level = int.Parse(o.PlacedShared!.DwellingRandomType!["DWELLING_TYPE_RANDOM_".Length..^1]);
                Assert.Equal(group[Math.Min(level - 1, 3)], o.SharedPath, ignoreCase: true);
            }
        }
    }

    [Fact]
    public void RandomTownsDrawTheLeastUsedRandomSpecializationOfTheirRace()
    {
        // 0041b5e0: slots of /GameMechanics/RefTables/TownSpecs.xdb (00975920) with RandomTown TOWN_RANDOM and the
        // town's race; least used first; TOWN_BONUS_SHIPS only with a ship tile.
        var g = f.NewGame("A1M4", seed: 11);
        Assert.Equal(255, g.Db.TownSpecs.Count);
        var towns = g.Map.Objects.Where(o => o.Kind == ObjectKind.Town && o.PlacedTownType == "TOWN_RANDOM_TYPE").ToList();
        Assert.NotEmpty(towns);
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in towns)
        {
            var t = g.S.Towns.First(x => x.Object == o.Index);
            Assert.True(g.S.RandomTownSpecs.TryGetValue(o.Index, out var spec));
            Assert.Equal(spec, t.Specialization);
            var rec = g.Db.TownSpecs.First(r => r != null && string.Equals(r.Path, spec, StringComparison.OrdinalIgnoreCase))!;
            Assert.Equal("TOWN_RANDOM", rec.RandomTown);
            Assert.Equal(t.Type, rec.TownType);
            if (o.ShipTile is not { } st || (st.X == 0 && st.Y == 0)) Assert.NotEqual("TOWN_BONUS_SHIPS", rec.Bonus);
            // 0041b5e0 / 00cd3e90: the town is built from its race's TOWN_ANY shared.
            Assert.Contains(o.SharedPath, g.Db.SharedGroup("TOWN_ANY"));
            Assert.Equal(t.Type, o.Shared.TownType);
            seen[spec!] = seen.GetValueOrDefault(spec!) + 1;
        }
        // Each race has about 20 random specializations, more than A1M4's random towns of one race: no repeats.
        Assert.All(seen.Values, n => Assert.Equal(1, n));
    }

    [Fact]
    public void TheResolutionIsReplayedFromTheStateAndRepeatsForTheSameSeed()
    {
        var a = f.NewGame("A1M4", seed: 5);
        var saved = a.S.RandomObjects.ToDictionary(kv => kv.Key, kv => kv.Value);
        var b = f.NewGame("A1M4", seed: 5);                // same cached map: resolved again from the placed shareds
        Assert.Equal(saved, b.S.RandomObjects);
        f.NewGame("A1M4", seed: 6);                         // another game rewrites the shared map objects …
        var again = new Engine.Adventure(a.Db, a.Map, a.S); // … an engine over the first state puts its own back
        foreach (var (index, value) in saved)
        {
            var o = again.Map.Objects[index];
            if (o.Kind == ObjectKind.Town) Assert.Equal(value, o.TownType);
            else if (o.Kind == ObjectKind.Treasure) Assert.Equal(value, o.SharedPath);
            else Assert.StartsWith(o.SharedPath + "|", value);
        }
    }

    [Fact]
    public void RandomResourcesBecomeATreasureAnyPileWithThatPilesAmount()
    {
        // 0041d360 → 0041b350: TREASURE_RANDOM takes a shared of RPGRoot TREASURE_ANY; 00a82720 rolls its amount.
        var g = f.NewGame("A1M4", seed: 3);
        var group = g.Db.SharedGroup("TREASURE_ANY");
        Assert.Equal(7, group.Count);
        var piles = g.Map.Objects.Where(o => o.Kind == ObjectKind.Treasure && o.PlacedShared?.Type == "TREASURE_RANDOM").ToList();
        Assert.NotEmpty(piles);
        var kinds = new HashSet<string>();
        foreach (var o in piles)
        {
            Assert.Contains(o.SharedPath, group);
            kinds.Add(o.Shared.Type!);
            var os = g.S.Obj(o.Index);
            int scale = o.Shared.Type == "TREASURE_GOLD" ? 100 : 1;
            if (o.TreasureCustom) Assert.Equal(o.TreasureAmount * scale, os.Amount);
            else Assert.InRange(os.Amount, o.Shared.MinResource * scale, o.Shared.MaxResource * scale);
        }
        Assert.True(kinds.Count > 1);
    }

    [Fact]
    public void RandomRacesAreDrawnFromTheRecordsDbidHash()
    {
        // 00bf69a0: h = h·5 + T[c], T folding '\' to '/' and upper to lower case (009eab10).
        Assert.Equal(Engine.ExeHashRandom.DbidHash("maps/a.xdb"), Engine.ExeHashRandom.DbidHash(@"Maps\A.XDB"));
        Assert.Equal(('a' * 5 + '/') * 5 + 'b', Engine.ExeHashRandom.DbidHash("A/b"));
        int towns = 0, dwellings = 0;
        foreach (var id in new[] { "A1M4", "A1M5", "A2M1", "A2M2", "A2M3", "A2M4" })
        {
            Engine.Adventure g;
            try { g = f.NewGame(id, seed: 3); } catch { continue; }
            foreach (var o in g.Map.Objects)
            {
                // Only the objects whose race comes from the draw: unowned, RND_NONE / RND_OWN (0041b450 / 0041b9f0).
                int d = Engine.ExeHashRandom.DbidHash($"{g.Map.XdbPath}#xpointer(id({o.Uid})/{o.Tag})");
                if (o.Kind == ObjectKind.Town && o.PlacedTownType == "TOWN_RANDOM_TYPE" && o.Owner < 0 && o.RndSource is 0 or 3)
                {
                    // 0041b54a..0041b5b9: H(world seed, trunc Pos.x, trunc Pos.y, D) (008e7a40), 008e7840(0, 7), idx + 3.
                    int r = Engine.ExeHashRandom.Range(Engine.ExeHashRandom.Hash(g.S.WorldSeed, (int)o.RawX, (int)o.RawY, d), 0, 7);
                    Assert.Equal(Races[r], g.S.Towns.First(x => x.Object == o.Index).Type);
                    towns++;
                }
                if (o.Kind == ObjectKind.Dwelling && o.RndSource == 3 && g.S.RandomObjects.TryGetValue(o.Index, out var v))
                {
                    // 0041ba8a..0041bab4: H(world seed, D) (008e7860).
                    int r = Engine.ExeHashRandom.Range(Engine.ExeHashRandom.Hash(g.S.WorldSeed, d), 0, 7);
                    var group = g.Db.DwellingGroup(Races[r]);
                    Assert.Contains(v[..v.IndexOf('|')], group, StringComparer.OrdinalIgnoreCase);
                    dwellings++;
                }
            }
        }
        Assert.True(towns + dwellings > 0, "no random race drawn on the test maps");
    }
}
