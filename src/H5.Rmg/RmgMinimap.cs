using H5.Adventure.Map;
using H5.Assets.Textures;
using H5.Core.IO;
using H5.Core.Numerics;
using H5.Core.Xdb;

namespace H5.Rmg;

/// <summary>
/// The minimap textures a map save writes (H5_Game.exe 0x0090a380 → 0x00c1d4f0 builds them, 0x00c1dad0 saves them as
/// <c>minimap_floor_NN.dds</c> / <c>.xdb</c>; the RMG screen's slideshow 0x006f5520 / 0x006f5260 shows them).
/// <para>Per floor (surface first when the map has one, then the underground; NN counts from 01), 0x00c1d4f0 makes two
/// square ARGB buffers: the terrain buffer of the adventure minimap (0x00c1c520 on a buffer of the map size less twice
/// the border, 0x00c1ca60) and an icon layer of 256 × 256 (0x00c1ca60(0x100), cleared). After starting the map's players
/// (0x00c9fa80(1)) it lists the floor's objects (0x00c1d2c0) and draws the flagged ones (0x00c1cf00 → 0x00c1cd70:
/// Town_%d, Mine_%d or Object_%d of the owner's colour), then the subterranean gates (0x00c1cf80, UnderworldExitEnter)
/// and the citadels (0x00c1d090, Town_1) — no heroes, caravans or ships — at 0x00c1c720 (the object's tile plus the mean
/// of its cell offsets) mapped by the transform object of 0x0090f930 (vf 0 = 0x00c1c460): x' = (x − b)·256 / (W − 2b),
/// y' = 256 − (y − b)·256 / (W − 2b).</para>
/// <para>0x00c1dad0 resamples both buffers to 256 × 256 with 0x00b849b0 filter 6 (Lanczos3, <see cref="Resample"/>; the
/// icon layer is already that size, which 0x00b849b0 copies) and 0x00c1e820 composes them: the icon pixel where its
/// alpha is not 0, else the terrain pixel. The texture is saved as an uncompressed A8R8G8B8 DDS with one mip.</para>
/// Every float operation follows the game's x87 control word (24-bit precision, round toward zero: <see cref="X87"/>).
/// </summary>
public static class RmgMinimap
{
    /// <summary>The icon layer's size and the saved texture's (0x0090a3e1: 0x100 × 0x100).</summary>
    public const int Size = 256;

    /// <summary>The minimap's icon set (0x00dc77f0: the static resource 0x00ff8978).</summary>
    public const string IconList = "UI/AdventureScreen-FPP-2/MinimapTextures.(WindowRelatedTextures).xdb";


    /// <summary>The data the build reads: tile minimap colours and the icon images.</summary>
    public sealed class Sources
    {
        readonly XdbLoader _xdb;
        readonly Dictionary<string, uint?> _tiles = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, RgbaImage?>? _icons;

        public Sources(XdbLoader xdb) => _xdb = xdb;

        uint? _water;
        /// <summary>
        /// The water colour of 0x00c1c520's fourth argument: the save passes the generator's +0xa0 (0x0090a4f3), InitialParams
        /// +0x90 (copied by 0x00910880), which the screen's Create 0x007993a0 sets from UIGameRoot +0x260 =
        /// MinimapPanelParams.DeepWaterColor (reader 0x00522ac0; -16613895 = 0xff027df9 in both data sets). The HUD's own
        /// colour is the constant 0x00f349f8 (0x005acd00).
        /// </summary>
        public uint WaterColour => _water ??= (string?)_xdb.Load("UI/UIGameRoot.(UIGameRoot).xdb").Root?
            .Element("MinimapPanelParams")?.Element("DeepWaterColor") is { } v ? (uint)X87.ParseInt(v) : 0xff027df9u;

        /// <summary>
        /// An AdvMapTile's MinimapColor as 0x00c1c520 packs it: each channel (int)(c·255) under the game's control word
        /// (FMUL chopped to 24 bits, FISTP truncating), the low byte kept; null for a missing tile.
        /// </summary>
        public uint? TileColour(string? tilePath)
        {
            if (string.IsNullOrEmpty(tilePath)) return null;
            if (_tiles.TryGetValue(tilePath, out var c)) return c;
            uint? r = null;
            if (_xdb.FileSystem.Exists(tilePath))
            {
                var mc = _xdb.Load(tilePath).Root?.Element("MinimapColor");
                // The descriptor's text through the engine's own conversion (0x00a487b0).
                static float F(System.Xml.Linq.XElement? e) => X87.ParseFloat((string?)e);
                static uint B(float v) => (uint)(int)X87.Mul(v, 255.0) & 0xff;
                r = B(F(mc?.Element("x"))) << 16 | B(F(mc?.Element("y"))) << 8 | B(F(mc?.Element("z")));
            }
            return _tiles[tilePath] = r;
        }

        /// <summary>The icon named <paramref name="name"/> in <see cref="IconList"/> (0x00c1cc70: an exact name match), decoded.</summary>
        public RgbaImage? Icon(string name)
        {
            if (_icons == null)
            {
                _icons = new(StringComparer.Ordinal);
                if (_xdb.FileSystem.Exists(IconList))
                    foreach (var item in _xdb.Load(IconList).Root?.Element("textures")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
                    {
                        if ((string?)item.Element("TextureName") is not { } n || _icons.ContainsKey(n)) continue;
                        _icons[n] = LoadTexture((string?)item.Element("Texture")?.Attribute("href"), IconList);
                    }
            }
            return _icons.TryGetValue(name, out var img) ? img : null;
        }

        RgbaImage? LoadTexture(string? href, string from)
        {
            if (string.IsNullOrEmpty(href)) return null;
            var path = XdbRef.Parse(href, from).Path;
            if (!_xdb.FileSystem.Exists(path)) return null;
            var dest = (string?)_xdb.Load(path).Root?.Element("DestName")?.Attribute("href");
            if (string.IsNullOrEmpty(dest)) return null;
            var dds = XdbRef.Parse(dest, path).Path;
            return _xdb.FileSystem.TryReadAllBytes(dds, out var bytes) ? DdsDecoder.Decode(bytes) : null;
        }
    }

    /// <summary>The floors 0x00c1d4f0 makes textures for: 0 when the map has a surface, then 1 when it has an underground.</summary>
    public static IEnumerable<int> Floors(AdvMap m)
    {
        for (int f = m.HasSurface ? 0 : 1; f <= (m.HasUnderground ? 1 : 0); f++) yield return f;
    }

    /// <summary>The composed 256 × 256 texture of a floor, ARGB per pixel, top row first.</summary>
    public static uint[] Build(AdvMap m, int floor, Sources src)
    {
        int n = Math.Max(1, m.TilesX - 2 * m.BorderSize);
        var terrain = Resample(TerrainBuffer(m, floor, src), n, n, Size, Size);
        var icons = IconLayer(m, floor, src);
        return Compose(icons, terrain);
    }

    /// <summary>
    /// 0x00c1c520 for the save: one pixel per tile of the floor without its border, the bottom row first (row N − 1 − y),
    /// with the land bitmap of the started map (the objects' blocked tiles and the blocking tile kinds).
    /// </summary>
    public static uint[] TerrainBuffer(AdvMap m, int floor, Sources src)
    {
        int b = m.BorderSize, n = Math.Max(1, m.TilesX - 2 * b);
        var buf = new uint[n * n];
        Array.Fill(buf, 0xff000000u);
        var f = m.Floor(floor);
        if (f?.Data == null) return buf;
        var t = f.Data;
        var px = TerrainPassability.MinimapColours(f, li => src.TileColour(t.Layers[li].TilePath), src.WaterColour,
            m.Objects.Where(o => o.Pos.Floor == floor).SelectMany(o => o.BlockedTiles).Select(p => (p.X, p.Y)));
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int tx = b + x, ty = b + y;
                if (tx < f.Width && ty < f.Height) buf[(n - 1 - y) * n + x] = px[ty * f.Width + tx];
            }
        return buf;
    }

    /// <summary>
    /// The icon layer (256 × 256, cleared to 0) as 0x00c1d4f0 fills it: the flagged objects (0x00c1cf00), then the
    /// subterranean gates (0x00c1cf80), then the citadels (0x00c1d090), in the floor's object order.
    /// </summary>
    public static uint[] IconLayer(AdvMap m, int floor, Sources src)
    {
        var layer = new uint[Size * Size];
        var live = m.Objects.Where(o => o.Pos.Floor == floor).ToList();
        foreach (var o in live.Where(IsFlagged))
        {
            int colour = OwnerColour(m, o.Owner);
            if (colour is < 0 or > 8) continue;   // 0x00c1cd70
            string kind = o.Kind == ObjectKind.Town ? "Town_" : o.Kind is ObjectKind.Mine or ObjectKind.AbandonedMine ? "Mine_" : "Object_";
            Blit(layer, src.Icon(kind + colour), Point(m, o));
        }
        foreach (var o in live.Where(o => !IsFlagged(o) && o.Kind == ObjectKind.Building && o.Shared.Type == "BUILDING_SUBTERRA_GATE"))
            Blit(layer, src.Icon("UnderworldExitEnter"), Point(m, o));
        foreach (var o in live.Where(o => o.Shared.Type is "BUILDING_BIARA_CITADEL" or "BUILDING_DEMON_SOVEREIGN_CITADEL"))
            Blit(layer, src.Icon("Town_1"), Point(m, o));
        return layer;
    }

    /// <summary>
    /// Flagged map objects, the classes deriving from NWorld::IAdvMapFlagged (towns, mines, abandoned mines, dwarven
    /// warrens, garrisons, dwellings, and the buildings BUILDING_LIGHTHOUSE / BUILDING_DEN_OF_THIEVES, ctor 00bca960) —
    /// except the single-creature dwellings (shared type 0x54 BUILDING_FIRE_LAKE, 0x5e BUILDING_REFUGEE_CAMP, 0x5f
    /// BUILDING_ELEMENTAL_CONFLUX), which the exe's tooltip 009a6660 also shows unflagged and which the reference
    /// minimaps leave out (T_I2_RMG_Map_002: the Elemental Conflux at 5,11 has no icon). 0x00c1d2c0 (0x00c1d3a7..0x00c1d44f)
    /// lists an object whose flagged interface (vf 0x04) is live when its vf 0x18 part is null or that part's vf 0x08 says
    /// so; for a dwelling that is 0x009a5910: shared Type (+0xec) not 0x54 and not 0x5e..0x5f.
    /// </summary>
    public static bool IsFlagged(MapObject o) => o.Kind is ObjectKind.Town or ObjectKind.Mine or ObjectKind.AbandonedMine
        or ObjectKind.DwarvenWarren or ObjectKind.Garrison
        || o.Kind == ObjectKind.Dwelling && o.Shared.Type is not ("BUILDING_FIRE_LAKE" or "BUILDING_REFUGEE_CAMP" or "BUILDING_ELEMENTAL_CONFLUX")
        || o.Kind == ObjectKind.Building && o.Shared.Type is "BUILDING_LIGHTHOUSE" or "BUILDING_DEN_OF_THIEVES";

    static readonly string[] ColourOrder = { "WHITE", "RED", "BLUE", "GREEN", "YELLOW", "ORANGE", "TEAL", "PURPLE", "TAN" };

    /// <summary>The flagged vf 0xc colour: the owner's PCOLOR index (1 red .. 8 tan), 0 for a neutral object.</summary>
    static int OwnerColour(AdvMap m, int owner)
    {
        if (owner < 0) return 0;
        var p = m.Players.FirstOrDefault(p => p.Index == owner);
        if (p == null) return 0;
        var name = p.Colour.Replace("PCOLOR_", "", StringComparison.OrdinalIgnoreCase).ToUpperInvariant();
        if (name == "BROWN") name = "TAN";
        int i = Array.IndexOf(ColourOrder, name);
        return i < 0 ? owner + 1 : i;
    }

    /// <summary>
    /// 0x00c1c720 then 0x00c1c460, converted by FISTP (truncating): the tile plus the mean of the blocked and active
    /// cell offsets ((1 / n)·sum, chopped), mapped to the 256 layer.
    /// </summary>
    public static (int X, int Y) Point(AdvMap m, MapObject o)
    {
        var (px, py) = Centre(o);
        return ToLayer(px, py, m.BorderSize, m.TilesX, m.TilesX, Size);
    }

    /// <summary>
    /// 0x00c1c720: the object's tile plus the mean of its blocked and active cell offsets, (1 / n)·sum in the game's
    /// x87 precision (no division for a single cell; an object without cells, a ship, is its tile).
    /// </summary>
    public static (float X, float Y) Centre(MapObject o)
    {
        var cells = o.BlockedTiles.Concat(o.ActiveTiles).ToList();
        int sx = 0, sy = 0;
        foreach (var t in cells) { sx += t.X - o.Pos.X; sy += t.Y - o.Pos.Y; }
        float fx = sx, fy = sy;
        if (cells.Count > 1)
        {
            float inv = X87.Div(1.0, cells.Count);
            fx = X87.Mul(inv, sx);
            fy = X87.Mul(sy, inv);
        }
        return (X87.Add(fx, o.Pos.X), X87.Add(fy, o.Pos.Y));
    }

    /// <summary>
    /// The minimap transform of the save (0x00c1c460, size 256, the map's width for both axes) and of the adventure
    /// HUD (005ac8d0, size 172, width and height): x' = (x − b)·S / (W − 2b), y' = S − (y − b)·S / (H − 2b), in the
    /// game's x87 precision; the blit (0x00c1cae0) takes the point truncated (FISTP under the chop control word).
    /// </summary>
    public static (int X, int Y) ToLayer(float px, float py, int border, int width, int height, int size)
    {
        float x = X87.Div(X87.Mul(X87.Sub(px, border), size), width - 2 * border);
        float y = X87.Sub(size, X87.Div(X87.Mul(X87.Sub(py, border), size), height - 2 * border));
        return ((int)x, (int)y);
    }

    /// <summary>0x00c1cae0: the icon centred on the point (top-left at point − size / 2), pixels with alpha 0 skipped.</summary>
    static void Blit(uint[] layer, RgbaImage? icon, (int X, int Y) at)
    {
        if (icon == null) return;
        int w = icon.Width, h = icon.Height, x0 = at.X - w / 2, y0 = at.Y - h / 2;
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
            {
                int x = x0 + c, y = y0 + r;
                if (x < 0 || y < 0 || x >= Size || y >= Size) continue;
                int i = (r * w + c) * 4;
                byte a = icon.Pixels[i + 3];
                if (a == 0) continue;
                layer[y * Size + x] = (uint)a << 24 | (uint)icon.Pixels[i] << 16 | (uint)icon.Pixels[i + 1] << 8 | icon.Pixels[i + 2];
            }
    }

    /// <summary>0x00c1e820: the icon pixel where its alpha is not 0, else the terrain pixel.</summary>
    public static uint[] Compose(uint[] icons, uint[] terrain)
    {
        var r = new uint[icons.Length];
        for (int i = 0; i < r.Length; i++) r[i] = (icons[i] >> 24) != 0 ? icons[i] : terrain[i];
        return r;
    }

    /// <summary>
    /// The saved texture file (0x00c1dad0 → texture save, TF_8888, one mip): a 128-byte DDS header (flags CAPS | HEIGHT |
    /// WIDTH | PITCH | PIXELFORMAT | MIPMAPCOUNT, pitch width·4, 1 mip, RGB | ALPHAPIXELS 32-bit with masks
    /// 00ff0000 / 0000ff00 / 000000ff / ff000000, caps COMPLEX | TEXTURE | MIPMAP — as in the reference maps' files) and
    /// the pixels as B, G, R, A bytes, top row first.
    /// </summary>
    public static byte[] Dds(uint[] px, int w = Size, int h = Size)
    {
        var d = new byte[128 + px.Length * 4];
        void U(int at, uint v) => BitConverter.TryWriteBytes(d.AsSpan(at), v);
        U(0, 0x20534444); U(4, 124); U(8, 0x0002100f); U(12, (uint)h); U(16, (uint)w); U(20, (uint)w * 4); U(28, 1);
        U(76, 32); U(80, 0x41); U(88, 32); U(92, 0x00ff0000); U(96, 0x0000ff00); U(100, 0x000000ff); U(104, 0xff000000);
        U(108, 0x00401008);
        Buffer.BlockCopy(px, 0, d, 128, px.Length * 4);
        return d;
    }

    /// <summary>The texture descriptor 0x00c1dad0 writes next to it (REGULAR, CONVERT_ORDINARY, 256 × 256, InstantLoad, StandardExport).</summary>
    public static string TextureXdb(string ddsName) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Texture>\n\t<SrcName href=\"\"/>\n\t<DestName href=\"" + ddsName + "\"/>\n" +
        "\t<Type>REGULAR</Type>\n\t<ConversionType>CONVERT_ORDINARY</ConversionType>\n\t<AddrType>CLAMP</AddrType>\n\t<Format>TF_8888</Format>\n" +
        $"\t<Width>{Size}</Width>\n\t<Height>{Size}</Height>\n\t<MappingSize>0</MappingSize>\n\t<NMips>1</NMips>\n\t<Gain>0</Gain>\n" +
        "\t<AverageColor>0</AverageColor>\n\t<InstantLoad>true</InstantLoad>\n\t<IsDXT>false</IsDXT>\n\t<FlipY>false</FlipY>\n" +
        "\t<StandardExport>true</StandardExport>\n\t<UseS3TC>false</UseS3TC>\n</Texture>\n";

    // ---- 0x00b849b0, filter 6 ----

    /// <summary>
    /// 0x00b849b0 with filter 6: Schumacher's two-pass zoom (Graphics Gems III) — rows first into a dw × sh buffer, then
    /// columns. Contributors per destination index i: centre = (i + 0.5)·(1/scale) − 0.5, j from ceil(centre − 3) to
    /// floor(centre + 3) (support 3 × (1/scale) when shrinking, the kernel argument and weight then scaled by scale);
    /// j below 0 reads −j, j at or past the end 2n − j − 1; weights are not normalised. Each channel sums
    /// byte·weight in contributor order and stores (int)(0.5 + sum) clamped to 0..255. Equal sizes copy (0x00902b20).
    /// </summary>
    public static uint[] Resample(uint[] src, int sw, int sh, int dw, int dh)
    {
        if (sw == dw && sh == dh) return (uint[])src.Clone();
        var xc = Contributors(dw, sw);
        var yc = Contributors(dh, sh);
        var tmp = new uint[dw * sh];
        var line = new uint[Math.Max(sw, sh)];
        for (int k = 0; k < sh; k++)
        {
            Array.Copy(src, k * sw, line, 0, sw);
            for (int i = 0; i < dw; i++) tmp[k * dw + i] = Apply(line, xc[i]);
        }
        var dst = new uint[dw * dh];
        for (int i = 0; i < dw; i++)
        {
            for (int k = 0; k < sh; k++) line[k] = tmp[k * dw + i];
            for (int j = 0; j < dh; j++) dst[j * dw + i] = Apply(line, yc[j]);
        }
        return dst;
    }

    static uint Apply(uint[] line, (int Index, double Weight)[] c)
    {
        uint r = 0;
        for (int ch = 0; ch < 4; ch++)
        {
            float sum = 0f;
            foreach (var (idx, w) in c) sum = X87.AddExact(sum, X87.Mul((line[idx] >> (8 * ch)) & 0xff, w));
            int v = (int)X87.AddExact(0.5, sum);
            r |= (uint)(v >= 0xff ? 0xff : v < 0 ? 0 : v) << (8 * ch);
        }
        return r;
    }

    static (int, double)[][] Contributors(int dst, int src)
    {
        float scale = X87.Div(dst, src);
        var all = new (int, double)[dst][];
        if (scale >= 1f)
        {
            float inv = X87.Div(1.0, scale);
            for (int i = 0; i < dst; i++)
            {
                float centre = X87.Sub(X87.Mul(X87.AddExact(i, 0.5), inv), 0.5f);
                double lo = Math.Ceiling(X87.Sub(centre, 3f)), hi = Math.Floor(X87.Add(centre, 3f));
                var list = new List<(int, double)>();
                for (int j = (int)lo; j <= hi; j++)
                    list.Add((Mirror(j, src), Lanczos3(X87.Chop(centre - (double)j))));
                all[i] = list.ToArray();
            }
        }
        else
        {
            float inv = X87.Div(1.0, scale);
            float width = X87.Mul(3.0, inv);
            float fscale = X87.Div(1.0, inv);
            for (int i = 0; i < dst; i++)
            {
                float centre = X87.Sub(X87.Mul(X87.AddExact(i, 0.5), inv), 0.5f);
                double lo = Math.Ceiling(X87.Sub(centre, width)), hi = Math.Floor(X87.Add(centre, width));
                var list = new List<(int, double)>();
                for (int j = (int)lo; j <= hi; j++)
                    list.Add((Mirror(j, src), X87.Mul(Lanczos3(X87.Mul(X87.Chop(centre - (double)j), fscale)), fscale)));
                all[i] = list.ToArray();
            }
        }
        return all;
    }

    static int Mirror(int j, int n) => j < 0 ? -j : j >= n ? 2 * n - j - 1 : j;

    const double OneThird = 1.0 / 3.0;   // 0x00e80b30

    /// <summary>
    /// 0x00b84840: |x| ≥ 3 → 0; else sinc(x)·sinc(x/3) with sinc(t) = sin(πt) / (πt) (1 at 0), sin by the table
    /// <see cref="TableSin"/>: πx and x·(1/3)·π chopped, each sine divided by its argument, the second quotient times the first.
    /// </summary>
    public static float Lanczos3(double x)
    {
        if (x < 0) x = -x;
        if (x >= 3.0) return 0f;
        float a = X87.Mul(x, Math.PI);
        float s = a == 0f ? 1f : X87.Div(TableSin(a), a);
        float b = X87.Mul(X87.Mul(x, OneThird), Math.PI);
        if (b == 0f) return X87.Mul(1.0, s);
        return X87.Mul(X87.Div(TableSin(b), b), s);
    }

    /// <summary>
    /// 0x0046eae0, the engine's table sine: t = x · 81.48733 (512 / 2π as a float, chopped), i = (int)(t − 0.5) with an
    /// explicit chop (FISTP under OR 0xc00), then table[i &amp; 511] + (table[(i &amp; 511) + 1] − table[i &amp; 511]) · (t − i), each
    /// step chopped. The table (0x00e11de8, 513 floats) is <see cref="SinTable"/>.
    /// </summary>
    public static float TableSin(float x)
    {
        const float K = 81.48733f;   // 0x00e11de0 = 0x42a2f983
        float t = X87.Mul(x, K);
        int i = (int)X87.Sub(t, 0.5f);
        int k = i & 0x1ff;
        float frac = X87.Chop((double)t - i);
        return X87.Add(X87.Mul(X87.Sub(SinTable[k + 1], SinTable[k]), frac), SinTable[k]);
    }

    /// <summary>
    /// The sine table of 0x0046eae0 (0x00e11de8: sin(2πi / 512) for i = 0 .. 512, as six-digit decimal constants, not
    /// exactly the rounded sines), stored as the float bit patterns.
    /// </summary>
    static readonly float[] SinTable = Convert.FromBase64String(SinTableData).Chunk(4).Select(c => BitConverter.ToSingle(c)).ToArray();

    const string SinTableData =
        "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" +
        "qZa9ait7vRz7SL0mwxa9awrJvPsNSbwAAAAA";
}
