using System.Text.RegularExpressions;

namespace H5.Tests;

/// <summary>
/// The web build compiles src/ and game/src with the .NET 10 SDK (C# 14), the desktop build and the tests with .NET 8
/// (C# 12). C# 14's first-class span conversions bind <c>array.Reverse()</c> to the in-place
/// <c>MemoryExtensions.Reverse(Span&lt;T&gt;)</c> (void) where C# 12 picks <c>Enumerable.Reverse</c> (a new sequence), so
/// the same line can mean two things in the two builds. A used result of <c>x.Reverse()</c> on a variable or member must
/// name the method: <c>Enumerable.Reverse(x)</c>. (Audit of 2026-12-10: the IL of the web game assembly built as C# 13
/// and as C# 14 differs only in Contains / SequenceEqual / StartsWith on arrays and spans going to their span overloads,
/// with the same results; no Reverse call changed.)
/// </summary>
public class SpanBindingSourceTests
{
    // `name.Reverse()` / `a.b[i].Reverse()`. A receiver that is itself a call (`Enumerable.Range(0, n).Reverse()`,
    // `list.Select(..).Reverse()`) is an IEnumerable: not matched.
    private static readonly Regex Reverse = new(@"(?<![\w.)\]])([A-Za-z_][\w.]*(\[[^\]]*\])?)[!?]?\.Reverse\(\)", RegexOptions.Compiled);

    /// <summary>True when a line uses the value of such a call. A call that is a whole statement
    /// (<c>path.Reverse();</c>, also after <c>{</c>, <c>)</c>, <c>;</c>, <c>:</c> or <c>else</c>) is List&lt;T&gt;.Reverse(): in place either way.</summary>
    private static bool UsesReverseResult(string code)
    {
        foreach (Match m in Reverse.Matches(code))
        {
            string before = code[..m.Index].TrimEnd(), after = code[(m.Index + m.Length)..].TrimStart();
            bool statement = after.StartsWith(';')
                && (before.Length == 0 || ";{}):".Contains(before[^1]) || before.EndsWith("else"));
            if (!statement) return true;
        }
        return false;
    }

    [Fact]
    public void ReverseWithAUsedResultNamesEnumerable()
    {
        string root = RepoRoot();
        var hits = new List<string>();
        foreach (string dir in new[] { "src", "game/src", "web/game/src", "tests", "tools" })
        {
            string full = Path.Combine(root, dir);
            if (!Directory.Exists(full)) continue;
            foreach (string file in Directory.EnumerateFiles(full, "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.EndsWith("/SpanBindingSourceTests.cs")) continue;
                int n = 0;
                foreach (string line in File.ReadLines(file))
                {
                    n++;
                    string code = line.TrimStart();
                    if (code.StartsWith("//") || code.StartsWith("*")) continue;
                    if (UsesReverseResult(code)) hits.Add($"{rel}:{n}: {code}");
                }
            }
        }
        Assert.True(hits.Count == 0, "write Enumerable.Reverse(x) (C# 14 binds x.Reverse() on an array to the in-place span Reverse):\n" + string.Join("\n", hits));
    }

    [Theory]
    [InlineData("s.Send(f.Reverse().ToArray());", true)]
    [InlineData("var r = cells.Reverse();", true)]
    [InlineData("return cells.Reverse();", true)]
    [InlineData("if (t == Start) { r.Reverse(); return r; }", false)]
    [InlineData("case Ab.AmmoSteal: c.Theirs.Reverse(); c.EnemyAdj = true; break;", false)]
    [InlineData("foreach (var x in a.b[i].Reverse()) {}", true)]
    [InlineData("path.Reverse();", false)]                   // List<T>.Reverse(): in place in both languages
    [InlineData("int[] c = Enumerable.Range(0, w).Reverse().ToArray();", false)]
    [InlineData("s.Send(Enumerable.Reverse(f).ToArray());", false)]
    public void ThePatternFindsWhatItShould(string code, bool hit) => Assert.Equal(hit, UsesReverseResult(code));

    private static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "H5Reborn.sln"))) return d.FullName;
        throw new InvalidOperationException("H5Reborn.sln not found above " + AppContext.BaseDirectory);
    }
}
