using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Adventure.State;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;
using H5.TestSupport;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// The script a battle carries (the combat's vf 0x28 = 00af1350: the defender side's, else the attacker's; a side's is its
/// monster's, its hero's — hero +0x1d8, SetHeroCombatScript — …), run by the combat session the battle opens, and the
/// campaign driver's regressions found with it.
/// </summary>
public class BattleCombatScriptTests
{
    static (Adventure.Engine.Adventure G, AdventureScripting H, string? Src) Start(string mapId)
    {
        var install = Require.Install(GameInstall.Locate());
        var fs = PakFileSystem.OpenInstall(install);
        var core = GameDatabase.Load(fs);
        var db = AdventureDb.Load(core, fs);
        var loader = new MapLoader(core, fs);
        var files = Require.Found(MapCatalog.Find(fs, install, mapId), mapId).Open(fs);
        var map = loader.Load(files);
        var g = Adventure.Engine.Adventure.NewGame(db, map, GameSetup.SinglePlayer(map, 1, -1, 1, campaign: true)).Game;
        var h = AdventureScripting.Create(g, files, new EnumTables(fs), loader.Catalog);
        h.SegmentsPerCommand = 2;
        h.AutoAnswerUi = true;
        string? src = map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b) ? ScriptText.FromBytes(b) : null;
        h.Start(map.ScriptPath, src);
        return (g, h, src);
    }

    static HeroState HumanHero(Adventure.Engine.Adventure g) => g.S.Heroes.First(x => x.Alive && g.Player(x.Owner) is { Human: true });

    /// <summary>A monster's CombatScript (the prologue's peasants) is the script of a battle against it.</summary>
    [SkippableFact]
    public void AMonsterBattleRunsTheMonstersCombatScript()
    {
        var (g, h, _) = Start("A2C0M0");
        var monster = Require.Found(g.Map.Objects.FirstOrDefault(o => o.Kind == ObjectKind.Monster && h.Data.CombatScripts.TryGetValue(o.Uid, out var p) && p.Contains("CombatVSPeasants")), "a peasant stack with its combat script");
        g.S.Battle = new PendingBattle { AttackerHero = HumanHero(g).Id, DefenderObject = monster.Index, Where = monster.Pos };
        Assert.EndsWith("A2C0M0_CombatVSPeasants.(Script).xdb", h.BattleScript());
        var cs = h.CreateCombatScripts(new H5.Combat.Battle(g.Core, g.CreatePendingBattle(1, simulated: true)));
        Assert.Contains("Combat script started...", cs.Log);   // the first line of A2C0M0_CombatVsPeasants.lua
    }

    /// <summary>
    /// MMH C2M2: Agrael's map object carries CombatScript VS_Veyer; when Veyer attacks him the defender's script runs (it
    /// sets C2M2_VeyerDefeated, which the map's StartCutscene waits for). ResetHeroCombatScript leaves the hero none.
    /// </summary>
    [SkippableFact]
    public void TheDefendingHerosMapCombatScriptIsTheBattles()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, h, _) = Start("Maps/Scenario/C2M2/C2M2.xdb");
        var agrael = g.HeroByName("Agrael")!;
        var veyer = Require.Found(g.HeroByName("Veyer"), "Veyer");
        g.S.Battle = new PendingBattle { AttackerHero = veyer.Id, DefenderHero = agrael.Id, Where = agrael.Pos };
        Assert.EndsWith("CombatSceipt_VS_Veyer.xdb", h.BattleScript());
        var cs = h.CreateCombatScripts(new H5.Combat.Battle(g.Core, g.CreatePendingBattle(1, simulated: true)));
        Assert.True(cs.L.GetGlobal("AgraelDefeated").IsFunction);
        h.L.DoString("ResetHeroCombatScript('Agrael')", "test");
        Assert.Null(h.BattleScript());
        h.L.DoString("SetHeroCombatScript('Agrael', '/Maps/Scenario/C2M2/NoSuchScript.xdb#xpointer(/Script)')", "test");
        Assert.Contains(h.Errors, e => e.Contains("Script \"/Maps/Scenario/C2M2/NoSuchScript.xdb#xpointer(/Script)\" is not exists"));
    }

    /// <summary>
    /// EnableAutoFinish(nil) and Break (CCombat +0x144 read by the end check 00af4f40; CCloseCombat 004e0f10): MMH C2M2's
    /// final battle goes on after an army is gone, CombatSceipt_VS_Veyer sets C2M2_VeyerDefeated and breaks the combat —
    /// it closes without a winner and nothing is written back to the map.
    /// </summary>
    [SkippableFact]
    public void ABrokenCombatLeavesNoResult()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, h, _) = Start("Maps/Scenario/C2M2/C2M2.xdb");
        var agrael = g.HeroByName("Agrael")!;
        var veyer = Require.Found(g.HeroByName("Veyer"), "Veyer");
        g.S.Battle = new PendingBattle { AttackerHero = veyer.Id, DefenderHero = agrael.Id, Where = agrael.Pos };
        H5.Combat.Battle? fought = null;
        g.BattleScripts = b => { var cs = h.CreateCombatScripts(b); cs.SegmentsPerCommand = 1; fought = b; return cs; };
        var before = (agrael.Army.Live().Sum(s => s.Count), veyer.Army.Live().Sum(s => s.Count));
        var cmd = QuickCombat.Resolve(g, 7, null);
        Assert.False(fought!.AutoFinish);
        Assert.Equal(H5.Combat.Battle.BreakReason, fought.State.EndReason);
        Assert.Null(fought.State.Winner);
        Assert.Contains(0, new[] { 0, 1 }.Select(side => fought.State.Units.Count(u => u.Alive && u.Side == side && u.Kind == H5.Combat.UnitKind.Creature)));
        Assert.Equal("1", h.World.GameVars.GetValueOrDefault("C2M2_VeyerDefeated"));
        Assert.True(g.Apply(cmd with { Player = g.Current.Index }).Ok);
        Assert.Null(g.S.Battle);
        Assert.True(agrael.Alive && veyer.Alive);
        Assert.Equal(before, (agrael.Army.Live().Sum(s => s.Count), veyer.Army.Live().Sum(s => s.Count)));
    }

    /// <summary>MMH C5M1: the driver no longer walks through `player_fail2` (its enter trigger calls Loose) on day 1.</summary>
    [SkippableFact]
    public void TheDriverKeepsOutOfALosingRegion()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, h, src) = Start("Maps/Scenario/C5M1/C5M1.xdb");
        var r = new MissionDriver(g, h, src) { MaxDays = 2 }.Run();
        Assert.NotEqual(MissionDriver.Outcome.Lost, r.Outcome);
    }

    /// <summary>
    /// MMH C1M5: the player's Godric is an object of the map's list written in a file of its own
    /// (<c>&lt;Item href="Godric.xdb#xpointer(/AdvMapHero)"/&gt;</c>); he is placed, so the player is not out on day 1.
    /// </summary>
    [SkippableFact]
    public void AnObjectInAFileOfItsOwnIsPlaced()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, _, _) = Start("Maps/Scenario/C1M5/C1M5.xdb");
        var godric = Require.Found(g.HeroByName("Godric"), "Godric");
        Assert.True(godric.Alive);
        Assert.Equal(new Tile(6, 52, 0), godric.Pos);
        Assert.False(g.S.Finished);
    }

    /// <summary>
    /// MMH C1M5: the prison's prisoner is an href to an AdvMapHero record in a file of its own
    /// (<c>&lt;PrisonedHero href="Isabell.xdb#xpointer(/AdvMapHero)"/&gt;</c>); the prison holds Isabell.
    /// </summary>
    [SkippableFact]
    public void APrisonerInAFileOfItsOwnIsHeld()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, _, _) = Start("Maps/Scenario/C1M5/C1M5.xdb");
        Assert.Contains(g.Map.Objects, o => o.Kind == ObjectKind.Prison && o.Hero?.Shared?.Id == "Isabell");
    }

    /// <summary>
    /// MMH A1C2M1: prim2 waits for GetHeroCreatures("Wulfstan", CREATURE_STOUT_DEFENDER) &gt;= 300; the driver builds the
    /// dwelling, walks Wulfstan into the town and hires them, and the mission is won.
    /// </summary>
    [SkippableFact]
    public void TheDriverHiresTheCreaturesAGoalAsksFor()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, h, src) = Start("Maps/Scenario/A1C2M1/map.xdb");
        var r = new MissionDriver(g, h, src) { MaxDays = 6 }.Run();
        Assert.Equal(MissionDriver.Outcome.Won, r.Outcome);
    }

    /// <summary>
    /// MMH C6M1: ZehirGettingLevel waits for GetHeroLevel("Zehir") == 10 exactly; the driver answers one level-up box at a
    /// time with script time between them (the exe rolls each level after the previous choice, 00b575d0), so the poll
    /// sees level 10 and the mission is won.
    /// </summary>
    [SkippableFact]
    public void C6M1SeesEveryLevel()
    {
        Require.Mmh55("the HoMM V campaigns");
        var (g, h, src) = Start("Maps/Scenario/C6M1/C6M1.xdb");
        var r = new MissionDriver(g, h, src) { MaxDays = 10 }.Run();
        Assert.Equal(MissionDriver.Outcome.Won, r.Outcome);
    }

    /// <summary>
    /// Stock A2C3M4: the driver's army stays at most 3000 a stack (a ×100 on every new creature set grew 120 000 Storm
    /// Lords whose battle with two hounds ran to the command limit and counted as lost); the mission is won.
    /// </summary>
    [SkippableFact]
    public void A2C3M4CanBeWon()
    {
        var (g, h, src) = Start("A2C3M4");
        var r = new MissionDriver(g, h, src) { MaxDays = 30 }.Run();
        Assert.Equal(MissionDriver.Outcome.Won, r.Outcome);
    }
}
