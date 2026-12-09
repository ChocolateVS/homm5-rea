using H5.Adventure.Data;
using H5.Adventure.Engine;
using H5.Adventure.Map;
using H5.Core.Data;
using H5.Core.IO;
using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>
/// Campaign missions played to their end headless (<see cref="MissionDriver"/>; the whole set: `h5tool campaign-complete`).
/// Runs on the located install (stock 3.1 or MMH55 5.5).
/// </summary>
public class CampaignCompletionTests
{
    static (Adventure.Engine.Adventure G, AdventureScripting H, string? Src) Start(string mapId)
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
        h.SegmentsPerCommand = 2;
        h.AutoAnswerUi = true;   // the dialog scenes and message boxes are answered (h5tool campaign-complete does the same)
        string? src = map.ScriptPath != null && files.TryReadAllBytes(map.ScriptPath, out var b) ? ScriptText.FromBytes(b) : null;
        h.Start(map.ScriptPath, src);
        return (g, h, src);
    }

    /// <summary>
    /// The Tribes of the East prologue: its objectives are MANUAL, driven by the map script (captures, joined creatures,
    /// script-blocked scenes that walk Quroq with MoveHeroRealTime); the script's Win() ends it.
    /// </summary>
    [Fact]
    public void PrologueA2C0M1CanBeWon()
    {
        var (g, h, src) = Start("A2C0M0");
        var r = new MissionDriver(g, h, src) { MaxDays = 60 }.Run();
        Assert.Equal(MissionDriver.Outcome.Won, r.Outcome);
        Assert.DoesNotContain(h.Errors, e => e.Contains("is not a function"));
    }

    /// <summary>
    /// A hero's open level-up (or join / flee choice, battle result) is answered while a script blocks the game:
    /// BlockGame (00607cf0) stops moving heroes and the interface, it does not refuse commands; a refused level-up kept
    /// the hero's level-up open, which refuses the blocking script's own MoveHeroRealTime, and the game stayed blocked.
    /// </summary>
    [Fact]
    public void AnOpenLevelUpIsAnsweredWhileTheGameIsBlocked()
    {
        var (g, h, _) = Start("A2C0M0");
        var hero = g.S.Heroes.First(x => x.Alive && g.Player(x.Owner) is { Human: true });
        h.L.DoString($"BlockGame(); ChangeHeroStat('{hero.DefId}', STAT_EXPERIENCE, 5000)", "test");
        Assert.True(h.World.GameBlocked);
        Assert.NotEmpty(hero.PendingLevelUps);
        Assert.True(h.Apply(new ChooseLevelUpCmd(hero.Id, 0) { Player = hero.Owner }).Ok);
        Assert.False(h.Apply(new EndTurnCmd { Player = hero.Owner }).Ok);
    }
}
