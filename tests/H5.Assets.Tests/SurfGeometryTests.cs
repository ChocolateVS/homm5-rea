using H5.Assets.Terrain;

namespace H5.Assets.Tests;

public class SurfGeometryTests
{
    // 8×8 tiles; sea (level 0) for x ≤ 3, land (level 16) beyond: a straight coast along x = 3..4.
    static TerrainData Coast() => new()
    {
        TilesX = 8, TilesY = 8,
        Heights = new Grid<float>(9, 9, new float[81]),
        VertexFlags = new Grid<byte>(9, 9, Enumerable.Range(0, 81).Select(i => (byte)(i % 9 <= 3 ? 0 : 16)).ToArray()),
    };

    [Fact]
    public void AStraightCoastGetsOneSurfPointPerCellFacingTheLand()
    {
        var p = Assert.Single(SurfGeometry.Build(Coast()));
        // Eight cells (x = 3, y = 0..7), key FF 00 00 FF: row 9, offset (.5, .5), direction (1, 0).
        Assert.Equal(8 * 10, p.Vertices.Count);
        Assert.Equal(8 * 4 * 6, p.Indices.Count);
        var v = p.Vertices.Take(10).ToList();
        // C0 = P − 2t − d with P = (7, 1), t = (0, −1): A_k = (7 − 1 − 2, 1 + 2 − k), B_k = (6, 3 − k).
        for (int k = 0; k < 5; k++)
        {
            Assert.Equal((4f, 3f - k), (v[2 * k].X, v[2 * k].Y));
            Assert.Equal((6f, 3f - k), (v[2 * k + 1].X, v[2 * k + 1].Y));
            Assert.Equal(SurfGeometry.Alphas[k], v[2 * k].Alpha);
            Assert.Equal(k * 0.125f + 1f, v[2 * k].U);
            Assert.Equal(k * 0.125f + 2f, v[2 * k + 1].U);
            Assert.Equal(v[2 * k].V + 1f, v[2 * k + 1].V, 3);
            Assert.Equal(0f, v[2 * k].DispY);
            // Type 0: amplitude 2 − f · 1, f in [−0.5, 0.5).
            Assert.InRange(v[2 * k].DispX, 1.5f, 2.5f);
        }
        Assert.All(p.Vertices, x => Assert.Equal(SurfGeometry.Height, x.Z));
    }

    [Fact]
    public void NoSeaNoSurf()
    {
        var t = Coast();
        t.VertexFlags = new Grid<byte>(9, 9, Enumerable.Repeat((byte)16, 81).ToArray());
        Assert.Empty(SurfGeometry.Build(t));
    }

    [Fact]
    public void TheCrtRandIsTheMsvcLcg()
    {
        var r = new SurfGeometry.CrtRand();
        Assert.Equal(new[] { 41, 18467, 6334 }, new[] { r.Next(), r.Next(), r.Next() });
    }
}
