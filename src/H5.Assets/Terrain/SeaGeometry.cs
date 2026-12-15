namespace H5.Assets.Terrain;

/// <summary>
/// The adventure-map sea surface as H5_Game.exe builds it per 8×8-tile terrain patch (patch builder 00b6df40):
/// <list type="bullet">
/// <item>Per-vertex opacity byte (00b6df40, 9×9 grid per patch): chunk 7 level L &lt; 0x10 gives
/// round((0x10 − L) · 15.9375) (0x00e802c0; x87 FISTP, round to nearest even) clamped to 0..255, other vertices 0 —
/// sea bed (L 0) 255, shore band (L 8) 128, land 0.</item>
/// <item>Geometry 00883680 / build 008838b0, per tile of the patch (rows outer, columns inner): skipped when the
/// patch's per-tile flag (+0x54) is set or all four corner bytes are 0; else four corner vertices (cached per
/// patch and grid position: the first tile emitting a corner fixes it) and a centre vertex (00884260 / 008843d0)
/// with the average of the four bytes (sum &gt;&gt; 2), joined as four triangles (centre, v0, v1) … (centre, v3, v0),
/// v0..v3 = (i, j), (i+1, j), (i+1, j+1), (i, j+1).</item>
/// <item>Height of the tile's vertices: 1.5 (0x00f4495c) + 0.125 (0x00e11c84) · (m − 0x10) with m the lowest of the
/// four corner levels when m &gt; 0x10, else 1.5. Position x = 2 · map x, y = 2 · map y (one tile = 2 units).</item>
/// <item>UV = the vertex's position in its patch / 8 (00883680: 1 / patch size), so 0..1 across a patch; the centre
/// vertex sits at (i + 0.5) / 8.</item>
/// </list>
/// The per-tile flag grid (00883680's last argument, the patch's +0x54) is not traced: no tile is flagged here.
/// </summary>
public static class SeaGeometry
{
    public const int PatchTiles = 8;
    public const float BaseHeight = 1.5f;
    public const float LevelStep = 0.125f;

    public readonly struct Vertex
    {
        public readonly float MapX, MapY, Height, U, V;
        /// <summary>The opacity byte (the vertex normal's w in the exe's vertex), 0..255.</summary>
        public readonly byte Alpha;
        public Vertex(float x, float y, float h, float u, float v, byte a) { MapX = x; MapY = y; Height = h; U = u; V = v; Alpha = a; }
    }

    public sealed class Patch
    {
        public int X0, Y0;
        public readonly List<Vertex> Vertices = new();
        public readonly List<int> Indices = new();
    }

    /// <summary>The opacity byte of a vertex of level <paramref name="level"/> (chunk 7).</summary>
    public static byte AlphaOf(int level)
    {
        if (level >= 0x10) return 0;
        // (0x10 − L) · 15.9375 in single precision, then FISTP (round to nearest even), clamped to 0..255.
        float f = (float)((float)(0x10 - level) * 15.9375f);
        int r = (int)Math.Round(f, MidpointRounding.ToEven);
        return (byte)Math.Clamp(r, 0, 255);
    }

    /// <summary>True when the terrain has any vertex below level 0x10 (a sea or a lowered shore).</summary>
    public static bool HasSea(TerrainData? t) => t?.VertexFlags is { } lv && lv.Data.Any(v => v < 0x10);

    /// <summary>The sea patches of a terrain (those with at least one triangle), in patch order.</summary>
    public static List<Patch> Build(TerrainData t)
    {
        var res = new List<Patch>();
        if (t.VertexFlags is not { } lv) return res;
        int w = t.TilesX, h = t.TilesY;
        int Level(int x, int y) => lv[Math.Clamp(x, 0, lv.Width - 1), Math.Clamp(y, 0, lv.Height - 1)];
        for (int py = 0; py < h; py += PatchTiles)
            for (int px = 0; px < w; px += PatchTiles)
            {
                var p = new Patch { X0 = px, Y0 = py };
                var cache = new int[(PatchTiles + 1) * (PatchTiles + 1)];
                Array.Fill(cache, -1);
                int Corner(int i, int j, float z)
                {
                    ref int c = ref cache[j * (PatchTiles + 1) + i];
                    if (c < 0)
                    {
                        c = p.Vertices.Count;
                        p.Vertices.Add(new Vertex(px + i, py + j, z, i / (float)PatchTiles, j / (float)PatchTiles, AlphaOf(Level(px + i, py + j))));
                    }
                    return c;
                }
                for (int j = 0; j < PatchTiles && py + j < h; j++)
                    for (int i = 0; i < PatchTiles && px + i < w; i++)
                    {
                        int x = px + i, y = py + j;
                        int l0 = Level(x, y), l1 = Level(x + 1, y), l2 = Level(x + 1, y + 1), l3 = Level(x, y + 1);
                        byte a0 = AlphaOf(l0), a1 = AlphaOf(l1), a2 = AlphaOf(l2), a3 = AlphaOf(l3);
                        if ((a0 | a1 | a2 | a3) == 0) continue;
                        int m = Math.Min(Math.Min(l0, l1), Math.Min(l2, l3));
                        float z = m > 0x10 ? (float)((float)(m - 0x10) * LevelStep + BaseHeight) : BaseHeight;
                        int v0 = Corner(i, j, z), v1 = Corner(i + 1, j, z), v2 = Corner(i + 1, j + 1, z), v3 = Corner(i, j + 1, z);
                        int c = p.Vertices.Count;
                        p.Vertices.Add(new Vertex(x + 0.5f, y + 0.5f, z, (i + 0.5f) / PatchTiles, (j + 0.5f) / PatchTiles,
                            (byte)((a0 + a1 + a2 + a3) >> 2)));
                        p.Indices.AddRange(new[] { c, v0, v1, c, v1, v2, c, v2, v3, c, v3, v0 });
                    }
                if (p.Indices.Count > 0) res.Add(p);
            }
        return res;
    }
}
