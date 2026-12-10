using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace H5.TestSupport;

/// <summary>
/// Preconditions of a test on the data set it runs on. A test whose map / record / install is absent must show up as
/// SKIPPED with the reason, never pass empty: no <c>if (x == null) return;</c> in a test (tests/H5.Tests
/// TestHygieneTests refuses it). The test carries <c>[SkippableFact]</c> / <c>[SkippableTheory]</c>; under a plain
/// <c>[Fact]</c> a skip raised here is a FAILURE, so a forgotten attribute is loud too.
/// </summary>
public static class Require
{
    /// <summary>"stock 3.1" or "MMH 5.5": the data set the tests run on.</summary>
    public static string DataSet => DataFixture.Mmh55 ? "MMH 5.5" : "stock 3.1";

    /// <summary>Skips the test with the reason unless the condition holds.</summary>
    public static void That([DoesNotReturnIf(false)] bool condition, string reason) => Skip.IfNot(condition, reason);

    /// <summary>The looked-up map / record / file, or the test is skipped: "<paramref name="what"/> is not in the … data".</summary>
    public static T Found<T>([NotNull] T? value, string what) where T : class
    {
        Skip.If(value is null, $"{what} is not in the {DataSet} data");
        return value!;
    }

    /// <summary>Skips the test unless it runs on the MMH 5.5 data.</summary>
    public static void Mmh55(string why) => Skip.IfNot(DataFixture.Mmh55, $"MMH 5.5 data only ({why}); this run is on stock 3.1");

    /// <summary>Skips the test unless a game install was found at all.</summary>
    public static T Install<T>([NotNull] T? value) where T : class
    {
        Skip.If(value is null, "no Heroes V install found (H5_GAME_DIR / game_dir.txt)");
        return value!;
    }

    /// <summary>Skips an opt-in test (hosted server, local corpus) unless its environment variable is set.</summary>
    public static string OptIn(string variable, string what)
    {
        var v = Environment.GetEnvironmentVariable(variable);
        Skip.If(string.IsNullOrWhiteSpace(v), $"opt-in: set {variable} ({what})");
        return v!;
    }
}
