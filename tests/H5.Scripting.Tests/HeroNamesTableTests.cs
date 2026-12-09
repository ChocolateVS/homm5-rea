using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// The heroes a script can name (CObjectsNamesTable, IAdventureMap vf 0x14): besides the heroes on the map and in the
/// reserves, a prison's editor hero (CAdvMapPrison ctor 00455ea0) and the heroes pool's heroes (00ce8220, registered by the
/// game start 0041ecd0) exist from the first day. Runs on the located install (A2C1M5 is in both data sets).
/// </summary>
public class HeroNamesTableTests
{
    static (Adventure.Engine.Adventure G, AdventureScripting H) Start(string mapId)
    {
        var install = GameInstall.Locate();
        var fs = PakFileSystem.OpenInstall(install);
        var core = GameDatabase.Load(fs);
        var db = AdventureDb.Load(core, fs);
        var loader = new MapLoader(core, fs);
        var files = MapCatalog.Find(fs, install, mapId)!.Open(fs);
        var map = loader.Load(files);
        var g = Adventure.Engine.Adventure.NewGame(db, map, GameSetup.SinglePlayer(map, 1, -1, 1, campaign: true)).Game;
        var h = AdventureScripting.Create(g, files, new EnumTables(fs), loader.Catalog);
        h.AutoAnswerUi = true;
        h.Start(null, null);   // the natives without the map's own script
        return (g, h);
    }

    [Fact]
    public void APrisonsHeroExistsByNameBeforeHeIsFreed()
    {
        var (g, h) = Start("A2C1M5");
        var prison = g.Map.Objects.First(o => o.Kind == ObjectKind.Prison && !o.RandomHero && o.Hero?.Shared != null);
        string name = prison.Hero!.Shared!.Id;
        Assert.Null(g.HeroByName(name));
        var held = g.HeroByNameAnywhere(name);
        Assert.NotNull(held);
        Assert.False(held!.Alive);
        Assert.True(held.Owner < 0);
        Assert.DoesNotContain(name, g.S.HeroPool);
        int errors = h.Errors.Count;
        // The hero natives find him (EnableHeroAI 005da500: no owner → the command is posted) …
        h.L.DoString($"EnableHeroAI('{name}', nil)", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.False(held.AiEnabled);
        // … the object lookup 005eaba0 does not (005eab50: only a hero on his owner's list).
        h.L.DoString($"prisoner_seen = IsObjectExists('{name}')", "test");
        Assert.True(h.L.GetGlobal("prisoner_seen").IsNil);
        Assert.Equal(errors, h.Errors.Count);

        // Freed, he is the same hero (id, the flag the script gave him) under the visitor's player.
        var me = g.S.Heroes.First(x => x.Alive && g.Player(x.Owner) is { Human: true });
        g.RunScriptAction(() => g.InteractWithObject(me, prison.Index));
        var freed = g.HeroByName(name);
        Assert.NotNull(freed);
        Assert.Equal(held.Id, freed!.Id);
        Assert.Equal(me.Owner, freed.Owner);
        Assert.False(freed.AiEnabled);
        Assert.Single(g.S.Heroes, x => x.DefId == name);
    }

    [Fact]
    public void APoolHeroExistsForEnableHeroAI()
    {
        var (g, h) = Start("A2C1M5");
        string name = g.S.HeroPool.First();
        Assert.True(g.PoolHeroExists(name));
        int errors = h.Errors.Count;
        h.L.DoString($"EnableHeroAI('{name}', nil)", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.Contains(name, g.S.PoolAiDisabled);
        h.L.DoString($"EnableHeroAI('{name}', not nil)", "test");
        Assert.DoesNotContain(name, g.S.PoolAiDisabled);
        h.L.DoString("EnableHeroAI('NoSuchHeroAtAll', nil)", "test");
        Assert.Contains(h.Errors.Skip(errors), e => e.Contains("Hero \"NoSuchHeroAtAll\" is not exists"));
    }
}
