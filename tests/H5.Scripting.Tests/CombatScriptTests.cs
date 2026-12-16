using System.Text;
using H5.Combat;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;

namespace H5.Scripting.Tests;

public sealed class ScriptDataFixture
{
    public PakFileSystem Fs { get; } = PakFileSystem.OpenInstall(GameInstall.Locate());
    readonly Lazy<GameDatabase> _db;
    readonly Lazy<EnumTables> _ids;
    public ScriptDataFixture()
    {
        _db = new(() => GameDatabase.Load(Fs));
        _ids = new(() => new EnumTables(Fs));
    }
    public GameDatabase Db => _db.Value;
    public EnumTables Ids => _ids.Value;
}

[CollectionDefinition("scriptdata")]
public sealed class ScriptDataCollection : ICollectionFixture<ScriptDataFixture> { }

/// <summary>Combat script session as the combat screen creates it (FUN_0054c2f0 → FUN_0053e810), docs/mmh55/SCRIPTS.md §1.</summary>
[Collection("scriptdata")]
public class CombatScriptTests(ScriptDataFixture f)
{
    CombatScripting Session(Battle b, string startup, string? script = null)
    {
        byte[]? Read(string p) => p == "scripts/combat-startup.lua" ? Encoding.ASCII.GetBytes(startup) : null;
        var cs = new CombatScripting(f.Db, b, f.Ids, Read);
        cs.Load(script == null ? null : "test.lua", script);
        return cs;
    }

    [Fact]
    public void ScriptsOnlyOutsideMultiplayerAndHotseat()
    {
        Assert.True(CombatScripting.ScriptsAllowed(false, false));
        Assert.False(CombatScripting.ScriptsAllowed(true, false));
        Assert.False(CombatScripting.ScriptsAllowed(false, true));
    }

    [Fact]
    public void SchedulerPassRunsBetweenAliasesAndTheCombatScript()
    {
        var b = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 1, 3));
        b.Begin();
        // A thread started by combat-startup.lua runs its first slice in the pass FUN_0053e810 makes (engine vf8)
        // before the battle's own script text.
        var cs = Session(b, @"
            order = ''
            function createCombatAliases() order = order .. 'A' end
            startThread(function() order = order .. 'T' end)", "order = order .. 'S'");
        Assert.Equal("ATS", cs.L.GetGlobal("order").Str);
    }

    [Fact]
    public void ScriptCellsAreTheArenaGridWithItsMargin()
    {
        // exe: combat vf 0x44 (00af1450) sizes a normal arena 16×12 (the 12×10 field plus 2 columns each side and a row
        // above and below) and AddCreature checks against it; a unit's cell is its footprint's maximum corner (00a6a040).
        var b = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 1, 3));
        b.Begin();
        var cs = Session(b, "");
        Assert.True(cs.L.DoString("AddCreature(1, 1, 5, 10, 6, nil, 'probe') px, py = GetUnitPosition('probe')", "t"));
        Assert.Equal(10, (int)cs.L.GetGlobal("px").N);
        Assert.Equal(6, (int)cs.L.GetGlobal("py").N);
        Assert.Contains(b.State.Units, u => u.Side == 1 && u.Count == 5 && u.Pos == new Cell(10 - 2, 6 - 1));
        // x = 15 is the margin's last column: a valid cell for the check (MMH55 C3M5 places reinforcements there).
        cs.L.DoString("AddCreature(1, 1, 7, 15, 0)", "t");
        Assert.DoesNotContain(cs.Errors, e => e.Contains("Invalid cell"));
        cs.L.DoString("AddCreature(1, 1, 7, 16, 0)", "t");
        Assert.Contains(cs.Errors, e => e.Contains("Invalid cell (16,0)"));
    }

    [Fact]
    public void ScriptCommandsReachTheClientAsBattleEvents()
    {
        var b = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 1, 3));
        var opening = b.Begin();
        var cs = Session(b, "");
        ((IBattleScriptSession)cs).Begun(opening);
        for (int i = 0; i < 20 && !(b.State.Phase == BattlePhase.Combat && b.State.Active is int a && !Actor.IsHero(a)); i++)
        {
            if (b.State.Phase == BattlePhase.Tactics) cs.Apply(new EndTacticsCmd { Side = b.State.TacticsDone[0] ? 1 : 0 });
            else cs.Apply(new WaitCmd(b.State.Active!.Value) { Side = b.SideToAct ?? 0 });
        }
        Assert.True(cs.L.DoString("commandDefend(combatReadyPerson())", "t"));
        // The script's command was applied; its events wait for the screen to animate them.
        Assert.NotEmpty(cs.TakeScriptEvents());
        Assert.Empty(cs.TakeScriptEvents());
    }

    [Fact]
    public void CommandsFillTheUnitsAtbUnlessTheLastArgumentIsSet()
    {
        // CCombatArenaImpl vf 0x2c (0x00566090): CSetATBValue(unit, 1.0) is posted first unless the bool is true.
        var b = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 1, 3));
        var opening = b.Begin();
        var cs = Session(b, "");
        ((IBattleScriptSession)cs).Begun(opening);
        var units = b.State.Units.Where(u => u.Alive && u.Kind == UnitKind.Creature && u.Id != b.State.Active).Take(2).ToList();
        foreach (var u in units) u.Atb = 0.25;
        Assert.True(cs.L.DoString($"commandDefend('{cs.NameOf(units[0])}', 1) commandDefend('{cs.NameOf(units[1])}')", "t"));
        Assert.Equal(0.25, units[0].Atb);
        Assert.Equal(1.0, units[1].Atb);
    }
    [Fact]
    public void ScriptCastsNeedNotBeTheCastersTurn()
    {
        // UnitCastAimedSpell 0x0056a080 → FUN_00566940 → FUN_00982010 / cast command 004e0c20: no turn check. MMH55's
        // C55_FreeSpell casts SPELL_VAMPIRISM (#278) for the hero while another unit moves.
        var b = new Battle(f.Db, BattleSetup.CreateDuel(f.Db, 0, 1, 3));
        var opening = b.Begin();
        var cs = Session(b, "");
        ((IBattleScriptSession)cs).Begun(opening);
        for (int i = 0; i < 20 && b.State.Phase == BattlePhase.Tactics; i++) cs.Apply(new EndTacticsCmd { Side = b.State.TacticsDone[0] ? 1 : 0 });
        var h = b.State.Heroes[0];
        if (!h.Spells.Contains("SPELL_VAMPIRISM")) h.Spells.Add("SPELL_VAMPIRISM");
        h.Mana = 50;
        Assert.NotEqual(Actor.Hero(0), b.State.Active);
        var u = b.State.Units.First(x => x.Alive && x.Kind == UnitKind.Creature && x.Side == 0);
        string hero = h.HeroId.Length > 0 ? h.HeroId : "hero:0";
        Assert.True(cs.L.DoString($"UnitCastAimedSpell('{hero}', 278, '{cs.NameOf(u)}')", "t"));
        Assert.DoesNotContain(cs.Errors, e => e.Contains("can`t cast"));
        Assert.True(h.Mana < 50);
    }

    /// <summary>
    /// Fortifications are units of the defender's army (GetUnits 00567c70, filter 0056f440 = unit vf 0x84): C6M5's
    /// sovereign_*.lua takes GetDefenderBuilding(BUILDING_MAGIC_WALL) of the FinalCombat arena and ends the battle in
    /// DefenderBuildingDeath; the MAGIC_WALL is a catapult target (building vf 0x10 = 00bfc9d0: every type but GATE, the
    /// side towers and MOAT) aimed at its anchor (no blocked tiles).
    /// </summary>
    [Fact]
    public void TheMagicWallIsAScriptBuildingWhoseFallReachesDefenderBuildingDeath()
    {
        var key = f.Db.ArenaTownCombatKey("/Arenas/CombatArena/FinalCombat/FinalCombat.(AdvMapTownCombat).xdb#xpointer(/AdvMapTownCombat)");
        Assert.NotNull(key);
        var attacker = ArmySetup.FromHero(f.Db.DuelPresets[0].Hero);
        var defender = new ArmySetup { Army = { new ArmySlot("CREATURE_IMP", 10) } };
        var s = BattleSetup.Create(f.Db, attacker, defender, 5, skipTactics: true,
            siege: new SiegeSetup { Town = "TOWN_NO_TYPE", FortLevel = 1, Arena = key });
        var b = new Battle(f.Db, s);
        var startup = Encoding.UTF8.GetString(f.Fs.ReadAllBytes("scripts/combat-startup.lua"));
        var cs = Session(b, startup, """
            shield = GetDefenderBuilding(BUILDING_MAGIC_WALL)
            fallen = nil
            function DefenderBuildingDeath(name) if name == shield then fallen = name end end
            """);
        Assert.True(cs.L.GetGlobal("shield").IsString);
        var wall = Assert.Single(s.Siege!.Buildings);
        Assert.Contains(wall, b.CatapultTargets());
        Assert.True(cs.L.DoString("t = GetUnitType(shield) s = GetUnitSide(shield) k = GetBuildingType(shield)", "t"));
        Assert.Equal(3, (int)cs.L.GetGlobal("t").N);
        Assert.Equal(1, (int)cs.L.GetGlobal("s").N);
        Assert.Equal(7, (int)cs.L.GetGlobal("k").N);
        b.Begin();
        var catapult = s.Units.Single(u => u.CreatureId == "WAR_MACHINE_CATAPULT");
        for (int i = 0; i < 200 && !wall.Destroyed; i++)
        {
            s.Active = catapult.Id;
            var r = cs.Apply(new UseAbilityCmd(catapult.Id, "CATAPULT_SHOT", null, wall.AimCell) { Side = 0 });
            Assert.True(r.Ok, r.Error);
        }
        Assert.True(wall.Destroyed);
        Assert.True(cs.L.GetGlobal("fallen").IsString);
        Assert.True(cs.L.DoString("n = table.length(GetDefenderBuildings())", "t"));
        Assert.Equal(0, (int)cs.L.GetGlobal("n").N);
    }
}
