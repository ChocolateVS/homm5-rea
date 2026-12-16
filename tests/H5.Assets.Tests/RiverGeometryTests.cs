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
