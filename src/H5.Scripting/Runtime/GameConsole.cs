using System.Globalization;

namespace H5.Scripting.Runtime;

/// <summary>
/// The developer console's buffer and command line (H5_Game.exe CConsoleBuffer / CWindowConsole), shared by the console
/// window and consoleCmd.
///
/// A typed line (CWindowConsole run, 0x00d06a80) is routed by its first character: '@' sends the rest to buffer stream
/// 1 (the adventure-map script engine: MMH55's "@H55_FixAI()"), '#' to stream 0 and '$' to stream 0x15 (other script
/// contexts: no reader found — see Run), anything else is a console command (0x00c125f0): the words (0x00c10f00; a word "//" ends
/// the line), alias expansion, then the command / variable table (0x00bd1150). An unknown name prints
/// "Unknown command name'NAME'" and "Type 'help' to list available commands."; a command runs its handlers; a variable
/// without a value prints "NAME string = 'S' float = 'F'" (0x00c11fa0) and with one takes the first word.
/// Every line and every script print goes to the buffer (0x00bcec90), which also writes console.txt while
/// game_writelog is on.
/// </summary>
public static partial class GameConsole
{
    /// <summary>The console buffer's lines, oldest first (capped like a scroll-back).</summary>
    public static readonly List<string> Lines = new();
    public const int MaxLines = 2000;
    /// <summary>Raised for every new buffer line.</summary>
    public static event Action<string>? LineAdded;
    /// <summary>The adventure-map script engine of the running game (stream 1); null when none runs here.</summary>
    public static Func<string, bool>? AdventureScript;
    /// <summary>game_writelog's file (the exe opens bin/console.txt); null = not written.</summary>
    public static string? LogPath;

    static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Console commands with handlers (0x00c14340 registers help, exec, setvar, alias; 0x004968f0 the bindings).</summary>
    public static readonly string[] Commands = { "help", "exec", "setvar", "alias", "bind", "unbind", "bindsection" };

    /// <summary>The key-binding commands (bind / unbind / bindsection) for the input layer; null = ignored.</summary>
    public static Action<string>? BindingCommand;
    /// <summary>The combat screen's console commands (name lower-case, arguments); true = handled.</summary>
    public static Func<string, List<string>, bool>? CombatCommand;

    public static void Print(string line)
    {
        lock (Lines)
        {
            Lines.Add(line);
            if (Lines.Count > MaxLines) Lines.RemoveRange(0, Lines.Count - MaxLines);
        }
        if (LogPath != null && BaseLibrary.ConsoleVar("game_writelog") is { } w && w != "0" && w.Length > 0)
            try { File.AppendAllText(LogPath, line + Environment.NewLine); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        LineAdded?.Invoke(line);
    }

    /// <summary>A line typed into the console window (0x00d06a80).</summary>
    public static void Run(string line)
    {
        if (line.Length == 0) return;
        switch (line[0])
        {
            case '@':
                Print(line);
                if (AdventureScript?.Invoke(line[1..]) != true) Print("No script engine for this stream.");
                return;
            case '#':
            case '$':
                // Streams 0 / 0x15 (00bcf150 → 00bcedf0: the line is queued on the stream and handed to the stream's
                // listener objects, vf 0x1c). The only queue readers (pop 00bcef10) are on stream 1 (0054ad10,
                // 00603790, 0061d960, 006a4270) and stream 3 (00bcf010 from the console window 00d07a50); none reads
                // 0 or 0x15; where listener objects are added to a stream was not traced (GAP): no effect here.
                Print(line);
                return;
        }
        Print(line);
        Execute(line, 0);
    }

    /// <summary>The command interpreter (0x00c125f0).</summary>
    public static void Execute(string line, int depth = 0)
    {
        var words = Words(line);
        if (words.Count == 0) return;
        var name = words[0];
        if (depth < 16 && Aliases.TryGetValue(name, out var alias))
        {
            Execute(alias + (words.Count > 1 ? " " + string.Join(' ', words.Skip(1)) : ""), depth + 1);
            return;
        }
        switch (name.ToLowerInvariant())
        {
            case "setvar":
                BaseLibrary.ExecuteConsoleCommand(line);
                return;
            case "alias":
                if (words.Count >= 3) Aliases[words[1]] = string.Join(' ', words.Skip(words[2] == "=" ? 3 : 2));
                return;
            case "help":
                foreach (var c in Commands) Print(c);
                if (Adventure != null) foreach (var c in AdventureCommands) Print(c);
                return;
            case "exec":
                return;
            case "bind":
            case "unbind":
            case "bindsection":
                BindingCommand?.Invoke(line);
                return;
        }
        // The combat screen's commands (replay_save, 0053eda0; registered by 0054ba40 / 0054c2f0).
        if (CombatCommand?.Invoke(name.ToLowerInvariant(), words.Skip(1).ToList()) == true) return;
        // The adventure screen's developer / cheat commands (GameConsole.Cheats.cs).
        if (AdventureCommand(name.ToLowerInvariant(), words.Skip(1).ToList())) return;
        var value = BaseLibrary.ConsoleVar(name);
        if (value == null)
        {
            Print($"Unknown command name'{name}'");
            Print("Type 'help' to list available commands.");
            return;
        }
        if (words.Count == 1)
        {
            float f = float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            Print($"{name} string = '{value}' float = '{f.ToString("G6", CultureInfo.InvariantCulture)}'");
            return;
        }
        BaseLibrary.ExecuteConsoleCommand($"setvar {name} {words[1]}");
    }

    /// <summary>0x00c10f00: whitespace-separated words ('quoted' words keep their spaces); a word "//" ends the line.</summary>
    static List<string> Words(string line)
    {
        var res = new List<string>();
        int i = 0;
        while (i < line.Length)
        {
            while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
            if (i >= line.Length) break;
            int start = i;
            if (line[i] == '\'')
            {
                int e = line.IndexOf('\'', i + 1);
                if (e < 0) e = line.Length - 1;
                res.Add(line[start..(e + 1)]);
                i = e + 1;
                continue;
            }
            while (i < line.Length && !char.IsWhiteSpace(line[i])) i++;
            var w = line[start..i];
            if (w == "//") break;
            res.Add(w);
        }
        return res;
    }
}
