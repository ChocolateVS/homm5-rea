global using H5.TestSupport;
using H5.Core.IO;
using Xunit;

namespace H5.TestSupport;

/// <summary>
/// Which game data the tests run on: stock TotE 3.1 (default, tests/stock.runsettings) or the MMH55 5.5 install
/// (<c>H5_GAME_DIR=…(5.5)</c>). docs/mmh55/W1_DATA.md §4.
/// </summary>
public static class DataFixture
{
    static readonly Lazy<bool> _mmh55 = new(() =>
    {
        try { return PakLoadOrder.IsMmh55Install(GameInstall.Locate().Root); }
        catch (DirectoryNotFoundException) { return false; }
    });

    /// <summary>True when the located install carries MMH55 (data/MMH55-Data.pak).</summary>
    public static bool Mmh55 => _mmh55.Value;

    /// <summary>Stock value on stock data, MMH55 value on MMH55 data.</summary>
    public static T Pick<T>(T stock, T mmh55) => Mmh55 ? mmh55 : stock;

    public const string StockOnly = "asserts stock 3.1 data values; MMH55 data differs (docs/mmh55/W1_DATA.md §4)";

    /// <summary>True when [StockFact] / [StockTheory] tests are skipped: on MMH55 data, unless H5_STOCK_TESTS_ON_MMH=1.</summary>
    public static bool SkipStockOnly => Mmh55 && Environment.GetEnvironmentVariable("H5_STOCK_TESTS_ON_MMH") is not ("1" or "true");

    public static string StockOnlyReason(string? why) => why == null ? StockOnly : $"stock 3.1 only: {why}";
}

/// <summary>
/// A fact whose expected values are stock 3.1 data: skipped on the MMH55 fixture, with <paramref name="why"/> (what
/// MMH55 changes) in the skip text when given. <c>H5_STOCK_TESTS_ON_MMH=1</c> runs them there all the same: one that
/// passes no longer needs the mark (the audit of 2026-12-10 took it off 26 tests that way).
/// </summary>
public sealed class StockFactAttribute : FactAttribute
{
    public StockFactAttribute(string? why = null) { if (DataFixture.SkipStockOnly) Skip = DataFixture.StockOnlyReason(why); }
}

/// <summary>A theory whose expected values are stock 3.1 data: skipped on the MMH55 fixture (see <see cref="StockFactAttribute"/>).</summary>
public sealed class StockTheoryAttribute : TheoryAttribute
{
    public StockTheoryAttribute(string? why = null) { if (DataFixture.SkipStockOnly) Skip = DataFixture.StockOnlyReason(why); }
}
