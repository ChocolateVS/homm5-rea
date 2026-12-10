using System.Globalization;
using System.Xml.Linq;
using H5.Core.Ui.Binary;
using H5.Core.Xdb;

namespace H5.Core.Data;

/// <summary>
/// The world points of a battlefield's cells as the exe's combat object gives them (CCombat vf 0x6c = FUN_00af14e0),
/// over the bordered grid (playable cell (x, y) = bordered (x + 2, y + 1); bordered size = playable + (4, 2), vf 0x44 =
/// 00af1450): X = o.x + 2(x − 1.5), Y = (o.y − 2H) + 2(y + 0.5), Z = the terrain height there (the virtual base's
/// vf 0x38 = FUN_0050f080) with o = 2 × the scene's MountPoint.Pos (FUN_0050f6c0).
/// </summary>
public sealed class ArenaCellHeights
{
    public float OriginX, OriginY;
    /// <summary>Bordered grid size.</summary>
    public int Width, Height;
    /// <summary>Z per bordered cell, row-major (y · Width + x).</summary>
    public float[] Z = Array.Empty<float>();

    public float X(int bx) => (float)((float)(((float)bx - 1.5f) * 2f) + OriginX);
    public float Y(int by) => (float)((float)(OriginY - 2f * (float)Height) + (float)(2f * ((float)by + 0.5f)));

    /// <summary>FUN_00af14e0 for a bordered cell (Z of a cell outside the grid: the nearest cell's).</summary>
    public (float X, float Y, float Z) Point(int bx, int by) =>
        (X(bx), Y(by), Z[Math.Clamp(by, 0, Height - 1) * Width + Math.Clamp(bx, 0, Width - 1)]);
}

/// <summary>
/// The exe's terrain height sampling for a combat scene (FUN_0050f080 → FUN_00420360 → FUN_0041fa40 / FUN_0041fb80)
/// over GroundTerrain.bin / UndergroundTerrain.bin: tile coordinate = world · 0.5; height = Bilinear(chunk 13, zeros
/// when absent) + Bilinear(chunk 5); on the underground floor (the chunk 14 byte is overwritten with floor ≠ 0 by
/// FUN_00c0faa0) minus (ByteBilinear(chunk 7, 0x20 when absent) − 0x10) × 1.125; plus the scene's AdditionalHeight.
/// Every operation rounds to float (the exe runs the FPU at 24-bit precision).
/// </summary>
public sealed class ArenaTerrainSampler
{
    readonly float[] _h5; readonly int _w5, _d5;
    readonly float[] _h13; readonly int _w13, _d13;
    readonly byte[] _p7; readonly int _w7, _d7;
    readonly bool _underground;
    readonly float _additional;

    /// <summary>From the grids themselves (vertex grids of <paramref name="width"/> columns; null = absent).</summary>
    public ArenaTerrainSampler(int width, float[] heights, float[]? heights2, byte[]? plateau, bool underground, float additionalHeight)
    {
        int rows = heights.Length / width;
        (_h5, _w5, _d5) = (heights, width, rows);
        (_h13, _w13, _d13) = (heights2 ?? new float[heights.Length], width, rows);
        _p7 = plateau ?? Enumerable.Repeat((byte)(underground ? 0x20 : 0x10), heights.Length).ToArray(); _w7 = width; _d7 = rows;
        _underground = underground;
        _additional = additionalHeight;
    }

    public ArenaTerrainSampler(byte[] terrainBin, bool underground, float additionalHeight)
    {
        var root = new ChunkSpan(terrainBin).Get(1).Get(1);
        int tx = root.GetInt(2), ty = root.GetInt(3);
        _underground = underground;
        _additional = additionalHeight;
        (_h5, _w5, _d5) = Floats(root.Find(5)?.Data) ?? throw new InvalidDataException("terrain has no height grid");
        (_h13, _w13, _d13) = Floats(root.Find(13)?.Data) ?? (new float[(tx + 1) * (ty + 1)], tx + 1, ty + 1);
        if (Bytes(root.Find(7)?.Data) is { } p) (_p7, _w7, _d7) = p;
        else
        {
            _p7 = new byte[(tx + 1) * (ty + 1)]; _w7 = tx + 1; _d7 = ty + 1;
            Array.Fill(_p7, (byte)(underground ? 0x20 : 0x10));
        }
    }

    static (float[], int, int)? Floats(ChunkSpan? c)
    {
        if (c is not { } g || g.Find(3) is not { } raw) return null;
        int w = g.GetInt(1), h = g.GetInt(2);
        if (w <= 0 || h <= 0) return null;
        var d = new float[w * h];
        var b = raw.Data.Bytes;
        for (int i = 0; i < d.Length && i * 4 + 4 <= b.Length; i++) d[i] = BitConverter.ToSingle(b.Slice(i * 4, 4));
        return (d, w, h);
    }

    static (byte[], int, int)? Bytes(ChunkSpan? c)
    {
        if (c is not { } g || g.Find(3) is not { } raw) return null;
        int w = g.GetInt(1), h = g.GetInt(2);
        if (w <= 0 || h <= 0) return null;
        var d = raw.Data.Bytes.ToArray();
        if (d.Length != w * h) Array.Resize(ref d, w * h);
        return (d, w, h);
    }

    /// <summary>FUN_0050f080: the height at a world (x, y).</summary>
    public float Height(float x, float y)
    {
        float u = x * 0.5f, v = y * 0.5f;
        float a = Bilinear(_h13, _w13, _d13, u, v);
        float s = Bilinear(_h5, _w5, _d5, u, v) + a;
        if (_underground)
        {
            int p = ByteBilinear(_p7, _w7, _d7, u, v);
            s = s - (float)((float)(p - 0x10) * 1.125f);
        }
        return s + _additional;
    }

    static void Indices(int n, int i, out int i0, out int i1)
    {
        i0 = i <= 0 ? 0 : i; if (i0 >= n - 1) i0 = n - 1;
        i1 = i + 1 <= 0 ? 0 : i + 1; if (i1 >= n - 1) i1 = n - 1;
    }

    /// <summary>FUN_0041fa40.</summary>
    static float Bilinear(float[] g, int sx, int sy, float u, float v)
    {
        int ix = (int)Math.Floor((double)u), iy = (int)Math.Floor((double)v);
        Indices(sx, ix, out int x0, out int x1);
        Indices(sy, iy, out int y0, out int y1);
        float A = g[y0 * sx + x0], B = g[y0 * sx + x1], C = g[y1 * sx + x0], D = g[y1 * sx + x1];
        float fx = u - (float)ix;
        float r0 = (float)((float)(B - A) * fx) + A;
        float r1 = (float)((float)(D - C) * fx) + C;
        float fy = v - (float)iy;
        return (float)((float)(r1 - r0) * fy) + r0;
    }

    /// <summary>FUN_0041fb80 (each lerp truncated to a byte).</summary>
    static int ByteBilinear(byte[] g, int sx, int sy, float u, float v)
    {
        int ix = (int)Math.Floor((double)u), iy = (int)Math.Floor((double)v);
        Indices(sx, ix, out int x0, out int x1);
        Indices(sy, iy, out int y0, out int y1);
        int A = g[y0 * sx + x0], B = g[y0 * sx + x1], C = g[y1 * sx + x0], D = g[y1 * sx + x1];
        float fx = u - (float)ix;
        int t0 = (byte)(int)((float)((float)(B - A) * fx) + (float)A);
        int t1 = (byte)(int)((float)((float)(D - C) * fx) + (float)C);
        float fy = v - (float)iy;
        return (byte)(int)((float)((float)(t1 - t0) * fy) + (float)t0);
    }

    /// <summary>The cell points of a field of the given bordered size on a scene mounted at (mountX, mountY).</summary>
    public ArenaCellHeights Cells(float mountX, float mountY, int borderedWidth, int borderedHeight)
    {
        var t = new ArenaCellHeights
        {
            OriginX = mountX + mountX, OriginY = mountY + mountY, Width = borderedWidth, Height = borderedHeight,
            Z = new float[borderedWidth * borderedHeight],
        };
        for (int y = 0; y < borderedHeight; y++)
        for (int x = 0; x < borderedWidth; x++)
            t.Z[y * borderedWidth + x] = Height(t.X(x), t.Y(y));
        return t;
    }

    /// <summary>
    /// The cell table of an AdventureFlybyScene record: MountPoint.Pos, AdditionalHeight and the Scenery map's terrain of
    /// the floor the scene plays on (FUN_00a57d10: GroundTerrain.bin, UndergroundTerrain.bin on floor 1; the floor is
    /// taken as the map's InitialFloor). Null when the scene has no readable terrain.
    /// </summary>
    internal static ArenaCellHeights? ForScene(XdbLoader x, XElement scene, string sceneFile, int borderedWidth, int borderedHeight)
    {
        try
        {
            static float F(XElement? e) =>
                e == null || string.IsNullOrWhiteSpace(e.Value) ? 0f : float.Parse(e.Value, CultureInfo.InvariantCulture);
            var mapRef = XdbRef.Parse((string?)scene.Element("Scenery")?.Attribute("href"), sceneFile);
            if (mapRef.IsEmpty || !x.FileSystem.Exists(mapRef.Path)) return null;
            var map = x.Load(mapRef.Path).Root;
            if (map == null) return null;
            int floor = int.TryParse((string?)map.Element("InitialFloor"), out var f) ? f : 0;
            var element = floor == 1 && (string?)map.Element("UndergroundTerrainFileName")?.Attribute("href") is { Length: > 0 }
                ? "UndergroundTerrainFileName" : "GroundTerrainFileName";
            var bin = XdbRef.Parse((string?)map.Element(element)?.Attribute("href"), mapRef.Path);
            if (bin.IsEmpty || !x.FileSystem.Exists(bin.Path)) return null;
            var pos = scene.Element("MountPoint")?.Element("Pos");
            var sampler = new ArenaTerrainSampler(x.FileSystem.ReadAllBytes(bin.Path), floor != 0, F(scene.Element("AdditionalHeight")));
            return sampler.Cells(F(pos?.Element("x")), F(pos?.Element("y")), borderedWidth, borderedHeight);
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or IndexOutOfRangeException or ArgumentException)
        {
            return null;
        }
    }
}
