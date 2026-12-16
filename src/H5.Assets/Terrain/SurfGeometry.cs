namespace H5.Assets.Terrain;

/// <summary>
/// The coast surf of the adventure-map sea as H5_Game.exe builds it (NRender::CSurfGeometryPatch, ctor 00c15bc0, mesh
/// builder 00c15e60; created per 8×8-tile patch by the patch builder 00b6df40). Positions are in the exe's world units
/// (one tile = 2), heights absolute.
/// <list type="bullet">
/// <item>Per cell (x, y) of the patch (rows outer): the key = the opacity bytes O = <see cref="SeaGeometry.AlphaOf"/> of
/// the chunk 7 levels at the corners (TL, TR, BR, BL; indices clamped to the grid) looked up in table 00f790e0
/// (<see cref="Table"/>: offset, direction towards the land, type; rows 12–15 from the static init 00ddb0f0); no
/// entry, no surf. Point P = 2 · (patch + cell + offset), z = 1.55 (1.5 + 0.05, 010d69b8) + max(min level − 16, 0) ·
/// 0.125.</item>
/// <item>Noise N = T[round(2 P.y) &amp; 511][round(2 P.x) &amp; 511], T a 512×512 table of rand · 3.051851e-5 (00c15a40).</item>
/// <item>Five pairs of vertices along the tangent t = (d.y, −d.x) (S = 1, 010d69b4): C0 = P − 2t − d, Q_k = C0 + k t;
/// r0 = rand · 3.051851e-5 − 0.5 then per k a new f in [−0.5, 0.5) drawn again until |f − previous| &gt; 0.3 (at most
/// 3000 draws); amplitude 2 − ((1 − e) · 0.6666667 + 0.33333334) · f − e (e = 00e88e04[type · 5 + k]);
/// A_k = Q_k − 2d with uv (k · 0.125 + 1, N), B_k = Q_k with uv (k · 0.125 + 2, N + 1), both displaced by amplitude · d
/// in the vertex shader; opacity byte 00e88df8[k] = 5C DE FF DE 5C. uv and displacement stored as int16 of v · 2048
/// (00ba4330), rounded to nearest. Triangles per point (f = 2m, m = 0..3): (f+2, f+3, f), (f+1, f, f+3).</item>
/// <item>rand is the CRT's (00aaf4b0: s = s · 214013 + 2531011, (s &gt;&gt; 16) &amp; 0x7fff); the exe shares its state
/// with everything else drawn before (seed and call history not reproduced): this port uses its own generator,
/// seeded with the CRT's default 1, the table first, then the patches in order.</item>
/// </list>
/// </summary>
public static class SurfGeometry
{
    public const float Height = 1.55f;
    const float RandScale = 3.051851e-5f;

    /// <summary>A row of table 00f790e0: key bytes (TL, TR, BR, BL), offset in the cell, direction, type.</summary>
    public readonly record struct Entry(uint Key, float Dx, float Dy, float Nx, float Ny, int Type);

    static uint K(byte tl, byte tr, byte br, byte bl) => tl | (uint)tr << 8 | (uint)br << 16 | (uint)bl << 24;
    const float H = 0.70710677f;

    public static readonly Entry[] Table =
    {
        new(K(0x00, 0xFF, 0xFF, 0xFF), .25f, .25f, -H, -H, 2),
        new(K(0xFF, 0x00, 0xFF, 0xFF), .75f, .25f, H, -H, 2),
        new(K(0xFF, 0xFF, 0x00, 0xFF), .75f, .75f, H, H, 2),
        new(K(0xFF, 0xFF, 0xFF, 0x00), .25f, .75f, -H, H, 2),
        new(K(0xFF, 0x00, 0x00, 0x00), .25f, .25f, H, H, 1),
        new(K(0x00, 0xFF, 0x00, 0x00), .75f, .25f, -H, H, 1),
        new(K(0x00, 0x00, 0xFF, 0x00), .75f, .75f, -H, -H, 1),
        new(K(0x00, 0x00, 0x00, 0xFF), .25f, .75f, H, -H, 1),
        new(K(0x00, 0x00, 0xFF, 0xFF), .5f, .5f, 0, -1, 0),
        new(K(0xFF, 0x00, 0x00, 0xFF), .5f, .5f, 1, 0, 0),
        new(K(0xFF, 0xFF, 0x00, 0x00), .5f, .5f, 0, 1, 0),
        new(K(0x00, 0xFF, 0xFF, 0x00), .5f, .5f, -1, 0, 0),
        new(K(0x00, 0x00, 0x80, 0x80), .5f, 1.5f, 0, -1.5f, 0),
        new(K(0x80, 0x00, 0x00, 0x80), -.5f, .5f, 1.5f, 0, 0),
        new(K(0x80, 0x80, 0x00, 0x00), .5f, -.5f, 0, 1.5f, 0),
        new(K(0x00, 0x80, 0x80, 0x00), 1.5f, .5f, -1.5f, 0, 0),
    };

    /// <summary>00e88df8: the opacity of the five pairs.</summary>
    public static readonly byte[] Alphas = { 0x5C, 0xDE, 0xFF, 0xDE, 0x5C };

    /// <summary>00e88e04: the amplitude shaping per type and pair.</summary>
    static readonly float[] Shape = { 0, 0, 0, 0, 0, .75f, .15f, -.25f, .15f, .75f, -.75f, -.15f, .25f, -.15f, -.75f };

    /// <summary>A surf vertex: position, uv (quantized), displacement (quantized), opacity byte.</summary>
    public readonly record struct Vertex(float X, float Y, float Z, float U, float V, float DispX, float DispY, byte Alpha);

    public sealed class Patch
    {
        public int X0, Y0;
        public readonly List<Vertex> Vertices = new();
        public readonly List<int> Indices = new();
    }

    /// <summary>The CRT rand (00aaf4b0).</summary>
    public sealed class CrtRand(uint seed = 1)
    {
        uint _s = seed;
        public int Next() { _s = _s * 214013 + 2531011; return (int)(_s >> 16 & 0x7fff); }
        public float Unit() => Next() * RandScale;
    }

    static float Q2048(float v) => (float)Math.Round(v * 2048f, MidpointRounding.ToEven) / 2048f;

    public static List<Patch> Build(TerrainData t, CrtRand? rand = null)
    {
        var res = new List<Patch>();
        if (t.VertexFlags is not { } lv || !SeaGeometry.HasSea(t)) return res;
        rand ??= new CrtRand();
        var noise = new float[512 * 512];
        for (int i = 0; i < noise.Length; i++) noise[i] = rand.Unit();
        var map = Table.ToDictionary(e => e.Key);
        int Level(int x, int y) => lv[Math.Clamp(x, 0, lv.Width - 1), Math.Clamp(y, 0, lv.Height - 1)];
        int n = SeaGeometry.PatchTiles;
        for (int py = 0; py < t.TilesY; py += n)
        for (int px = 0; px < t.TilesX; px += n)
        {
            var p = new Patch { X0 = px, Y0 = py };
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int gx = px + x, gy = py + y;
                int l0 = Level(gx, gy), l1 = Level(gx + 1, gy), l2 = Level(gx + 1, gy + 1), l3 = Level(gx, gy + 1);
                uint key = K(SeaGeometry.AlphaOf(l0), SeaGeometry.AlphaOf(l1), SeaGeometry.AlphaOf(l2), SeaGeometry.AlphaOf(l3));
                if (!map.TryGetValue(key, out var e)) continue;
                float pxw = 2f * (gx + e.Dx), pyw = 2f * (gy + e.Dy);
                int m = Math.Min(Math.Min(l0, l1), Math.Min(l2, l3));
                float z = Height + Math.Max(m - 16, 0) * 0.125f;
                int ni = ((int)Math.Round(2f * pyw, MidpointRounding.ToEven) & 511) * 512 + ((int)Math.Round(2f * pxw, MidpointRounding.ToEven) & 511);
                float N = noise[ni];
                float dx = e.Nx, dy = e.Ny, tx = dy, ty = -dx;
                float c0x = pxw - 2f * tx - dx, c0y = pyw - 2f * ty - dy;
                float prev = rand.Unit() - 0.5f;
                int b = p.Vertices.Count;
                for (int k = 0; k < 5; k++)
                {
                    float f = rand.Unit() - 0.5f;
                    for (int tries = 1; Math.Abs(f - prev) <= 0.3f && tries < 3000; tries++) f = rand.Unit() - 0.5f;
                    prev = f;
                    float s = Shape[e.Type * 5 + k];
                    float amp = 2f - ((1f - s) * 0.6666667f + 0.33333334f) * f - s;
                    float qx = c0x + k * tx, qy = c0y + k * ty;
                    float ddx = Q2048(amp * dx), ddy = Q2048(amp * dy);
                    p.Vertices.Add(new Vertex(qx - 2f * dx, qy - 2f * dy, z, Q2048(k * 0.125f + 1f), Q2048(N), ddx, ddy, Alphas[k]));
                    p.Vertices.Add(new Vertex(qx, qy, z, Q2048(k * 0.125f + 2f), Q2048(N + 1f), ddx, ddy, Alphas[k]));
                }
                for (int mm = 0; mm < 4; mm++)
                {
                    int f0 = b + 2 * mm;
                    p.Indices.AddRange(new[] { f0 + 2, f0 + 3, f0, f0 + 1, f0, f0 + 3 });
                }
            }
            if (p.Indices.Count > 0) res.Add(p);
        }
        return res;
    }
}
