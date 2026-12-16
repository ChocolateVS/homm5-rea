namespace H5.Assets.Terrain;

/// <summary>
/// The terrain patch geometry of H5_Game.exe's patch builder 00b6df40 at half-tile resolution, and the water layers
/// (rivers and lakes) it draws over the land (docs/rules/ADVENTURE_RENDER.md, "Rivers and lakes"). Positions here are
/// in half-tile units (one tile = 2, the exe's world units: DAT_0103fe58 = 2.0).
/// <list type="bullet">
/// <item>Record grid (00c0e5b0, STerrainInfo +0x88): (2W+1)×(2H+1) heights f0; even/even = the vertex height (chunk 5),
/// odd ones the midpoint averages, rows first, then columns (the centre is the average of the four corners); then
/// every record minus chunk 10 · 1/128 (0x00e88b6c): the river / lake bed.</item>
/// <item>Tessellation (00b14f40 → 00b15090 per tile, half-tile index (a, b) = (2i, 2j)): the 17×17 grid of the patch
/// marks the half-tile points with chunk 10 ≠ 0 (and the zero-filled STerrainInfo +0x98 grid, 00c0e5b0). A tile whose
/// four edge midpoints are all unmarked is four triangles around its centre (00b154c0); else each edge (v1, v2) in the
/// order (a,b)→(a+2,b)→(a+2,b+2)→(a,b+2) with v3 = the centre, v4 / v5 = the midpoints of v1 / v2 and the centre
/// (00b151f0): marked edge midpoint m → (v1,m,v4), (v3,v4,m), (v2,v5,m), (v3,m,v5); unmarked → (v1,v5,v4), (v1,v2,v5),
/// (v3,v4,v5).</item>
/// <item>Vertex height (009d9bf0 / 009d9f40, 009da180): the record grid read bilinearly at the vertex (cell = trunc,
/// clamped to the grid); the position, not the height, snapped to a 0.005 grid.</item>
/// <item>Water pieces (piece P2, 009d9270 at 00b6fa0e; 009da9f0): every tile of the patch, per water layer (tile Type
/// TT_SMALL_WATER / TT_BIG_WATER, kind 1 of 00c0e320), top layer first: z = max(z + lift, 1.5) (DAT_00f48360), lift =
/// trunc(bilerp chunk 10) / 128 − 0.4 (0x00e66358, 0x00e12fe4); opacity byte = trunc(bilerp(clamp((c10 − 50) · 4, 0,
/// 255))) where the layer's mask (its four vertex weights remapped by 009da4c0 with the terra_quality row (0, 16):
/// min(255, b · 16 &gt;&gt; 3), read bilinearly) is not 0, else 0 (009da500); a triangle is emitted when one of its
/// vertices has a non-zero byte; vertices de-duplicated per patch and layer; uv = position in the patch / 16 half-tiles
/// (0x00e4e960), 0..1 across the patch as the sea's; normal flat (0, 0, 1).</item>
/// </list>
/// </summary>
public static class RiverGeometry
{
    public const int PatchTiles = 8;
    /// <summary>The water's floor (DAT_00f48360).</summary>
    public const float MinWaterHeight = 1.5f;
    /// <summary>The water above the uncarved ground: −0.4 (0x00e12fe4).</summary>
    public const float WaterDrop = 0.4f;
    const float C10Scale = 1f / 128f;

    /// <summary>A vertex of the patch geometry: position in half-tile units, height, uv, opacity byte.</summary>
    public readonly record struct Vertex(float X, float Y, float Height, float U, float V, byte Alpha);

    public sealed class Piece
    {
        public int Layer, PatchX, PatchY;
        public readonly List<Vertex> Vertices = new();
        public readonly List<int> Indices = new();
    }

    /// <summary>Chunk 10 (half-tile water mask) when it has the (2W+1)×(2H+1) shape, else null.</summary>
    public static Grid<byte>? HalfTileMask(TerrainData t) =>
        t.HalfTileMap is { } m && m.Width == 2 * t.TilesX + 1 && m.Height == 2 * t.TilesY + 1 ? m : null;

    /// <summary>The record grid's f0: (2W+1)×(2H+1) heights, the beds carved by chunk 10.</summary>
    public static Grid<float> Records(TerrainData t) => Records(t, (x, y) => t.Heights[x, y]);

    /// <summary>
    /// The record grid's f1 (00c0e5b0): the vertex height minus chunk 7 · k (k = 1.125 when STerrainInfo +0x64 is set,
    /// else 0.125), its midpoints averaged and the beds carved as f0. +0x64 is the floor flag: the map load 00c0faa0
    /// (called by 00a57d90 with EDX = the floor, 0041e65f / 0041e6b6) overwrites the chunk 14 byte with "floor ≠ 0"
    /// (<paramref name="underground"/>), so the ground floor always has k = 0.125. A missing chunk 7 is filled by that
    /// load with 0x10 (underground 0x20).
    /// </summary>
    public static Grid<float> Records1(TerrainData t, bool underground)
    {
        float k = underground ? 1.125f : 0.125f;
        var c7 = t.VertexFlags;
        byte fill = underground ? (byte)0x20 : (byte)0x10;
        return Records(t, (x, y) =>
        {
            float b = c7 == null ? fill : c7[Math.Min(x, c7.Width - 1), Math.Min(y, c7.Height - 1)];
            return t.Heights[x, y] - b * k;
        });
    }

    /// <summary>
    /// The record grid's gradients (00c0e5b0, last loop): for the inner records (1 ≤ x &lt; 2W, 1 ≤ y &lt; 2H)
    /// f2 = f1(x, y − 1) − f1(x, y + 1) and f3 = f1(x − 1, y) − f1(x + 1, y). The border records' f2 / f3 are not
    /// written there (their initial value in the allocation 004f8210 is not traced; 0 here).
    /// </summary>
    public static (Grid<float> F2, Grid<float> F3) Gradients(TerrainData t, bool underground)
    {
        var f1 = Records1(t, underground);
        int w = f1.Width, h = f1.Height;
        var f2 = new float[w * h];
        var f3 = new float[w * h];
        for (int y = 1; y < h - 1; y++)
        for (int x = 1; x < w - 1; x++)
        {
            f2[y * w + x] = f1[x, y - 1] - f1[x, y + 1];
            f3[y * w + x] = f1[x - 1, y] - f1[x + 1, y];
        }
        return (new Grid<float>(w, h, f2), new Grid<float>(w, h, f3));
    }

    /// <summary>
    /// The terrain vertex normal at a point in half-tile units, in map axes (x, y, z up): the tessellator's vertices
    /// (00b15410) carry (0, 0, 1); 009d9bf0 adds the record grid's gradients read bilinearly (009d9f40, the same cell as
    /// the height) as (r3, r2, 0) and normalizes (004737e0). (It then packs the normal into bytes, (n + 1) · 0x00e663bc;
    /// not reproduced.)
    /// </summary>
    public static (float X, float Y, float Z) NormalAt(Grid<float> f2, Grid<float> f3, float x, float y)
    {
        float gx = Bilerp(f3.Width, f3.Height, (i, j) => f3[i, j], x, y);
        float gy = Bilerp(f2.Width, f2.Height, (i, j) => f2[i, j], x, y);
        float len = MathF.Sqrt(gx * gx + gy * gy + 1f);
        return (gx / len, gy / len, 1f / len);
    }

    static Grid<float> Records(TerrainData t, Func<int, int, float> vertex)
    {
        int w = 2 * t.TilesX + 1, h = 2 * t.TilesY + 1;
        var f = new float[w * h];
        var hg = t.Heights;
        for (int y = 0; y < h; y += 2)
        for (int x = 0; x < w; x += 2)
            f[y * w + x] = vertex(Math.Min(x / 2, hg.Width - 1), Math.Min(y / 2, hg.Height - 1));
        for (int y = 0; y < h; y += 2)
        for (int x = 1; x < w; x += 2)
            f[y * w + x] = (f[y * w + x - 1] + f[y * w + x + 1]) * 0.5f;
        for (int y = 1; y < h; y += 2)
        for (int x = 0; x < w; x++)
            f[y * w + x] = (f[(y - 1) * w + x] + f[(y + 1) * w + x]) * 0.5f;
        if (HalfTileMask(t) is { } m)
            for (int i = 0; i < f.Length; i++) f[i] -= m.Data[i] * C10Scale;
        return new Grid<float>(w, h, f);
    }

    /// <summary>Bilinear read of a grid at (x, y) in its cells (009d9df0: cell = trunc, clamped to the last cell).</summary>
    public static float Bilerp(int w, int h, Func<int, int, float> at, float x, float y)
    {
        int i = Math.Clamp((int)x, 0, Math.Max(0, w - 2)), j = Math.Clamp((int)y, 0, Math.Max(0, h - 2));
        float fx = x - i, fy = y - j;
        int i1 = Math.Min(i + 1, w - 1), j1 = Math.Min(j + 1, h - 1);
        float top = at(i, j) + (at(i1, j) - at(i, j)) * fx;
        float bot = at(i, j1) + (at(i1, j1) - at(i, j1)) * fx;
        return top + (bot - top) * fy;
    }

    /// <summary>
    /// Terrain height at a point in half-tile units: the record grid read bilinearly (009d9bf0). 009da180 snaps the
    /// vertex's position (x, y and its z of 0) to a 0.005 grid before (trunc(p · 200) · 0.005); the height added after
    /// is not snapped.
    /// </summary>
    public static float HeightAt(Grid<float> rec, float x, float y) =>
        Bilerp(rec.Width, rec.Height, (i, j) => rec[i, j], x, y);

    /// <summary>
    /// The triangles of tile (tx, ty) as 00b15090 makes them, corners in half-tile units; <paramref name="marked"/> tells
    /// whether a half-tile point is in the 17×17 refinement grid (chunk 10 ≠ 0).
    /// </summary>
    public static IEnumerable<((int X, int Y) A, (int X, int Y) B, (int X, int Y) C)> TileTriangles(int tx, int ty, Func<int, int, bool> marked)
    {
        // Points doubled (quarter-tile grid) so the v4 / v5 midpoints stay integral; halved by the caller.
        int a = 4 * tx, b = 4 * ty;
        var c = (a + 2, b + 2);
        (int, int)[] corners = { (a, b), (a + 4, b), (a + 4, b + 4), (a, b + 4) };
        bool fine = marked(2 * tx + 1, 2 * ty) || marked(2 * tx + 1, 2 * ty + 2) || marked(2 * tx, 2 * ty + 1) || marked(2 * tx + 2, 2 * ty + 1);
        for (int e = 0; e < 4; e++)
        {
            var v1 = corners[e]; var v2 = corners[(e + 1) & 3];
            if (!fine) { yield return (v1, v2, c); continue; }
            var m = ((v1.Item1 + v2.Item1) / 2, (v1.Item2 + v2.Item2) / 2);
            var v4 = ((v1.Item1 + c.Item1) / 2, (v1.Item2 + c.Item2) / 2);
            var v5 = ((v2.Item1 + c.Item1) / 2, (v2.Item2 + c.Item2) / 2);
            if (marked(m.Item1 / 2, m.Item2 / 2))
            {
                yield return (v1, m, v4); yield return (c, v4, m); yield return (v2, v5, m); yield return (c, m, v5);
            }
            else
            {
                yield return (v1, v5, v4); yield return (v1, v2, v5); yield return (c, v4, v5);
            }
        }
    }

    /// <summary>The refinement test of the 17×17 grid: chunk 10 ≠ 0 at half-tile point (x, y).</summary>
    public static Func<int, int, bool> Marked(TerrainData t)
    {
        var m = HalfTileMask(t);
        return m == null ? (_, _) => false : (x, y) => x >= 0 && y >= 0 && x < m.Width && y < m.Height && m[x, y] != 0;
    }

    /// <summary>
    /// 009da4c0's (subtract, multiply) rows (table 00f48348), indexed by the console variable terra_quality
    /// (DAT_010008bc, registered by 009d9360 with the default 0; both data sets' profiles/default_profile/user_a2.cfg
    /// say <c>setvar terra_quality = 0</c>).
    /// </summary>
    public static readonly (int Sub, int Mul)[] TerraQualityRows = { (0, 16), (10, 20), (20, 24), (30, 28), (40, 32) };

    /// <summary>Remap of a layer weight by 009da4c0: min(255, mul · max(0, b − sub) &gt;&gt; 3) with the terra_quality row (default 0: (0, 16), i.e. min(255, 2b)).</summary>
    public static int Remap(byte b, int terraQuality = 0)
    {
        var (sub, mul) = TerraQualityRows[terraQuality];
        return Math.Min(255, mul * Math.Max(0, b - sub) >> 3);
    }

    /// <summary>
    /// The water pieces (P2) of every patch for the layers <paramref name="waterLayers"/> (kind 1), top layer first.
    /// </summary>
    public static List<Piece> BuildWater(TerrainData t, IReadOnlyList<int> waterLayers)
    {
        var res = new List<Piece>();
        if (HalfTileMask(t) is not { } c10 || waterLayers.Count == 0) return res;
        var rec = Records(t);
        var marked = Marked(t);
        int hw = c10.Width, hh = c10.Height;
        float C10(float x, float y) => Bilerp(hw, hh, (i, j) => c10[i, j], x, y);
        float Ramp(float x, float y) => Bilerp(hw, hh, (i, j) => Math.Clamp((c10[i, j] - 50) * 4, 0, 255), x, y);
        foreach (int layer in waterLayers.OrderByDescending(l => l))
        {
            var wg = t.Layers[layer].Weights;
            float Mask(float x, float y) => Bilerp(wg.Width, wg.Height, (i, j) => Remap(wg[i, j]), x * 0.5f, y * 0.5f);
            for (int py = 0; py < t.TilesY; py += PatchTiles)
            for (int px = 0; px < t.TilesX; px += PatchTiles)
            {
                var p = new Piece { Layer = layer, PatchX = px / PatchTiles, PatchY = py / PatchTiles };
                var cache = new Dictionary<(int, int), int>();
                var tmp = new int[3];
                var vs = new Vertex[3];
                for (int ty = py; ty < Math.Min(py + PatchTiles, t.TilesY); ty++)
                for (int tx = px; tx < Math.Min(px + PatchTiles, t.TilesX); tx++)
                    foreach (var (A, B, C) in TileTriangles(tx, ty, marked))
                    {
                        (int, int)[] q = { A, B, C };
                        bool any = false;
                        for (int k = 0; k < 3; k++)
                        {
                            float x = q[k].Item1 * 0.5f, y = q[k].Item2 * 0.5f;
                            float z = HeightAt(rec, x, y);
                            float lift = (float)Math.Truncate(C10(x, y)) * C10Scale - WaterDrop;
                            z = Math.Max(z + lift, MinWaterHeight);
                            byte al = Mask(x, y) != 0 ? (byte)Math.Truncate(Ramp(x, y)) : (byte)0;
                            vs[k] = new Vertex(x, y, z, (x - 2 * px) / 16f, (y - 2 * py) / 16f, al);
                            any |= al != 0;
                        }
                        if (!any) continue;
                        for (int k = 0; k < 3; k++)
                        {
                            if (!cache.TryGetValue(q[k], out int vi))
                            {
                                vi = p.Vertices.Count; cache[q[k]] = vi; p.Vertices.Add(vs[k]);
                            }
                            tmp[k] = vi;
                        }
                        p.Indices.AddRange(tmp);
                    }
                if (p.Indices.Count > 0) res.Add(p);
            }
        }
        return res;
    }
}
