namespace H5.Assets.Terrain;

/// <summary>
/// Writes GroundTerrain.bin / UndergroundTerrain.bin in the layout the exe's map save produces (STerrainInfo, serializer
/// 004faaf0; docs/formats/terrain.md): the Nival chunk container — <c>[id:u8][len][payload]</c>, the length shifted left
/// by one in one byte below 128, else in four bytes with the low bit set — holding <c>[4] version</c>, then
/// <c>[1]{[1]{terrain}}</c> and three empty chunks <c>[0] [2] [5]</c>. The terrain: <c>[2] W, [3] H</c>, <c>[4]</c>
/// layers (<c>[2]</c> count, a <c>[1]{[2] weights grid, [3]{[3] tile href}}</c> per layer), the grids <c>[5]</c>
/// heights, <c>[7]</c> levels, <c>[8]</c>, <c>[10]</c> the half-tile depth grid, <c>[13]</c>, then <c>[14]</c> a byte,
/// <c>[15]</c> and <c>[16]</c>; a grid is <c>{[1] w, [2] h, [3] data}</c>, an empty one <c>{[1] 0, [2] 0}</c>.
/// Checked against every exe-written map of both installs (the reader and this writer give the same bytes back).
/// </summary>
public static class TerrainWriter
{
    public static byte[] Write(TerrainData t)
    {
        int vw = t.TilesX + 1, vh = t.TilesY + 1;
        var body = new MemoryStream();
        Chunk(body, 2, Int(t.TilesX));
        Chunk(body, 3, Int(t.TilesY));
        var layers = new MemoryStream();
        Chunk(layers, 2, Int(t.Layers.Count));
        foreach (var l in t.Layers)
        {
            var el = new MemoryStream();
            Chunk(el, 2, Grid(l.Weights.Width, l.Weights.Height, l.Weights.Data));
            var name = new MemoryStream();
            Chunk(name, 3, System.Text.Encoding.UTF8.GetBytes(TileHref(l.TilePath)));
            Chunk(el, 3, name.ToArray());
            Chunk(layers, 1, el.ToArray());
        }
        Chunk(body, 4, layers.ToArray());
        Chunk(body, 5, FloatGrid(t.Heights));
        Chunk(body, 7, ByteGrid(t.VertexFlags, vw, vh));
        Chunk(body, 8, ByteGrid(t.VertexMap8, vw, vh));
        Chunk(body, 10, ByteGrid(t.HalfTileMap, 2 * t.TilesX + 1, 2 * t.TilesY + 1));
        Chunk(body, 13, t.Heights2 is { } h2 ? FloatGrid(h2) : Grid(0, 0, null));
        Chunk(body, 14, new[] { t.Flags14 });
        Chunk(body, 15, ByteGrid(t.VertexMap15, vw, vh, 1));
        Chunk(body, 16, Grid(0, 0, null));
        var inner = new MemoryStream();
        Chunk(inner, 1, body.ToArray());
        var file = new MemoryStream();
        Chunk(file, 4, Int(4));
        Chunk(file, 1, inner.ToArray());
        Chunk(file, 0, Array.Empty<byte>());
        Chunk(file, 2, Array.Empty<byte>());
        Chunk(file, 5, Array.Empty<byte>());
        return file.ToArray();
    }

    /// <summary>The tile reference as the file holds it: "/&lt;path&gt;#xpointer(/AdvMapTile)".</summary>
    public static string TileHref(string path) => "/" + path.TrimStart('/') + "#xpointer(/AdvMapTile)";

    static byte[] ByteGrid(Grid<byte>? g, int w, int h, byte fill = 0) =>
        g != null ? Grid(g.Width, g.Height, g.Data) : Grid(w, h, Enumerable.Repeat(fill, w * h).ToArray());

    static byte[] FloatGrid(Grid<float> g)
    {
        var d = new byte[g.Data.Length * 4];
        for (int i = 0; i < g.Data.Length; i++) BitConverter.TryWriteBytes(d.AsSpan(i * 4), g.Data[i]);
        return Grid(g.Width, g.Height, d);
    }

    static byte[] Grid(int w, int h, byte[]? data)
    {
        var s = new MemoryStream();
        Chunk(s, 1, Int(w));
        Chunk(s, 2, Int(h));
        if (data != null) Chunk(s, 3, data);
        return s.ToArray();
    }

    static byte[] Int(int v) => BitConverter.GetBytes(v);

    /// <summary>One chunk: the id, the length (one byte len·2 below 128, else four bytes len·2 + 1) and the payload.</summary>
    public static void Chunk(Stream s, byte id, byte[] payload)
    {
        s.WriteByte(id);
        int n = payload.Length;
        if (n < 0x80) s.WriteByte((byte)(n << 1));
        else s.Write(BitConverter.GetBytes((n << 1) | 1));
        s.Write(payload);
    }
}
