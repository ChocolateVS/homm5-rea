using H5.Scripting.Runtime;
using Xunit;

namespace H5.Scripting.Tests;

/// <summary>The console command line (CWindowConsole 0x00d06a80 → 0x00c125f0, variables 0x00c11fa0).</summary>
[Collection("GameConsole")]
public class GameConsoleTests
{
    /// <summary>The lines one console command prints. Captured from this thread only: the buffer is global and
    /// script tests in other (parallel) collections print into it too, and it is capped at MaxLines, so a slice of
    /// GameConsole.Lines by count could pick up foreign lines or lose ours.</summary>
    internal static List<string> Run(string line)
    {
        var o = new List<string>();
        int thread = Environment.CurrentManagedThreadId;
        void On(string s) { if (Environment.CurrentManagedThreadId == thread) o.Add(s); }
        GameConsole.LineAdded += On;
        try { GameConsole.Run(line); }
        finally { GameConsole.LineAdded -= On; }
        return o;
    }

    [Fact]
    public void UnknownNamesAndVariables()
    {
        var o = Run("no_such_command_h5t 1");
        Assert.Contains("Unknown command name'no_such_command_h5t'", o);
        Assert.Contains("Type 'help' to list available commands.", o);
        Run("setvar h5t_console_var = 2.5");
        Assert.Contains("h5t_console_var string = '2.5' float = '2.5'", Run("h5t_console_var"));
        Run("h5t_console_var 7 // comment");
        Assert.Equal("7", BaseLibrary.ConsoleVar("h5t_console_var"));
        Run("alias h5t_alias = setvar h5t_console_var = 9");
        Run("h5t_alias");
        Assert.Equal("9", BaseLibrary.ConsoleVar("h5t_console_var"));
    }

    [Fact]
    public void AtLinesGoToTheAdventureScript()
    {
        string? ran = null;
        var old = GameConsole.AdventureScript;
        GameConsole.AdventureScript = code => { ran = code; return true; };
        try { Run("@H55_FixAI()"); }
        finally { GameConsole.AdventureScript = old; }
        Assert.Equal("H55_FixAI()", ran);
    }

    [Fact]
    public void MaxHeroesPerAiCapsComputerPlayersOnly()
    {
        try
        {
            Run("setvar max_heroes_per_ai = 3");
            Assert.Equal(3, H5.Adventure.Engine.Adventure.ConsoleMaxHeroesPerAi);
            var game = new H5.Adventure.Engine.Adventure(null!, null!, new H5.Adventure.State.AdvState());
            Assert.Equal(3, game.MaxHeroesFor(new H5.Adventure.State.PlayerState { Human = false }));
            Assert.Equal(8, game.MaxHeroesFor(new H5.Adventure.State.PlayerState { Human = true }));
            Run("setvar max_heroes_per_ai = 9");
            Assert.Equal(8, game.MaxHeroesFor(new H5.Adventure.State.PlayerState { Human = false }));
        }
        finally { Run("setvar max_heroes_per_ai = 0"); }
    }
}

/// <summary>MMH55's troubleshooting commands typed as console script lines run in the map's script engine.</summary>
[Collection("GameConsole")]
public class Mmh55ConsoleTests(Mmh55Install m) : IClassFixture<Mmh55Install>
{
    [Fact]
    public void FixAiFromTheConsole()
    {
        if (!m.Present) return;
        var (_, host) = m.Start("Maps/Multiplayer/A2M1", noMapScriptCheck: true);
        // H55-Core.lua line 86: the start-up sets the console password (one human: not disabled again).
        Assert.Equal("schwinge-des-todes", BaseLibrary.ConsoleVar("dev_console_password"));
        var old = GameConsole.AdventureScript;
        GameConsole.AdventureScript = code => host.L.DoString(code, "console");
        List<string> o;
        try { o = GameConsoleTests.Run("@H55_FixAI()"); }
        finally { GameConsole.AdventureScript = old; }
        Assert.Equal(1, host.L.GetGlobal("H55_ForceAIFix").N);
        Assert.Contains("H55 Tomorrow AI will try to find target.", o);
    }
}
