using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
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

    /// <summary>
    /// A script caravan is a named object (CCreateCustomCaravanCmd 00429250 → the names table, 00ce5b30): MMH A1C2M3's
    /// CreateCaravan("caravan", ...) is then filled by AddObjectCreatures (005ccec0) and watched with IsObjectExists /
    /// GetObjectPosition; MMH A2C1M5 rotates it first (SetObjectRotation 005cb440 → 005eaba0: no "does not exist").
    /// </summary>
    [Fact]
    public void AScriptCaravanIsANamedObject()
    {
        var (g, h) = Start("A2C1M5");
        var me = g.S.Heroes.First(x => x.Alive && g.Player(x.Owner) is { Human: true });
        int errors = h.Errors.Count;
        foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (-1, -1), (1, -1), (-1, 1) })
        {
            h.L.DoString($"CreateCaravan('cv', {me.Owner + 1}, {me.Pos.Floor}, {me.Pos.X + dx}, {me.Pos.Y + dy}, {me.Pos.Floor}, {me.Pos.X}, {me.Pos.Y})", "test");
            if (g.CaravanByName("cv") != null) break;
        }
        var cv = g.CaravanByName("cv");
        Assert.NotNull(cv);
        h.L.DoString("SetObjectRotation('cv', 180); AddObjectCreatures('cv', CREATURE_PEASANT, 7); seen = IsObjectExists('cv'); x, y = GetObjectPosition('cv'); n = GetObjectCreatures('cv', CREATURE_PEASANT)", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.True(h.L.GetGlobal("seen").IsTruthy);
        Assert.Equal(cv!.Pos.X, (int)h.L.GetGlobal("x").N);
        Assert.Equal(7, (int)h.L.GetGlobal("n").N);
        Assert.Equal(7, cv.Army.Live().Sum(s => s.Count));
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

    /// <summary>
    /// The other hero natives on a hero still in the pool: the pool holds a hero object per hero from the game start
    /// (00ce8220 → 009aafa0), so the names-table lookup finds him; what a script gives him he has when he enters play.
    /// </summary>
    [Fact]
    public void APoolHeroIsAHeroObjectForTheHeroNatives()
    {
        var (g, h) = Start("A2C1M5");
        string name = g.S.HeroPool.First();
        int errors = h.Errors.Count, heroes = g.S.Heroes.Count;
        h.L.DoString($"pool_level = GetHeroLevel('{name}'); pool_attack = GetHeroStat('{name}', STAT_ATTACK)", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.True(h.L.GetGlobal("pool_level").TryToNumber(out var level));
        Assert.Equal(1, (int)level);
        Assert.True(h.L.GetGlobal("pool_attack").TryToNumber(out var attack));
        Assert.Equal(g.Core.Heroes[name].Attack, (int)attack);
        // One object, not alive, without an owner or an army; still a pool hero for the tavern.
        var held = g.HeroByNameAnywhere(name);
        Assert.NotNull(held);
        Assert.True(held!.PoolHeld);
        Assert.False(held.Alive);
        Assert.True(held.Owner < 0);
        Assert.Equal(0, held.Army.StackCount());
        Assert.Equal(heroes + 1, g.S.Heroes.Count);
        Assert.Contains(name, g.S.HeroPool);
        Assert.Null(g.HeroByName(name));
        h.L.DoString($"pool_alive = IsHeroAlive('{name}')", "test");
        Assert.True(h.L.GetGlobal("pool_alive").IsNil);

        h.L.DoString($"ChangeHeroStat('{name}', STAT_ATTACK, 7); EnableHeroAI('{name}', nil)", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.Equal(g.Core.Heroes[name].Attack + 7, held.Attack);
        Assert.False(held.AiEnabled);
        Assert.Equal(heroes + 1, g.S.Heroes.Count);

        // Entering play, he is that object.
        int me = g.S.Players.First(p => p.Human).Index;
        var where = g.S.Heroes.First(x => x.Alive && x.Owner == me).Pos;
        HeroState? deployed = null;
        g.RunScriptAction(() => deployed = g.ScriptDeployHero(g.Core.Heroes[name], me, where));
        Assert.Same(held, deployed);
        Assert.True(held.Alive);
        Assert.False(held.PoolHeld);
        Assert.Equal(me, held.Owner);
        Assert.Equal(g.Core.Heroes[name].Attack + 7, held.Attack);
        Assert.False(held.AiEnabled);
        Assert.Single(g.S.Heroes, x => x.DefId == name);
    }

    /// <summary>
    /// GetObjectOwner (005cb6d0) reads the owner from the object's hero part or its flagged part — the part
    /// SetObjectOwner (005cb910) wants; an object with neither answers 0 whatever PlayerID its map record carries
    /// (A1C1M5's Magic Well with PlayerID PLAYER_2, which ChangeAllOwners would then hand to SetObjectOwner).
    /// </summary>
    [Fact]
    public void AnObjectWithoutAFlagHasNoOwnerForTheScripts()
    {
        var (g, h) = Start("A2C1M5");
        var o = g.Map.Objects.First(x => x.Kind == ObjectKind.Building && x.Shared.Type is not ("BUILDING_LIGHTHOUSE" or "BUILDING_DEN_OF_THIEVES"));
        o.Name = "test_unflagged";
        o.Owner = 1;
        if (g.S.Objects.TryGetValue(o.Index, out var os)) os.Owner = 1;
        int errors = h.Errors.Count;
        h.L.DoString("unflagged_owner = GetObjectOwner('test_unflagged')", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.True(h.L.GetGlobal("unflagged_owner").TryToNumber(out var owner));
        Assert.Equal(0, (int)owner);
        h.L.DoString("SetObjectOwner('test_unflagged', PLAYER_1)", "test");
        Assert.Equal(errors + 1, h.Errors.Count);
        Assert.Contains("is not a flagged object or hero", h.Errors[^1]);
    }
}
