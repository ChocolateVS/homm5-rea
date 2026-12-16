using H5.Assets.Terrain;

namespace H5.Assets.Tests;

public class RiverGeometryTests
{
    // 8×8 map at height 4, one water layer; chunk 10 = 255 on half-tile row y = 8 (a river across the middle).
    static TerrainData River(byte weight = 255)
    {
        int n = 8, hn = 2 * n + 1;
        var c10 = new byte[hn * hn];
        for (int x = 0; x < hn; x++) c10[8 * hn + x] = 255;
        var t = new TerrainData
        {
            TilesX = n, TilesY = n,
            Heights = new Grid<float>(n + 1, n + 1, Enumerable.Repeat(4f, (n + 1) * (n + 1)).ToArray()),
            HalfTileMap = new Grid<byte>(hn, hn, c10),
        };
        t.Layers.Add(new TerrainLayer { Weights = new Grid<byte>(n + 1, n + 1, Enumerable.Repeat((byte)255, (n + 1) * (n + 1)).ToArray()) });
        t.Layers.Add(new TerrainLayer { Weights = new Grid<byte>(n + 1, n + 1, Enumerable.Repeat(weight, (n + 1) * (n + 1)).ToArray()) });
        return t;
    }

    [Fact]
    public void TheRecordsCarveTheBedByChunk10()
    {
        var rec = RiverGeometry.Records(River());
        Assert.Equal(4f, rec[3, 3]);
        Assert.Equal(4f - 255f / 128f, rec[3, 8]);
    }

    [Fact]
    public void TheVertexNormalIsTheRecordGradientsAddedToUp()
    {
        // 2×2 tiles, a ramp of 1 per tile along x: f1 along x = 0, 0.5, 1, 1.5, 2 → f3 = f1(x − 1) − f1(x + 1) = −1 inside.
        var t = new TerrainData { TilesX = 2, TilesY = 2, Heights = new Grid<float>(3, 3, new float[] { 0, 1, 2, 0, 1, 2, 0, 1, 2 }) };
        var (f2, f3) = RiverGeometry.Gradients(t, false);
        Assert.Equal(-1f, f3[2, 2]);
        Assert.Equal(0f, f2[2, 2]);
        Assert.Equal(0f, f3[0, 2]); // border records: not written by 00c0e5b0
        var (x, y, z) = RiverGeometry.NormalAt(f2, f3, 2, 2);
        Assert.Equal(-MathF.Sqrt(0.5f), x, 5);
        Assert.Equal(0f, y, 5);
        Assert.Equal(MathF.Sqrt(0.5f), z, 5);
    }

    [Fact]
    public void TheGradientsComeFromF1WithChunk7AndTheCarvedBeds()
    {
        // Flat ground, chunk 7 = 16, 8, 0 along y on an underground floor (k = 1.125): f1 rows −18, −13.5, −9, −4.5, 0.
        var t = new TerrainData
        {
            TilesX = 2, TilesY = 2,
            Heights = new Grid<float>(3, 3, new float[9]),
            VertexFlags = new Grid<byte>(3, 3, new byte[] { 16, 16, 16, 8, 8, 8, 0, 0, 0 }),
        };
        var (f2, _) = RiverGeometry.Gradients(t, true);
        Assert.Equal(-9f, f2[2, 2]);
        Assert.Equal(-9f, f2[2, 1]);
        // The river's bed (chunk 10 = 255 on half-tile row 8) is carved into f1 as into f0.
        var (r2, r3) = RiverGeometry.Gradients(River(), true);
        Assert.Equal(255f / 128f, r2[3, 7]);
        Assert.Equal(-255f / 128f, r2[3, 9]);
        Assert.Equal(0f, r3[3, 8]);
    }

    [Fact]
    public void TheGroundFloorTakesChunk7AtAnEighthWhateverTheChunk14Byte()
    {
        // 00c0faa0 overwrites +0x64 (the chunk 14 byte, 9 on stock A2M5) with "floor ≠ 0": the ground's k is 0.125.
        var t = new TerrainData
        {
            TilesX = 2, TilesY = 2, Flags14 = 9,
            Heights = new Grid<float>(3, 3, new float[] { 2, 2, 2, 3, 3, 3, 4, 4, 4 }),
            VertexFlags = new Grid<byte>(3, 3, new byte[] { 16, 16, 16, 24, 24, 24, 32, 32, 32 }),
        };
        var f1 = RiverGeometry.Records1(t, false);
        Assert.Equal(0f, f1[2, 0]);
        Assert.Equal(0f, f1[2, 4]);
        Assert.Equal(-32f, RiverGeometry.Records1(t, true)[2, 4]);
        // A missing chunk 7 is the load's fill: 0x10 on the ground, 0x20 underground.
        t.VertexFlags = null;
        Assert.Equal(0f, RiverGeometry.Records1(t, false)[0, 0]);
        Assert.Equal(2f - 36f, RiverGeometry.Records1(t, true)[0, 0]);
    }

    [Fact]
    public void TheLayerWeightRemapFollowsTheTerraQualityRow()
    {
        // Row 0 (the default): min(255, 2b); row 4 (40, 32): min(255, 4 · (b − 40)).
        Assert.Equal(0, RiverGeometry.Remap(0));
        Assert.Equal(200, RiverGeometry.Remap(100));
        Assert.Equal(255, RiverGeometry.Remap(128));
        Assert.Equal(0, RiverGeometry.Remap(30, 4));
        Assert.Equal(40, RiverGeometry.Remap(50, 4));
        Assert.Equal(37, RiverGeometry.Remap(25, 1)); // 20 · 15 >> 3
    }

    [Fact]
    public void AnUnmarkedTileIsFourTrianglesAroundItsCentre()
    {
        var tris = RiverGeometry.TileTriangles(0, 0, (_, _) => false).ToList();
        Assert.Equal(4, tris.Count);
        Assert.All(tris, t => Assert.Equal((2, 2), t.C));
        // Marked edge midpoints: each edge splits into four triangles.
        Assert.Equal(16, RiverGeometry.TileTriangles(0, 0, (_, _) => true).Count());
        // Fine tile with no marked midpoint on an edge: three triangles on each unmarked edge.
        Assert.Equal(4 + 3 * 3, RiverGeometry.TileTriangles(0, 0, (x, y) => x == 1 && y == 0).Count());
    }

    [Fact]
    public void TheWaterSitsPoint4UnderTheGroundWithTheC10Ramp()
    {
        var pieces = RiverGeometry.BuildWater(River(), new[] { 1 });
        var p = Assert.Single(pieces);
        var full = p.Vertices.Where(v => v.Y == 8).ToList();
        Assert.NotEmpty(full);
        Assert.All(full, v => { Assert.Equal(255, v.Alpha); Assert.Equal(3.6f, v.Height, 2); });
        // A quarter tile off the river: the ramp read bilinearly (255 * 0.5) = 127; half a tile off: 0.
        Assert.All(p.Vertices.Where(v => v.Y == 7.5f || v.Y == 8.5f), v => Assert.Equal(127, v.Alpha));
        Assert.All(p.Vertices.Where(v => v.Y == 7 || v.Y == 9), v => Assert.Equal(0, v.Alpha));
        Assert.Empty(RiverGeometry.BuildWater(River(0), new[] { 1 }));
    }
}
