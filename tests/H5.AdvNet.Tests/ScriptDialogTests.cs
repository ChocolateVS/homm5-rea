using H5.AdvNet;
using Xunit;

namespace H5.AdvNet.Tests;

/// <summary>
/// Map-script message / question boxes in network games go to the players their filter names (00a7d2c0 / 0098f440),
/// each answer runs the callback on the host (CRunScriptCallbackCmd), and the other players are not asked
/// (see <see cref="ScriptDialogRouter"/>).
/// </summary>
public class ScriptDialogTests
{
    const string Text = "/UI/AdventureScreen/EnemyTurnBox/SimultaneousTurnsFinishedText.txt";

    static Harness Game()
    {
        var h = new Harness(2, s => s.ScriptsOnEveryMap = true);
        Assert.True(h.Session.ScriptsRunning);
        h.Session.Scripts!.L.DoString("H55T_YES = 0; H55T_NO = 0; function H55T_Y() H55T_YES = H55T_YES + 1; end; function H55T_N() H55T_NO = H55T_NO + 1; end;", "test");
        return h;
    }

    static double Global(Harness h, string name) => h.Session.Scripts!.L.GetGlobal(name).N;

    [Fact]
    public void QuestionForOnePlayerIsAskedOnlyThereAndItsAnswerRunsTheCallback()
    {
        var h = Game();
        int p0 = h.Clients[0].MyPlayer;
        h.Session.Scripts!.L.DoString($"QuestionBoxForPlayers({1 << p0}, \"{Text}\", \"H55T_Y\", \"H55T_N\");", "test");
        Assert.True(h.Send(0, AdvNetCommands.Chat("hi")));
        var d = Assert.Single(h.Clients[0].ScriptDialogs);
        Assert.Equal("question_box", d.Kind);
        Assert.False(string.IsNullOrWhiteSpace(d.Text));
        Assert.Empty(h.Clients[1].ScriptDialogs);
        // The other player cannot answer it.
        Assert.False(h.Send(1, AdvNetCommands.ScriptAnswer(d.Id, true)));
        Assert.True(h.Send(0, AdvNetCommands.ScriptAnswer(d.Id, false)));
        Assert.Equal((0.0, 1.0), (Global(h, "H55T_YES"), Global(h, "H55T_NO")));
        Assert.Empty(h.Clients[0].ScriptDialogs);
        Assert.Empty(h.Session.Scripts.World.PendingUi);
        Assert.False(h.Send(0, AdvNetCommands.ScriptAnswer(d.Id, true)));
    }

    [Fact]
    public void FilterZeroAsksEveryHumanAndEachAnswerRunsTheCallback()
    {
        var h = Game();
        h.Session.Scripts!.L.DoString($"QuestionBox(\"{Text}\", \"H55T_Y\", \"H55T_N\");", "test");
        Assert.True(h.Send(0, AdvNetCommands.Chat("hi")));
        var d = Assert.Single(h.Clients[0].ScriptDialogs);
        Assert.Equal(d.Id, Assert.Single(h.Clients[1].ScriptDialogs).Id);
        Assert.True(h.Send(1, AdvNetCommands.ScriptAnswer(d.Id, true)));
        Assert.Equal(1.0, Global(h, "H55T_YES"));
        Assert.Empty(h.Clients[1].ScriptDialogs);
        Assert.Single(h.Clients[0].ScriptDialogs);
        Assert.True(h.Send(0, AdvNetCommands.ScriptAnswer(d.Id, true)));
        Assert.Equal(2.0, Global(h, "H55T_YES"));
        Assert.Empty(h.Session.Scripts.World.PendingUi);
    }

    [Fact]
    public void DialogForComputerPlayersOnlyIsDropped()
    {
        var h = Game();
        var ai = h.Session.Scripts!.Game.S.Players.FirstOrDefault(p => !p.Human && p.Alive);
        if (ai == null) return;
        h.Session.Scripts.L.DoString($"MessageBoxForPlayers({1 << ai.Index}, \"{Text}\", \"H55T_Y\");", "test");
        Assert.True(h.Send(0, AdvNetCommands.Chat("hi")));
        Assert.Empty(h.Clients[0].ScriptDialogs);
        Assert.Empty(h.Clients[1].ScriptDialogs);
        Assert.Empty(h.Session.Scripts.World.PendingUi);
        Assert.Equal(0.0, Global(h, "H55T_YES"));
    }

    /// <summary>
    /// The exe runs a box's callback text as the chunk "%s(%d,%d)" (0060cd10 / 0060ce60; network 0098dd80): a function
    /// name gets (the answering player's id, -1 for a question), and a text that is itself a call has its result called
    /// with them — advmap-startup.lua's SyncCommand passes 'MakeSyncCommandCallback(n)', which returns the function.
    /// </summary>
    [Fact]
    public void CallbackTextIsRunWithTheAnsweringPlayerAndTheDialogNumber()
    {
        var h = Game();
        h.Session.Scripts!.L.DoString(
            "H55T_P = 0; H55T_M = 0; H55T_MADE = 0; function H55T_A(p, n) H55T_P = p; H55T_M = n; end; " +
            "function H55T_Make(k) return function(p, n) H55T_MADE = %k * 100 + p; H55T_M = n; end; end;", "test");
        h.Session.Scripts.L.DoString($"QuestionBox(\"{Text}\", \"H55T_A\", \"H55T_Make(7)\");", "test");
        Assert.True(h.Send(0, AdvNetCommands.Chat("hi")));
        var d = Assert.Single(h.Clients[1].ScriptDialogs);
        Assert.True(h.Send(1, AdvNetCommands.ScriptAnswer(d.Id, true)));
        Assert.Equal((h.Clients[1].MyPlayer + 1.0, -1.0), (Global(h, "H55T_P"), Global(h, "H55T_M")));
        h.Session.Scripts.L.DoString("H55T_M = 0;", "test");
        Assert.True(h.Send(0, AdvNetCommands.ScriptAnswer(d.Id, false)));
        Assert.Equal((700.0 + h.Clients[0].MyPlayer + 1, -1.0), (Global(h, "H55T_MADE"), Global(h, "H55T_M")));
        Assert.Empty(h.Session.Scripts.World.PendingUi);
    }
}
