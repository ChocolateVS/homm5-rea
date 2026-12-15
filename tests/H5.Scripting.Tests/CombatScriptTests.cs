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
}
