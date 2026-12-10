namespace H5.Assets.Geometry;

/// <summary>
/// A scene's baked lightmaps: bin/Lightmaps/&lt;ArenaDesc uid&gt; (only the eight town screens have one: Haven and Inferno
/// 1 page, Academy / Dungeon / Fortress / Sylvan / Stronghold 2, Necropolis 4). From H5_Game.exe: NGScene::CLightmapsLoader
/// (vtable 00e552e0) reads it with the binary saver; FUN_008ed810 makes one NGScene::CLightmapTexture (vtable 00e54dbc,
/// ctor 008f1760) per element of the page vector (16 bytes each, 008ed3a0: element = width +8, height +0xc, pixels),
/// and the texture's recalc 00cb0260 creates a width × height texture with one mip level, format 6 = D3DFMT_A8R8G8B8
/// (00c31960 → 00c32ab0, format table 00c2fc60: default 0x15), no wrap flag, and copies the rows unchanged.
/// File: the saver's object table, the object in top chunk 2 → 1 → 1, its page vector in chunk 3 (2 = count, 1 = one
/// element each: 1 = width, 2 = height, 3 = width·height·4 bytes B, G, R, A, rows top to bottom).
/// </summary>
public sealed class LightmapFile
{
    public readonly record struct Page(int Width, int Height, int Offset);

    public byte[] Data { get; }
    public List<Page> Pages { get; } = new();

    LightmapFile(byte[] data) => Data = data;

    /// <summary>The page's texels as stored (B, G, R, A per texel).</summary>
    public ReadOnlySpan<byte> Bgra(int page)
    {
        var p = Pages[page];
        return Data.AsSpan(p.Offset, p.Width * p.Height * 4);
    }

    /// <summary>The page's texels reordered to R, G, B, A (for engines without a BGRA format).</summary>
    public byte[] Rgba(int page)
    {
        var src = Bgra(page);
        var dst = new byte[src.Length];
        for (int i = 0; i < src.Length; i += 4)
        {
            dst[i] = src[i + 2]; dst[i + 1] = src[i + 1]; dst[i + 2] = src[i]; dst[i + 3] = src[i + 3];
        }
        return dst;
    }

    public static LightmapFile Decode(byte[] d)
    {
        Chunk Child(Chunk parent, byte id) =>
            NivalChunks.Find(NivalChunks.Read(d, parent), id) ?? throw new InvalidDataException($"lightmaps: no chunk {id}");
        var top = NivalChunks.Find(NivalChunks.Read(d, 0, d.Length), 2) ?? throw new InvalidDataException("lightmaps: no object chunk");
        var vector = Child(Child(Child(top, 1), 1), 3);
        var f = new LightmapFile(d);
        foreach (var el in NivalChunks.StructVectorElements(d, vector))
        {
            var ch = NivalChunks.Read(d, el);
            int w = NivalChunks.Find(ch, 1) is { } cw ? NivalChunks.ReadInt(d, cw) : 0;
            int h = NivalChunks.Find(ch, 2) is { } chh ? NivalChunks.ReadInt(d, chh) : 0;
            var px = NivalChunks.Find(ch, 3) ?? throw new InvalidDataException("lightmaps: page without pixels");
            if (w <= 0 || h <= 0 || px.Length != w * h * 4)
                throw new InvalidDataException($"lightmaps: page {w}x{h} with {px.Length} bytes");
            f.Pages.Add(new Page(w, h, px.Offset));
        }
        return f;
    }
}
