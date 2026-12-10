using System.Text.RegularExpressions;
using Xunit;

namespace H5.Tests;

/// <summary>
/// No test may pass without having checked anything. A scan of every test source (tests/**/*.cs) refuses, inside a
/// test method ([Fact] / [Theory] and their kin):
/// <list type="bullet">
/// <item>a <c>return;</c> — the way a test passed empty when its map / record / install was absent
/// (<c>if (map == null) return;</c>). Use <c>Require.Found / Require.That / Require.Mmh55</c> (tests/Shared/Require.cs)
/// with <c>[SkippableFact]</c>: the test then shows as SKIPPED with its reason. Allowed: a <c>return;</c> that ends a
/// search loop whose method ends in <c>Assert.Fail(…)</c> / <c>throw</c> (found one, checked it; none found = failure),
/// and a line carrying the comment <c>// hygiene: &lt;why this is not an unchecked pass&gt;</c>;</item>
/// <item>a <c>catch</c> that swallows (empty, <c>continue;</c> or <c>return;</c>) — it hides a map that fails to load.
/// Same comment to allow one (temp-folder clean-up is allowed as it is).</item>
/// </list>
/// </summary>
public class TestHygieneTests
{
    static readonly Regex TestAttribute = new(@"^\s*\[(\w*Fact|\w*Theory)\b", RegexOptions.Compiled);
    static readonly Regex Return = new(@"\breturn\s*;", RegexOptions.Compiled);
    static readonly Regex SwallowingCatch = new(@"\bcatch\s*(\([^)]*\))?\s*\{\s*(continue;|return;)?\s*\}", RegexOptions.Compiled);
    static readonly Regex Failing = new(@"^\s*(Assert\.Fail\(|throw\b)", RegexOptions.Compiled);
    const string Marker = "// hygiene:";

    static string TestsRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "H5Reborn.sln"))) return Path.Combine(d.FullName, "tests");
        throw new DirectoryNotFoundException("H5Reborn.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The line without its string literals and trailing comment (braces and keywords in them do not count).</summary>
    static string Code(string line)
    {
        line = Regex.Replace(line, "@?\\$?\"(\\\\.|\"\"|[^\"\\\\])*\"", "\"\"");
        line = Regex.Replace(line, @"'(\\.|[^'\\])'", "' '");
        int c = line.IndexOf("//", StringComparison.Ordinal);
        return c >= 0 ? line[..c] : line;
    }

    /// <summary>The violations of one source file: "path(line): message".</summary>
    internal static List<string> Scan(string path, string[] lines)
    {
        var found = new List<string>();
        for (int i = 0; i < lines.Length; i++)
        {
            if (!TestAttribute.IsMatch(lines[i])) continue;
            // The method's body: from the first '{' after the attributes to its matching '}' (an expression body has none).
            int start = i;
            while (start < lines.Length && !Code(lines[start]).Contains('{') && !Code(lines[start]).Contains("=>")) start++;
            if (start >= lines.Length || !Code(lines[start]).Contains('{')) { i = start; continue; }
            int depth = 0, end = start;
            for (; end < lines.Length; end++)
            {
                string code = Code(lines[end]);
                depth += code.Count(ch => ch == '{') - code.Count(ch => ch == '}');
                if (depth <= 0) break;
            }
            int last = end - 1;
            while (last > start && Code(lines[last]).Trim().Length == 0) last--;
            bool endsFailing = Failing.IsMatch(Code(lines[last]));
            for (int k = start; k <= end && k < lines.Length; k++)
            {
                if (lines[k].Contains(Marker)) continue;
                string code = Code(lines[k]);
                if (SwallowingCatch.IsMatch(code) && !code.Contains("Directory.Delete") && !code.Contains("File.Delete"))
                    found.Add($"{path}({k + 1}): a catch that swallows inside a test: {lines[k].Trim()}");
                else if (Return.IsMatch(code) && !(endsFailing && code.Trim() == "return;"))
                    found.Add($"{path}({k + 1}): return; inside a test (use Require.* + [SkippableFact], or end the search with Assert.Fail): {lines[k].Trim()}");
            }
            i = end;
        }
        return found;
    }

    [Fact]
    public void NoTestPassesByReturningEarlyOrSwallowing()
    {
        string root = TestsRoot();
        var found = new List<string>();
        int files = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.Contains("/obj/") || rel.Contains("/bin/")) continue;
            files++;
            found.AddRange(Scan(rel, File.ReadAllLines(path)));
        }
        Assert.True(files > 100, $"only {files} test sources under {root}");
        Assert.True(found.Count == 0, $"{found.Count} unchecked exits in tests (tests/Shared/Require.cs):\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheScanSeesTheKnownShapes()
    {
        static List<string> Of(string body) => Scan("x.cs", ("[Fact]\npublic void T()\n{\n" + body + "\n}").Split('\n'));
        Assert.Single(Of("var m = Find();\nif (m == null) return;\nAssert.True(m.Ok);"));
        Assert.Single(Of("if (!m.Present) return;   // no install\nAssert.True(true);"));
        Assert.Single(Of("foreach (var id in ids)\n{\n    Assert.True(Ok(id));\n    return;\n}"));
        Assert.Empty(Of("foreach (var id in ids)\n{\n    Assert.True(Ok(id));\n    return;\n}\nAssert.Fail(\"none\");"));
        Assert.Single(Of("foreach (var id in ids)\n{\n    if (Bad(id)) return;\n}\nAssert.Fail(\"none\");"));
        Assert.Empty(Of("if (!win) return;   // hygiene: the losing case ends here, checked above\nAssert.True(true);"));
        Assert.Single(Of("try { g = New(id); } catch { continue; }"));
        Assert.Single(Of("try { g = New(id); } catch (Exception) { }"));
        Assert.Empty(Of("try { Directory.Delete(dir, true); } catch (IOException) { }"));
        Assert.Empty(Of("Assert.Equal(\"return;\", text);   // return; in a comment"));
        // Outside a test method nothing is refused (helpers return freely).
        Assert.Empty(Scan("x.cs", "static void Walk(object? o)\n{\n    if (o == null) return;\n}".Split('\n')));
    }
}
