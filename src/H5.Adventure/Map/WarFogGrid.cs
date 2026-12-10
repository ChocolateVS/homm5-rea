namespace H5.Adventure.Map;

/// <summary>
/// The fog-of-war intensity grid the original renderer darkens the adventure map with
/// (H5_Game.exe FUN_005b0f80). One byte per tile corner: corner (x, y) — world (2x, 2y) — is 255
/// only when all four tiles around it are explored, then the grid is blurred twice with the
/// 5-tap kernel (FUN_005b0ea0, ping-pong). The grid is (nextPow2(w) + 1) × (nextPow2(h) + 1),
/// zero outside the map; the renderer samples it bilinearly with texel indices masked by
/// nextPow2 − 1 (FUN_00cf9420) and multiplies every lit vertex colour by it.
/// </summary>
public static class WarFogGrid
{
    /// <summary>Builds the grid for a row-major explored array of <paramref name="w"/> × <paramref name="h"/> tiles.</summary>
    public static byte[] Build(bool[] explored, int w, int h, out int gridW, out int gridH)
    {
        gridW = NextPow2(w) + 1;
        gridH = NextPow2(h) + 1;
        var a = new byte[gridW * gridH];
        for (int y = 1; y < h; y++)
            for (int x = 1; x < w; x++)
            {
                bool all = explored[y * w + x] && explored[y * w + x - 1]
                    && explored[(y - 1) * w + x] && explored[(y - 1) * w + x - 1];
                a[y * gridW + x] = all ? (byte)255 : (byte)0;
            }
        var b = (byte[])a.Clone();
        Blur(a, b, gridW, gridH);
        Blur(b, a, gridW, gridH);
        return a;
    }

    /// <summary>FUN_005b0ea0: interior texels = (centre + 4 neighbours) / 5 (integer), edges kept.</summary>
    static void Blur(byte[] src, byte[] dst, int gw, int gh)
    {
        for (int y = 1; y < gh - 1; y++)
            for (int x = 1; x < gw - 1; x++)
            {
                int i = y * gw + x;
                dst[i] = (byte)((src[i - gw] + src[i + gw] + src[i - 1] + src[i + 1] + src[i]) / 5);
            }
    }

    /// <summary>
    /// The grid's value (0..1) at corner coordinates (<paramref name="cx"/>, <paramref name="cy"/>) = world (x, y) × 0.5
    /// (FUN_00cf9220): bilinear between the four texels around it, the texel index masked with W − 2 as in the exe's
    /// sampler (FUN_00cf9420 / FUN_00cf8b40; its 14-bit fixed point is not reproduced). The renderer's CPU-side
    /// users: the transparent renderer's per-point query (FUN_00cf9a80, vtable slot 0087e370) that the particle
    /// effects scale their colours with (FUN_00bf4e80).
    /// </summary>
    public static float Sample(byte[] grid, int gridW, int gridH, float cx, float cy)
    {
        float fx = MathF.Floor(cx), fy = MathF.Floor(cy);
        int x = (int)fx & (gridW - 2), y = (int)fy & (gridH - 2);
        float tx = cx - fx, ty = cy - fy;
        int i = y * gridW + x;
        float top = grid[i] + (grid[i + 1] - grid[i]) * tx;
        float bottom = grid[i + gridW] + (grid[i + gridW + 1] - grid[i + gridW]) * tx;
        return (top + (bottom - top) * ty) / 255f;
    }

    /// <summary>Smallest power of two ≥ n (the exe's bit smear of n − 1, plus one).</summary>
    public static int NextPow2(int n)
    {
        uint v = (uint)(n - 1);
        v |= v >> 16; v |= v >> 8; v |= v >> 4; v |= v >> 2; v |= v >> 1;
        return (int)v + 1;
    }
}
