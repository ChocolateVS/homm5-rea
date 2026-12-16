using System.Text.RegularExpressions;
using H5.Core.Data;
using H5.Core.Numerics;

namespace H5.Tests;

/// <summary>
/// Game data ints (xdb / xml text) go through the exe's conversion 0x00a48100 (X87.ParseInt, via XmlHelpers.Int / IntValue /
/// ParseInt), never through the BCL's parsers or XElement's (int?) cast: the engine takes "0x" hex, stops at the first
/// non-digit ("1.5" is 1, " 1" is 0) and wraps on overflow where the BCL fails or throws. The scan looks at int parses on
/// lines that read XML (Element / Attribute / Items / .Value); the files below parse such ints themselves and read no game data.
/// </summary>
public class XmlIntScanTests
{
    static readonly Regex RawIntParse = new(
        @"\b(int|uint|long|short)\.(Try)?Parse\(|XmlConvert\.ToInt|Convert\.ToInt32\(|\((int|uint|long)\??\)\s*\(?[\w.?!]*\b(Element|Attribute)\(",
        RegexOptions.Compiled);
    static readonly Regex ReadsXml = new(@"\b(Element|Attribute|Elements|Items|StrItems)\(|\.Value\b", RegexOptions.Compiled);

    // File (relative, '/') → why it may parse ints itself.
    static readonly Dictionary<string, string> Allowed = new()
    {
        ["src/H5.Scripting/Runtime/MissionDriver.cs"] = "a number in Lua script source text",
        ["game/src/Combat/TacticsSplitDialog.cs"] = "the player's edit box",
    };

    static bool Hit(string line) => RawIntParse.IsMatch(line) && ReadsXml.IsMatch(line);

    [Fact]
    public void GameDataIntsGoThroughTheEnginesConversion()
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
                    if (Hit(lines[i])) hits.Add($"{rel}:{i + 1}: {lines[i].Trim()}");
            }
        Assert.True(hits.Count == 0, "parse game data ints with XmlHelpers.Int / IntValue / ParseInt (X87.ParseInt):"
            + Environment.NewLine + string.Join(Environment.NewLine, hits));
    }

    [Fact]
    public void AllowListHasNoStaleEntries()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));
        var stale = Allowed.Keys.Where(k => !File.Exists(Path.Combine(root, k)) || !File.ReadLines(Path.Combine(root, k)).Any(Hit)).ToList();
        Assert.True(stale.Count == 0, string.Join(", ", stale));
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("-7", -7)]
    [InlineData("0x1F", 31)]
    [InlineData("1.5", 1)]
    [InlineData(" 1", 0)]
    [InlineData("+1", 0)]
    [InlineData("true", 0)]
    [InlineData("", 0)]
    [InlineData("4294967297", 1)]       // wraps like the exe's 32-bit v·10 + d
    [InlineData("0xffffffff", -1)]
    public void ElementTextReadsAsTheExeDoes(string text, int expected)
    {
        var e = new System.Xml.Linq.XElement("r", new System.Xml.Linq.XElement("v", text));
        Assert.Equal(expected, e.Int("v", 99));
        Assert.Equal(expected, X87.ParseInt(text));
    }

    [Fact]
    public void AbsentOrContainerElementGivesTheDefault()
    {
        var e = new System.Xml.Linq.XElement("r", new System.Xml.Linq.XElement("c", new System.Xml.Linq.XElement("x", "5")));
        Assert.Equal(99, e.Int("v", 99));
        Assert.Equal(99, e.Int("c", 99));
        Assert.Equal(99, XmlHelpers.Int(null, "v", 99));
    }
}
