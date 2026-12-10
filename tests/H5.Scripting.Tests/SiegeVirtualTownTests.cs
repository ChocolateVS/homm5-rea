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
/// SiegeTown with a database AdvMapTown reference (005d4460 → CAttackVirtualHeroExCmd, execute 00433a30 → the map-object
/// factory 0041d360 → the common attack 00433440): a town built from the record for this attack, with the record's
/// GarrisonHero. C6M5 (Ur-Hekal.xdb, garrison hero Biara.xdb) ships with the MMH55 data set only: on stock data the
/// tests are skipped (Require.Found).
/// </summary>
public class SiegeVirtualTownTests
{
    const string Record = "/Maps/Scenario/C6M5/Ur-Hekal.xdb#xpointer(/AdvMapTown)";

    static (Adventure.Engine.Adventure G, AdventureScripting H) Start()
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
        h.Start(null, null);   // the natives without the map's own script
        return (g, h);
    }

    static int Num(AdventureScripting h, string global) => h.L.GetGlobal(global).TryToNumber(out var n) ? (int)n : int.MinValue;

    [SkippableFact]
    public void ATownRecordIsBesiegedWithItsGarrisonHeroAndItsCaptureTriggerRuns()
    {
        var (g, h) = Start();
        var godric = g.HeroByName("Godric")!;
        int towns = g.S.Towns.Count, heroes = g.S.Heroes.Count, objects = g.Map.Objects.Count;
        int errors = h.Errors.Count;
        h.L.DoString("function fight_heam(old, new, hero, name) vt_old, vt_new, vt_hero = old, new, hero end", "test");
        // The garrison hero joins his owner for the battle and leaves him when he falls (004fea50 / 004fe000).
        h.L.DoString("function vt_add(hero) vt_added = hero end function vt_rem(hero, killer) vt_removed, vt_killer, vt_order = hero, killer, vt_old end " +
            "Trigger(PLAYER_ADD_HERO_TRIGGER, PLAYER_2, 'vt_add') Trigger(PLAYER_REMOVE_HERO_TRIGGER, PLAYER_2, 'vt_rem')", "test");
        h.L.DoString($"SiegeTown('Godric', '{Record}')", "test");
        Assert.Equal(errors, h.Errors.Count);
        Assert.Equal("Biara", h.L.GetGlobal("vt_added").ToString());
        Assert.True(h.L.GetGlobal("vt_removed").IsNil);

        var pb = g.S.Battle;
        Assert.NotNull(pb);
        Assert.Equal(godric.Id, pb!.AttackerHero);
        Assert.Equal(-1, pb.DefenderHero);
        Assert.Equal(-1, pb.DefenderObject);
        Assert.NotNull(pb.VirtualTown);
        Assert.Equal("TOWN_INFERNO", pb.VirtualTown!.Type);
        Assert.Equal(1, pb.VirtualTown.Owner);                       // PlayerID PLAYER_2
        Assert.Equal(3, pb.VirtualTown.Level("TB_FORT"));            // BLD_UPG_5 capped at the data's maximum
        Assert.NotNull(pb.VirtualHero);
        Assert.Equal("Biara", pb.VirtualHero!.DefId);
        Assert.Equal(1, pb.VirtualHero.Owner);
        Assert.Equal(40, pb.VirtualHero.SpellPower);
        Assert.Equal(new[] { ("CREATURE_IMP", 100) }, pb.DefenderArmy.Select(s => (s.Creature, s.Count)).ToArray());
        // The town and its hero are on no list and no map cell.
        Assert.Equal(towns, g.S.Towns.Count);
        Assert.Equal(heroes, g.S.Heroes.Count);
        Assert.Equal(objects, g.Map.Objects.Count);
        Assert.Equal(1, g.BattleSideOwner(pb, 1));

        // The battle is a siege of that town against that hero.
        var battle = g.CreatePendingBattle(5);
        Assert.NotNull(battle.Siege);
        Assert.NotNull(battle.Heroes[1]);

        long exp = godric.Experience;
        Assert.True(h.Apply(new ResolveBattleCmd(0, godric.Army.ToSlots(), new List<ArmySlot>()) { Player = godric.Owner }).Ok);
        Assert.Null(g.S.Battle);
        Assert.True(godric.Experience >= exp + 500);
        Assert.Equal(towns, g.S.Towns.Count);
        Assert.Equal(heroes, g.S.Heroes.Count);
        // The record's CaptureTrigger ("fight_heam") got the capture's arguments.
        Assert.Equal(2, Num(h, "vt_old"));
        Assert.Equal(godric.Owner + 1, Num(h, "vt_new"));
        Assert.Equal("Godric", h.L.GetGlobal("vt_hero").ToString());
        Assert.Equal("Biara", h.L.GetGlobal("vt_removed").ToString());
        Assert.Equal("Godric", h.L.GetGlobal("vt_killer").ToString());
        Assert.True(h.L.GetGlobal("vt_order").IsNil);   // told before the town's capture
    }

    [SkippableFact]
    public void ALostSiegeOfATownRecordLeavesNoMapTownAndKeepsItsGarrisonHero()
    {
        var (g, h) = Start();
        var godric = g.HeroByName("Godric")!;
        int towns = g.S.Towns.Count, heroes = g.S.Heroes.Count(x => x.Alive);
        h.L.DoString("function fight_heam() vt_called = 1 end function vt_rem(hero) vt_removed = hero end Trigger(PLAYER_REMOVE_HERO_TRIGGER, PLAYER_2, 'vt_rem')", "test");
        h.L.DoString($"SiegeTown('Godric', '{Record}')", "test");
        var pb = g.S.Battle!;
        Assert.True(h.Apply(new ResolveBattleCmd(1, new List<ArmySlot>(), pb.DefenderArmy.Select(s => new ArmySlot(s.Creature, s.Count)).ToList()) { Player = godric.Owner }).Ok);
        Assert.Null(g.S.Battle);
        Assert.True(h.L.GetGlobal("vt_called").IsNil);
        Assert.True(h.L.GetGlobal("vt_removed").IsNil);
        Assert.Equal(towns, g.S.Towns.Count);
        // Godric is lost; Biara stays in the record town's garrison, now an unplaced town of PLAYER_2 (UnplacedTownTests).
        Assert.Equal(heroes, g.S.Heroes.Count(x => x.Alive));
        Assert.False(godric.Alive);
        Assert.Contains(g.S.Heroes, x => x.DefId == "Biara" && x.Alive && x.Garrisoned && x.InTown == -2);
    }

    [SkippableFact]
    public void TheTownArgumentErrorsFollowTheNative()
    {
        var (g, h) = Start();
        int errors = h.Errors.Count;
        h.L.DoString("SiegeTown('Godric', '')", "test");
        h.L.DoString("SiegeTown('Godric', '/Maps/Scenario/C6M5/NoSuchTown.xdb#xpointer(/AdvMapTown)')", "test");
        h.L.DoString("SiegeTown('Godric', '/Maps/Scenario/C6M5/Biara.xdb#xpointer(/AdvMapHero)')", "test");   // not an AdvMapTown
        var got = h.Errors.Skip(errors).ToList();
        Assert.Contains(got, e => e.Contains("Town name is not specified"));
        Assert.Contains(got, e => e.Contains("Town \"/Maps/Scenario/C6M5/NoSuchTown.xdb#xpointer(/AdvMapTown)\" is not exists"));
        Assert.Contains(got, e => e.Contains("Town \"/Maps/Scenario/C6M5/Biara.xdb#xpointer(/AdvMapHero)\" is not exists"));
        Assert.Null(g.S.Battle);
    }

    /// <summary>
    /// The shipped records' heroes (Ur-Hekal's Biara, Spes' Berein) are database heroes — their shared files are under
    /// MapObjects, which the catalogue scan reads — so nothing is added to the game's own hero table. A record hero the
    /// database does not have is defined in the running game only: its definition travels with the pending battle, and a
    /// game rebuilt from that state (a load, the net session's rebuild) has the hero again.
    /// </summary>
    [SkippableFact]
    public void ARecordHeroOutsideTheDatabaseSurvivesARebuildOfTheGame()
    {
        var (g, h) = Start();
        int own = g.Heroes.Own.Count;
        h.L.DoString($"SiegeTown('Godric', '{Record}')", "test");
        var pb = g.S.Battle!;
        Assert.Equal("Biara", pb.VirtualHero!.DefId);
        Assert.True(g.Core.Heroes.ContainsKey("Biara"));
        Assert.True(g.Core.Heroes.ContainsKey("Berein"));           // C6M3 Spes.xdb → markal.xdb → Necropolis/Berein
        Assert.Equal(own, g.Heroes.Own.Count);
        Assert.Null(pb.VirtualHeroDef);
        Assert.DoesNotContain("VirtualHeroDef", g.S.Serialize());

        // The same battle against a hero only this game defines.
        var def = new HeroDef { Id = "RecordOnlyHero", SourcePath = "maps/scenario/c6m5/recordonly.xdb", Name = "Record", Class = g.Core.Heroes["Biara"].Class, Town = "TOWN_INFERNO", Attack = 3 };
        pb.VirtualHero.DefId = def.Id;
        pb.VirtualHeroDef = def;
        var state = System.Text.Json.JsonSerializer.Deserialize<AdvState>(g.S.Serialize(), AdvState.Json)!;
        var rebuilt = new Adventure.Engine.Adventure(g.Db, g.Map, state);
        Assert.False(g.Core.Heroes.ContainsKey("RecordOnlyHero"));
        Assert.True(rebuilt.Heroes.TryGetValue("RecordOnlyHero", out var back));
        Assert.Equal(3, back!.Attack);
        Assert.Equal("RecordOnlyHero", rebuilt.BattleDefenderHero(rebuilt.S.Battle!)!.DefId);
    }
}
