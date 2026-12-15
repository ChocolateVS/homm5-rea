using H5.Assets.Terrain;

namespace H5.Assets.Tests;

public class SeaGeometryTests
{
    static TerrainData Terrain(int tiles, Func<int, int, byte> level) => new()
    {
        TilesX = tiles, TilesY = tiles,
        Heights = new Grid<float>(tiles + 1, tiles + 1, new float[(tiles + 1) * (tiles + 1)]),
        VertexFlags = new Grid<byte>(tiles + 1, tiles + 1,
            Enumerable.Range(0, (tiles + 1) * (tiles + 1)).Select(i => level(i % (tiles + 1), i / (tiles + 1))).ToArray()),
    };

    [Fact]
    public void TheVertexOpacityFollowsTheLevel()
    {
        Assert.Equal(255, SeaGeometry.AlphaOf(0));     // 16 · 15.9375 = 255
        Assert.Equal(128, SeaGeometry.AlphaOf(8));     // 127.5 rounds to even
        Assert.Equal(16, SeaGeometry.AlphaOf(15));     // 15.9375
        Assert.Equal(0, SeaGeometry.AlphaOf(0x10));
        Assert.Equal(0, SeaGeometry.AlphaOf(0x20));
    }

    [Fact]
    public void ATileWithAnyLowCornerGetsAFanAtTheSeaHeight()
    {
        // 8×8 map: vertex (0, 0) is sea bed, the rest land.
        var t = Terrain(8, (x, y) => (byte)(x == 0 && y == 0 ? 0 : 0x10));
        var patches = SeaGeometry.Build(t);
        var p = Assert.Single(patches);
        Assert.Equal(12, p.Indices.Count);              // one tile, four triangles
        Assert.Equal(5, p.Vertices.Count);              // four corners + centre
        var centre = p.Vertices[p.Indices[0]];
        Assert.Equal(255 >> 2, centre.Alpha);
        Assert.Equal(0.5f, centre.MapX);
        Assert.Equal(0.5f / 8, centre.U);
        Assert.All(p.Vertices, v => Assert.Equal(1.5f, v.Height));
    }

    [Fact]
    public void TheFourTilesAroundOneLowVertexGetWaterAndAllLandNone()
    {
        // All corners at level 0x20 except one at 0x0f (opacity 16); a tile whose corners are all ≥ 0x10 has opacity 0 and no water.
        var t = Terrain(8, (x, y) => (byte)(x == 1 && y == 1 ? 0x0f : 0x20));
        var p = Assert.Single(SeaGeometry.Build(t));
        Assert.Equal(4 * 12, p.Indices.Count);          // the four tiles around (1, 1)
        Assert.All(p.Vertices, v => Assert.Equal(1.5f, v.Height));
        Assert.Empty(SeaGeometry.Build(Terrain(8, (_, _) => 0x20)));
    }
}
