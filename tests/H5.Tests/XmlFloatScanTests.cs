using System.Text.RegularExpressions;

namespace H5.Tests;

/// <summary>
/// Game data floats (xdb / xml text) go through the exe's conversion 0x00a487b0 (X87.ParseFloat, via XmlHelpers.Flt /
/// FloatValue / ParseFloat / Dbl / ParseDouble, GameDatabase.Get), never through the BCL's correctly rounded parsers:
/// the engine chops every digit step, so e.g. "0.0627451" and "1e-1" differ from IEEE. Raw float parsing is allowed only
/// in the files below, none of which read game data.
/// </summary>
public class XmlFloatScanTests
{
    static readonly Regex RawFloatParse = new(
        @"\b(float|double|Single|Double)\.(Try)?Parse\(|XmlConvert\.To(Double|Single)\(|Convert\.To(Double|Single)\(|\((float|double)\??\)\s*\(?[\w.?!]*\b(Element|Attribute)\(",
        RegexOptions.Compiled);

    // File (relative, '/') → why it may parse floats itself.
    static readonly Dictionary<string, string> Allowed = new()
    {
        ["src/H5.Assets/Granny/Gr2File.cs"] = "binary scalars, not text",
        ["src/H5.Scripting/Lua/ArgParser.cs"] = "Lua numbers (the Lua VM's own conversion)",
        ["src/H5.Scripting/Lua/LuaNumber.cs"] = "Lua numbers (the Lua VM's own conversion)",
        ["src/H5.Scripting/Mmh55Settings.cs"] = "MMH55 Lua settings file",
        ["src/H5.Scripting/Runtime/GameConsole.cs"] = "console input",
        ["src/H5.Scripting/Runtime/GameConsole.Cheats.cs"] = "console variable",
        ["game/src/Audio/AudioSystem.cs"] = "the user's config file",
        ["game/src/Campaign/ScriptUiBridge.cs"] = "script event payloads",
        ["game/src/Options/GameOptionsScreen.cs"] = "option values of the profile",
        ["game/src/Options/Mmh55Options.cs"] = "MMH55 Lua settings values",
        ["game/src/Options/OptionsStore.cs"] = "the profile's option store",
        ["game/src/Save/SaveManager.cs"] = "option store value",
        ["game/src/Settings/VideoSettings.cs"] = "command line",
        ["game/src/Game.cs"] = "command line",
        ["game/src/Adventure/CustomGameScreen.cs"] = "command line",
        ["game/src/AdvNet/AdvNetDevDriver.cs"] = "command line (dev)",
        ["game/src/Dev/GcCensus.cs"] = "command line (dev)",
        ["game/src/Cinematics/CinematicsDevArgs.cs"] = "command line (dev)",
        ["game/src/Combat/CombatCamera.cs"] = "command line (dev)",
        ["game/src/Combat/CombatLauncher.cs"] = "command line (dev)",
        ["game/src/Combat/CombatScreen.cs"] = "command line (dev autoplay)",
        ["game/src/Dev/AutoplayWatch.cs"] = "dev tooling",
        ["game/src/Dev/UiScript.cs"] = "dev tooling",
        ["game/src/Dev/UiSweep.cs"] = "dev tooling",
        ["game/src/Effects/EffectViewer.cs"] = "command line (dev)",
        ["game/src/FrontEnd/TargetPrompt.cs"] = "command line (dev)",
        ["game/src/Input/InputTestDriver.cs"] = "dev tooling",
        ["game/src/Town/TownLauncher.cs"] = "command line (dev)",
        ["game/src/Ui/DevArgs.cs"] = "command line (dev)",
    };

    [Fact]
    public void GameDataFloatsGoThroughTheEnginesConversion()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        Assert.True(Directory.Exists(Path.Combine(root, "src", "H5.Core")), root);
        var sep = Path.DirectorySeparatorChar;
        var hits = new List<string>();
        foreach (var dir in new[] { "src", Path.Combine("game", "src") })
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (file.Contains($"{sep}obj{sep}") || file.Contains($"{sep}bin{sep}") || rel.StartsWith("src/H5.Tool/")
                    || Allowed.ContainsKey(rel)) continue;
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    if (RawFloatParse.IsMatch(lines[i])) hits.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        Assert.True(hits.Count == 0, "parse game data floats with XmlHelpers.Flt / FloatValue / ParseFloat (X87.ParseFloat):"
            + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [Fact]
    public void AllowListHasNoStaleEntries()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var stale = Allowed.Keys.Where(k => !File.Exists(Path.Combine(root, k))
            || !File.ReadLines(Path.Combine(root, k)).Any(RawFloatParse.IsMatch)).ToList();
        Assert.True(stale.Count == 0, string.Join(", ", stale));
    }
}
