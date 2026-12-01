using H5.Adventure.Engine;

namespace H5.Adventure.Tests;

/// <summary>Hall of Fame points, H5_Game.exe 0068d3e0 (float steps as the 24-bit x87 code) and 007c4ef0's map size.</summary>
public class HallOfFameScoreTests
{
    [Theory]
    [InlineData(0, 1f, 1f, 0)]        // the first day (counter 0) scores nothing
    [InlineData(-3, 1f, 1f, 0)]
    [InlineData(1, 1f, 1f, 57622)]    // 50 / log10(1.002)
    [InlineData(7, 2.8f, 1f, 23186)]  // a medium map won on day 8, normal
    [InlineData(99, 1.9f, 1.2f, 1453)]
    [InlineData(364, 2.8f, 1f, 589)]
    [InlineData(1000, 6.3f, 1.4f, 924)]
    public void PointsFollowTheExeFormula(int days, float size, float difficulty, int expected) =>
        Assert.Equal(expected, HallOfFameScore.Points(days, size, difficulty));

    /// <summary>0068d260: a default result's days on one map, (10^(size · 50 / P) − 1) · 500 truncated, at least 1.</summary>
    [Theory]
    [InlineData(4500, 1f, 12)]
    [InlineData(100, 1f, 1081)]
    [InlineData(1000, 1.5f, 94)]
    [InlineData(1, 1f, 1)]     // overflows: the integer indefinite, clamped to 1
    [InlineData(0, 1f, 1)]
    public void DefaultDaysInvertThePointsFormula(int points, float size, int expected) =>
        Assert.Equal(expected, HallOfFameScore.DefaultDays(points, size));

    static readonly (int, int)[] Table = { (0, 72), (1, 96), (2, 136), (3, 176), (4, 216), (5, 256), (6, 320) };

    [Theory]
    [InlineData(72, 72, 0)]
    [InlineData(73, 72, 1)]
    [InlineData(136, 136, 2)]
    [InlineData(320, 320, 6)]
    [InlineData(400, 400, 6)]  // beyond the table
    public void MapSizeIsTheFirstRowCoveringTheArea(int x, int y, int size) =>
        Assert.Equal(size, HallOfFameScore.MapSize(x, y, Table));
}
