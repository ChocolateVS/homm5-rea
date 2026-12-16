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
/// The town SiegeTown builds from an AdvMapTown record after its battle (AdvState.UnplacedTowns): it stays in a
/// player's town list (player vf 0xcc / vf 0xd0, read by vf 0xc4) and is on no floor, so the floor's and the world's
/// lists (income, weekly update, build counter) never reach it. MMH 5.5's C6M5 (Ur-Hekal.xdb); on stock data the map
/// is absent and the tests are skipped (Require.Found).
/// </summary>
public class UnplacedTownTests
{
    const string Record = "/Maps/Scenario/C6M5/Ur-Hekal.xdb#xpointer(/AdvMapTown)";

    sealed record World(Adventure.Engine.Adventure G, AdventureScripting H, AdventureDb Db, AdvMap Map);

    static World Start()
    {
        var install = GameInstall.Locate();
        var fs = PakFileSystem.OpenInstall(install);
        var mref = MapCatalog.Find(fs, install, "Maps/Scenario/C6M5/C6M5.xdb");
        Require.Found(mref, "map C6M5 (the original campaigns ship with MMH 5.5 only)");
        Assert.True(fs.Exists("Maps/Scenario/C6M5/Ur-Hekal.xdb"));
        var core = GameDatabase.Load(fs);
        var db = AdventureDb.Load(core, fs);
        var loader = new MapLoader(core, fs);
        var files = mref.Open(fs);
        var map = loader.Load(files);
        var g = Adventure.Engine.Adventure.NewGame(db, map, GameSetup.SinglePlayer(map, 1, -1, 1, campaign: true)).Game;
        var h = AdventureScripting.Create(g, files, new EnumTables(fs), loader.Catalog);
        h.AutoAnswerUi = true;
        h.Start(null, null);
        return new World(g, h, db, map);
    }

    /// <summary>Besieges the record with Godric and resolves the battle for the given side.</summary>
    static TownState Siege(World w, bool win, string record = Record)
    {
        var godric = w.G.HeroByName("Godric")!;
        w.H.L.DoString("function fight_heam() end", "test");
        w.H.L.DoString($"SiegeTown('Godric', '{record}')", "test");
        var pb = w.G.S.Battle!;
        var town = pb.VirtualTown!;
        var cmd = win
            ? new ResolveBattleCmd(0, godric.Army.ToSlots(), new List<ArmySlot>()) { Player = godric.Owner }
            : new ResolveBattleCmd(1, new List<ArmySlot>(), pb.DefenderArmy.Select(s => new ArmySlot(s.Creature, s.Count)).ToList()) { Player = godric.Owner };
        Assert.True(w.H.Apply(cmd).Ok);
        return town;
    }

    /// <summary>
    /// The computer player's "player in danger" test (00866c30) counts the player's town list (vf 0xc4), so the
    /// unplaced town is one of its n towns: with every map town of the player endangered, k = n − 1 no longer decides it.
    /// </summary>
    [SkippableFact]
    public void TheAiDangerTestCountsAnUnplacedTown()
    {
        var w = Start();
        var g = w.G;
        int me = g.HeroByName("Godric")!.Owner;
        Siege(w, win: true);
        int mapTowns = g.S.Towns.Count(t => t.Owner == me), heroes = g.S.Heroes.Count(h => h.Alive && h.Owner == me);
        Assert.Equal(mapTowns + 1, g.TownsOf(me).Count());
        Assert.Equal(heroes <= mapTowns + 1, H5.Adventure.AI.OriginalAdventureAI.PlayerInDanger(g, me, mapTowns));
        Assert.True(H5.Adventure.AI.OriginalAdventureAI.PlayerInDanger(g, me, mapTowns + 1));
    }

    [SkippableFact]
    public void ACapturedRecordTownStaysInItsNewOwnersTownListOnNoFloor()
    {
        var w = Start();
        var g = w.G;
        int me = g.HeroByName("Godric")!.Owner, mapTowns = g.S.Towns.Count, mine = g.TownsOf(me).Count();
        var t = Siege(w, win: true);

        Assert.Equal(mapTowns, g.S.Towns.Count);
        Assert.Same(t, Assert.Single(g.S.UnplacedTowns!));
        Assert.True(t.Unplaced);
        Assert.Equal(-2, t.Object);
        Assert.Same(t, g.S.Town(-2));
        Assert.Equal(me, t.Owner);
        Assert.Equal("Maps/Scenario/C6M5/Ur-Hekal.xdb", t.Record);
        Assert.Equal(new Tile(0, 0, 0), t.Pos);                    // the record's own Pos / Floor
        Assert.Equal(0, t.Garrison.StackCount());
        // The player's town list (vf 0xc4) holds it after his map towns; no cell of the map is the town.
        Assert.Equal(mine + 1, g.TownsOf(me).Count());
        Assert.Same(t, g.TownsOf(me).Last());
        Assert.Null(g.TownAt(new Tile(0, 0, 0)));
        Assert.Equal(-2, g.TownObject(t).Index);
        Assert.Equal(ObjectKind.Town, g.TownObject(t).Kind);
        Assert.Empty(g.S.UnnumberedStacks());

        // A second record town gets its own key.
        var t2 = Siege(w, win: true, "/Maps/Scenario/C6M5/Ur-Hekal (2).xdb#xpointer(/AdvMapTown)");
        Assert.Equal(-3, t2.Object);
        Assert.Equal(new[] { t, t2 }, g.S.UnplacedTowns!);
    }

    [SkippableFact]
    public void ALostSiegeLeavesTheRecordTownWithItsOwner()
    {
        var w = Start();
        var t = Siege(w, win: false);
        Assert.Same(t, Assert.Single(w.G.S.UnplacedTowns!));
        Assert.Equal(1, t.Owner);                                   // PLAYER_2
        Assert.Contains(t, w.G.TownsOf(1));
        Assert.Empty(w.G.S.UnnumberedStacks());
        // Its garrison hero (Biara) held it: he stays in its garrison slot, a hero of PLAYER_2, off the map.
        var biara = Assert.Single(w.G.S.Heroes, h => h.DefId == "Biara");
        Assert.True(biara.Alive);
        Assert.Equal(1, biara.Owner);
        Assert.True(biara.Garrisoned);
        Assert.Equal(t.Object, biara.InTown);
        Assert.Contains(biara, w.G.PlayerHeroList(1));
        Assert.DoesNotContain("Biara", w.G.S.HeroPool);
        Assert.True(biara.Army.StackCount() > 0);
        var json = w.G.S.Serialize();
        var back = AdvStateCompat.Read(json, AdvStateCompat.Hash(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal(w.G.S.ComputeHash(), back.ComputeHash());
    }

    [SkippableFact]
    public void AnUnplacedTownCountsForItsPlayerButGetsNoIncomeGrowthOrBuildDay()
    {
        var w = Start();
        var g = w.G;
        var godric = g.HeroByName("Godric")!;
        int me = godric.Owner;
        var p = g.Player(me)!;
        bool tavernBefore = g.OwnsTavernTown(me);
        var t = Siege(w, win: true);
        Assert.Equal(tavernBefore, g.OwnsTavernTown(me));           // the record has no tavern yet

        // One building can be bought with the counter the town's init set (00cd6460) ...
        for (int i = 0; i < 7; i++) p.Purse.R[i] = 100000;
        Assert.False(g.BuildPeriodRunning(t));
        Assert.True(w.H.Apply(new BuildCmd(t.Object, "TB_TAVERN") { Player = me }).Ok);
        Assert.Equal(1, t.Level("TB_TAVERN"));
        Assert.True(g.OwnsTavernTown(me));                          // 004d9e20 walks the player's town list
        Assert.True(g.BuildPeriodRunning(t));

        // The new day reaches the towns of the floors only: no income, no growth, no build counter tick.
        t.Available[0] = 5;
        var avail = t.Available.ToArray();
        int day = g.S.Day;
        for (int guard = 0; guard < 64 && g.S.Day < day + 8; guard++)
        {
            if (g.S.Battle != null || !g.Current.Human) break;
            if (!w.H.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok) break;
        }
        Assert.True(g.S.Day >= day + 8, $"day {g.S.Day} after {day}");
        Assert.Equal(avail, t.Available);
        Assert.True(g.BuildPeriodRunning(t));
        Assert.True(t.BuiltToday);
    }

    /// <summary>
    /// A tavern hire there (004f5310 → 004f4200): the first hero takes the visiting slot and, not being on the map yet,
    /// is put there by 008e3900 at the town's entrance (town vf 0xc4 = 00ccf590: Pos 0,0 plus the Inferno entrance 1,−6
    /// in the packed cell's 10-bit fields = 1,1018); the second takes the garrison slot and stays off the map.
    /// </summary>
    [SkippableFact]
    public void AHeroHiredInAnUnplacedTownEntersTheMapAtItsWrappedEntrance()
    {
        var w = Start();
        var g = w.G;
        int me = g.HeroByName("Godric")!.Owner;
        var p = g.Player(me)!;
        var t = Siege(w, win: true);
        Assert.Equal(new Tile(1, 1018, 0), t.Entrance);
        Assert.Equal(new Tile(1, 1018, 0), g.EntranceOf(t));
        for (int i = 0; i < 7; i++) p.Purse.R[i] = 100000;
        Assert.True(w.H.Apply(new BuildCmd(t.Object, "TB_TAVERN") { Player = me }).Ok);
        Assert.Equal(0, g.HireTownSlot(p, t));
        // The caravan flood 00c08be0 refuses a start cell outside the map (0086e1b0): no sources for this town.
        Assert.Empty(g.CaravanSources(t));

        var r = w.H.Apply(new HireHeroCmd(t.Object, 0) { Player = me });
        Assert.True(r.Ok, r.Error);
        var v = g.S.Heroes.Last(h => h.Alive && h.Owner == me);
        Assert.Equal(new Tile(1, 1018, 0), v.Pos);
        Assert.Equal(t.Object, v.InTown);
        Assert.False(v.Garrisoned);
        Assert.Same(t, g.S.Town(v.InTown));
        Assert.Equal(1, g.HireTownSlot(p, t));                      // the visiting slot is taken

        if (g.TownTavernOffers(p, t).Any(o => o != null))
        {
            int slot = Array.FindIndex(g.TownTavernOffers(p, t), o => o != null);
            r = w.H.Apply(new HireHeroCmd(t.Object, slot) { Player = me });
            Assert.True(r.Ok, r.Error);
            var gh = g.S.Heroes.Last(h => h.Alive && h.Owner == me);
            Assert.NotSame(v, gh);
            Assert.True(gh.Garrisoned);
            Assert.Equal(t.Object, gh.InTown);
            Assert.Equal(-1, g.HireTownSlot(p, t));
        }

        var json = g.S.Serialize();
        var back = AdvStateCompat.Read(json, AdvStateCompat.Hash(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal(t.Entrance, Assert.Single(back.UnplacedTowns!).Entrance);
        Assert.Equal(g.S.ComputeHash(), back.ComputeHash());
        Assert.Equal(g.S.ComputeHash(), H5.Adventure.AI.StateCopy.Of(g.S).ComputeHash());

        // The turns go on with him outside the map (his sight is clipped to the floor, 004fc170).
        int day = g.S.Day;
        for (int guard = 0; guard < 64 && g.S.Day < day + 2; guard++)
        {
            if (g.S.Battle != null || !g.Current.Human) break;
            if (!w.H.Apply(new EndTurnCmd { Player = g.Current.Index }).Ok) break;
        }
        Assert.True(g.S.Day >= day + 2, $"day {g.S.Day} after {day}");
        Assert.True(v.Alive);
    }

    [SkippableFact]
    public void AnUnplacedTownIsSavedAndRestored()
    {
        var w = Start();
        var t = Siege(w, win: true);
        var json = w.G.S.Serialize();
        var back = AdvStateCompat.Read(json, AdvStateCompat.Hash(System.Text.Encoding.UTF8.GetBytes(json)));
        Assert.Equal(w.G.S.ComputeHash(), back.ComputeHash());
        var bt = Assert.Single(back.UnplacedTowns!);
        Assert.Equal((t.Object, t.Owner, t.Type, t.Record, t.Pos), (bt.Object, bt.Owner, bt.Type, bt.Record, bt.Pos));
        Assert.Null(back.Battle);

        // A game rebuilt from the state has the town in its owner's list and a stand-in object for it.
        var g2 = new Adventure.Engine.Adventure(w.Db, w.Map, back);
        Assert.Same(bt, g2.TownsOf(bt.Owner).Last());
        Assert.Equal(bt.Pos, g2.TownObject(bt).Pos);
        // The AI's copy of the state holds its own copy of the town.
        var copy = H5.Adventure.AI.StateCopy.Of(back);
        Assert.NotSame(bt, Assert.Single(copy.UnplacedTowns!));
        Assert.Equal(back.ComputeHash(), copy.ComputeHash());
    }

    [SkippableFact]
    public void AStateWithoutUnplacedTownsSerialisesAsBefore()
    {
        var w = Start();
        Assert.Null(w.G.S.UnplacedTowns);
        Assert.DoesNotContain("UnplacedTowns", w.G.S.Serialize());
        Assert.DoesNotContain("\"Record\"", w.G.S.Serialize());
    }

    [SkippableFact]
    public void APlayerWhoIsOutReleasesHisUnplacedTowns()
    {
        var w = Start();
        var t = Siege(w, win: false);                               // PLAYER_2 keeps it
        w.G.ScriptEliminate(t.Owner);
        Assert.Null(w.G.S.UnplacedTowns);
        Assert.Null(w.G.S.Town(-2));
    }
}
