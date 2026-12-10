using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Core.Data;

namespace H5.Adventure.Tests;

/// <summary>
/// The heroes a map defines belong to that map's game, not to the process: the database every game shares stays as
/// the archives made it, so a game does not depend on the maps loaded before it (desktop: menu → another map; a server:
/// its next game). The exe's heroes are the world's pool (00ce8220 / 00ce8570, vtable 00e9659c), built per game.
/// Before, MapLoader added them to GameDatabase.Heroes: A1SM1's own Ornella (a Heaven knight in the map's folder, the
/// stock InternalName) stayed as a second "Ornella", twice in every later hero pool and one more Heaven start hero.
/// </summary>
[Collection("adv")]
public class HeroTableTests(Fixture f)
{
    /// <summary>Maps whose heroes are not all the database's: a variant under a stock name, heroes of files the catalogue
    /// scan misses (Gottai.xdb, DialogScenes/UFO_Hero.xdb, Caldwell_DSU.xdb).</summary>
    static readonly string[] Definers = { "A1SM1", "A2C2M1", "A2C3M4", "A1C1M1", "A2S3" };

    (GameDatabase Core, AdventureDb Db, MapLoader Loader) Fresh()
    {
        var core = GameDatabase.Load(f.Fs);
        return (core, AdventureDb.Load(core, f.Fs), new MapLoader(core, f.Fs));
    }

    static string Snapshot(GameDatabase core) =>
        string.Join("|", core.Heroes.Select(kv => kv.Key + "=" + kv.Value.SourcePath)) + "#" +
        string.Join("|", core.HeroesByPath.Keys) + "#" + string.Join("|", core.HeroesByName.Select(kv => kv.Key + ":" + kv.Value.Count));

    [Fact]
    public void LoadingAMapLeavesTheDatabaseAlone()
    {
        var (core, _, loader) = Fresh();
        string before = Snapshot(core);
        int loaded = 0;
        foreach (var id in Definers)
            if (MapCatalog.Find(f.Fs, f.Install, id) is { } r) { loader.Load(r); loaded++; }
        Assert.True(loaded > 0);
        Assert.Equal(before, Snapshot(core));
    }

    [Theory]
    [InlineData("A2M1", 7ul)]
    [InlineData("A2M1", 8ul)]
    [InlineData("A2M5", 7ul)]
    public void AGameDoesNotDependOnTheMapsLoadedBefore(string mapId, ulong seed)
    {
        (string Hash, List<string> Pool, List<string> Heroes) Play(bool othersFirst)
        {
            var (_, db, loader) = Fresh();
            if (othersFirst)
                foreach (var id in Definers)
                    if (MapCatalog.Find(f.Fs, f.Install, id) is { } r) loader.Load(r);
            var map = loader.Load(MapCatalog.Find(f.Fs, f.Install, mapId)!);
            var g = Engine.Adventure.NewGame(db, map, GameSetup.AllPlayers(map, 1, seed)).Game;
            return (g.S.ComputeHash(), g.S.HeroPool.ToList(), g.S.Heroes.Select(h => h.DefId).ToList());
        }
        var alone = Play(false);
        var after = Play(true);
        Assert.Equal(alone.Pool.Count, alone.Pool.Distinct().Count());
        Assert.Equal(alone.Pool, after.Pool);
        Assert.Equal(alone.Heroes, after.Heroes);
        Assert.Equal(alone.Hash, after.Hash);
    }

    /// <summary>
    /// Where the leak changed a game: a map that names a hero which only ANOTHER map's files define (here A2M1 made to
    /// list A1C1M1's Caldwell_DSU, MapObjects/DialogScenes/Caldwell_DSU.xdb, as available and rollable). Alone the name
    /// is no hero of the game; after A1C1M1 had been loaded in the process it was one — in the tavern pool (another
    /// state hash: peers with different histories desync) and for the script natives that take a hero by name
    /// (DeployReserveHero, UnreserveHero, the hero triggers). The shipped maps' own heroes are all ScenarioHero and/or
    /// outside HEROES_ANY, so a new game of an unedited shipped map did not see them.
    /// </summary>
    [SkippableFact]
    public void AMapNamingAnotherMapsHeroPlaysTheSameAfterThatMapWasLoaded()
    {
        const string definer = "A1C1M1", hero = "Caldwell_DSU";
        Require.Found(MapCatalog.Find(f.Fs, f.Install, definer), "map A1C1M1 (the original campaigns ship with MMH 5.5 only)");
        (string Hash, bool InPool, bool Exists) Play(bool definerFirst)
        {
            var (core, db, loader) = Fresh();
            if (definerFirst) loader.Load(MapCatalog.Find(f.Fs, f.Install, definer)!);
            var map = loader.Load(MapCatalog.Find(f.Fs, f.Install, "A2M1")!);
            map.AvailableHeroes.AddRange(core.Heroes.Values.Where(d => db.InHeroesAny(d)).Select(d => d.Id).Order(StringComparer.Ordinal));
            map.AvailableHeroes.Add(hero);
            map.AdditionallyRollableHeroes.Add(hero);
            var g = Engine.Adventure.NewGame(db, map, GameSetup.AllPlayers(map, 1, 7)).Game;
            return (g.S.ComputeHash(), g.S.HeroPool.Contains(hero), g.PoolHeroExists(hero));
        }
        var alone = Play(false);
        Assert.False(alone.InPool);
        Assert.False(alone.Exists);
        Assert.Equal(alone, Play(true));
    }

    /// <summary>The map's own heroes are heroes of ITS game: found by id and by path, the variant under a stock name
    /// first, and listed once per id after the database's.</summary>
    [Fact]
    public void AMapsOwnHeroesAreHeroesOfItsGame()
    {
        var (core, db, loader) = Fresh();
        int seen = 0;
        foreach (var id in Definers)
        {
            if (MapCatalog.Find(f.Fs, f.Install, id) is not { } r) continue;
            var map = loader.Load(r);
            if (map.OwnHeroes.Count == 0) continue;
            seen++;
            var g = Engine.Adventure.NewGame(db, map, GameSetup.AllPlayers(map, 1, 7)).Game;
            foreach (var own in map.OwnHeroes)
            {
                Assert.Null(core.HeroByPath(own.SourcePath));
                Assert.Same(own, g.Heroes.ByPath(own.SourcePath));
                Assert.Same(own, g.Heroes[own.Id]);
                Assert.Equal(!core.Heroes.ContainsKey(own.Id), g.Heroes.Values.Contains(own));
            }
            Assert.Equal(g.Heroes.Values.Count(), g.Heroes.Values.Select(d => d.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal(g.Heroes.Count, g.Heroes.Values.Count());
            Assert.Equal(core.Heroes.Values, g.Heroes.Values.Take(core.Heroes.Count));
            // Every hero of the game has its definition, the simulation copies (the AI's) included.
            Assert.All(g.S.Heroes, h => Assert.True(h.DefId.Length == 0 || g.Heroes.ContainsKey(h.DefId)));
            Assert.Same(g.Heroes, g.Simulation(g.S).Heroes);
            // Another game of another map does not have them.
            var other = loader.Load(MapCatalog.Find(f.Fs, f.Install, "A2M1")!);
            var g2 = Engine.Adventure.NewGame(db, other, GameSetup.AllPlayers(other, 1, 7)).Game;
            Assert.All(map.OwnHeroes, own => Assert.Null(g2.Heroes.ByPath(own.SourcePath)));
        }
        Assert.True(seen > 0);
    }
}
