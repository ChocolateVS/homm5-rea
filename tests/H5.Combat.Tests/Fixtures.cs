using H5.Core.Data;
using H5.Core.IO;
using H5.Combat;

namespace H5.Combat.Tests;

/// <summary>
/// The rules database from the user's installed game (tests require the game install), loaded once per test process:
/// every instance is a view of the same read-only data, so the test classes run in parallel
/// (<see cref="ClassesRunInParallelAttribute"/>). Tests must not change it.
/// </summary>
public sealed class GameDataFixture : IDisposable
{
    static readonly Lazy<(PakFileSystem Fs, GameDatabase Db)> Shared = new(() =>
    {
        var fs = PakFileSystem.OpenInstall(GameInstall.Locate());
        return (fs, GameDatabase.Load(fs));
    });
    // The database as loaded, before any test saw it (SharedDatabaseTests).
    static readonly Lazy<(ulong All, Dictionary<string, ulong> Parts)> Loaded = new(() =>
        (DatabaseFingerprint.Of(Shared.Value.Db), DatabaseFingerprint.Parts(Shared.Value.Db)));

    public GameDataFixture() { _ = Loaded.Value; }
    public static ulong LoadedFingerprint => Loaded.Value.All;
    public static IReadOnlyDictionary<string, ulong> LoadedParts => Loaded.Value.Parts;

    public PakFileSystem Fs => Shared.Value.Fs;
    public GameDatabase Db => Shared.Value.Db;

    public void Dispose() { }   // shared by the whole process

    /// <summary>Battle without heroes, one stack per side, on an empty field.</summary>
    public Battle Duel(string a, int countA, string b, int countB, ulong seed = 1, Cell? posA = null, Cell? posB = null)
    {
        var s = BattleSetup.Create(Db,
            new ArmySetup { Army = { new ArmySlot(a, countA) } },
            new ArmySetup { Army = { new ArmySlot(b, countB) } },
            seed, obstacles: Array.Empty<Cell>(), skipTactics: true);
        if (posA is Cell pa) s.Units[0].Pos = s.Units[0].StartPos = pa;
        if (posB is Cell pb) s.Units[1].Pos = s.Units[1].StartPos = pb;
        return new Battle(Db, s);
    }
}

[CollectionDefinition("game"), ClassesRunInParallel]
public sealed class GameCollection : ICollectionFixture<GameDataFixture> { }

/// <summary>For a test class that changes an engine static: runs alone, after the parallel classes.</summary>
[CollectionDefinition("game-exclusive", DisableParallelization = true)]
public sealed class ExclusiveGameCollection : ICollectionFixture<GameDataFixture> { }
