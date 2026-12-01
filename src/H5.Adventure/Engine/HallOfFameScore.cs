namespace H5.Adventure.Engine;

/// <summary>
/// Hall of Fame points (H5_Game.exe 0068d3e0): with <c>days</c> the world's day counter (world +0x48, 0-based: the
/// first day is 0) at the win, L = log10(days · 0.002 + 1); no points for days &lt; 1 or L &lt; 1e-12, else
/// trunc(difficultyFactor · sizeFactor · 50 / L). The factors are UIGameRoot HallOfFame MapSizes / uiDifficulties
/// PointFactor (0068d360 / 0068d3a0, 1 when the id is missing); the size is 007c4ef0's (the map's tiles), the
/// difficulty the UI one (00a33780 of world +0x4c, what GetDifficulty returns). Single maps (0068ed10 from 007760e0)
/// score once; a campaign (0068e970 from 00693370) sums every mission's points and days (records +0x3c / +0x40).
/// The x87 code runs at 24-bit precision with stores to float, so every step is a float operation.
/// </summary>
public static class HallOfFameScore
{
    public static int Points(int days, float sizeFactor, float difficultyFactor)
    {
        if (days < 1) return 0;
        // FILD, FMUL 0.002f, FADD 1.0f, FLDLG2 / FXCH / FYL2X, FST float.
        float x = (float)days * 0.002f + 1f;
        float l = (float)H5.Core.Numerics.DetMath.Log10(x);
        if (l < 1e-12f) return 0;
        // diff · size (stored float), · 50, / L; FISTP with the rounding control set to truncate.
        float v = difficultyFactor * sizeFactor;
        v *= 50f;
        v /= l;
        return (int)v;
    }

    /// <summary>
    /// 007c4ef0(TileX, TileY): the Size of the first MapSizeTable row whose MaxSize² ≥ TileX · TileY, in table order;
    /// none → 6 (E_MAP_IMPOSSIBLE_SIZE).
    /// </summary>
    public static int MapSize(int tileX, int tileY, IReadOnlyList<(int Size, int MaxSize)> table)
    {
        foreach (var (size, max) in table)
            if (tileX * tileY <= max * max) return size;
        return 6;
    }

    /// <summary>
    /// The days of a default result on one map (0068d260): the points formula solved for the days with no difficulty
    /// factor, P = max(1, pointCount): days = (10^(sizeFactor · 50 / P) − 1) · 500 (10 = 00e22a78, 50 = 00e3149c,
    /// 1 = 00e0a7e4, 500 = 00e31498), truncated (the x87 control word chops), at least 1. 0068dc10 sums it over the
    /// entry's maps; the result's points are PointCount times the number of maps.
    /// </summary>
    public static int DefaultDays(int pointCount, float sizeFactor)
    {
        int p = Math.Max(1, pointCount);
        float x = H5.Core.Numerics.X87.Div(H5.Core.Numerics.X87.Mul(sizeFactor, 50f), p);
        float v = H5.Core.Numerics.X87.Chop(H5.Core.Numerics.DetMath.Pow(10.0, x));
        float m = H5.Core.Numerics.X87.Mul(H5.Core.Numerics.X87.Sub(v, 1f), 500f);
        // FISTP of a value out of the int range stores the integer indefinite (0x80000000), which the clamp turns into 1.
        int days = m >= 2147483648f || float.IsNaN(m) ? int.MinValue : (int)m;
        return Math.Max(1, days);
    }
}
