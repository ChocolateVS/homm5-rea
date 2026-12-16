using Godot;
using H5.Assets.Terrain;
using H5.Core.Xdb;
using H5Reborn.Arena;

namespace H5Reborn.Adventure;

/// <summary>
/// Terrain of one adventure-map floor, built from the decoded GroundTerrain.bin /
/// UndergroundTerrain.bin exactly like the combat terrain (TerrainBuilder) but with
/// up to 32 blended layers. One map tile = one world unit; map (x, y, h) → Godot
/// (x, h, −y), so tile (tx, ty) is centred at (tx + 0.5, h, −(ty + 0.5)).
/// </summary>
public static class AdvTerrain
{
    public const int MaxLayers = 32;
    const int MaxLayerTextureSize = 1024;

    /// <summary>Per tile type: the textures, water flag and minimap colour from its AdvMapTile xdb.</summary>
    public sealed record TileInfo(string? Texture, bool Water, Color Minimap, string Type);

    static readonly Dictionary<string, TileInfo> _tiles = new(StringComparer.OrdinalIgnoreCase);
    static Shader? _shader;

    public static TileInfo Tile(string tilePath)
    {
        if (_tiles.TryGetValue(tilePath, out var info)) return info;
        var xdb = Game.Instance.Xdb;
        info = new TileInfo(null, false, new Color(0.3f, 0.3f, 0.3f), "");
        if (!string.IsNullOrEmpty(tilePath) && Game.Instance.Fs.Exists(tilePath))
        {
            var root = xdb.Load(tilePath).Root!;
            string? Href(string name)
            {
                var h = (string?)root.Element(name)?.Attribute("href");
                return string.IsNullOrEmpty(h) ? null : XdbRef.Parse(h, tilePath).Path;
            }
            var material = Href("Material") ?? "";
            var mc = root.Element("MinimapColor");
            float F(string n) => H5.Core.Data.XmlHelpers.FloatValue(mc?.Element(n), 0.3f);
            info = new TileInfo(Href("Texture"), material.Contains("Water", StringComparison.OrdinalIgnoreCase),
                new Color(F("x"), F("y"), F("z")), (string?)root.Element("Type") ?? "");
        }
        return _tiles[tilePath] = info;
    }

    /// <summary>
    /// The floor's terrain. <paramref name="holes"/> (one flag per tile, row by row, TilesX wide) marks the tiles the
    /// ground is not drawn on: the hole tiles of the objects standing there (see <see cref="AdvWorld.TerrainHoles"/>).
    /// The patch builder 00b6df40 gives each of a patch's 8 × 8 tiles a marker — 0xff when the terrain object's hole
    /// mask (+0x30) is set on the tile — and draws the ground quad only of the tiles whose marker stayed 1.
    /// </summary>
    /// <paramref name="underground"/>: the floor flag STerrainInfo +0x64 (<see cref="RiverGeometry.Records1"/>).
    public static MeshInstance3D Build(TerrainData t, bool underground, bool[]? holes = null) =>
        new() { Name = "Terrain", Mesh = BuildMesh(t, underground, holes, BuildMaterial(t)), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };

    /// <summary>Builds the terrain's mesh again with another set of hole tiles (an object with hole tiles came or went), keeping its material.</summary>
    public static void SetHoles(MeshInstance3D terrain, TerrainData t, bool underground, bool[]? holes) =>
        terrain.Mesh = BuildMesh(t, underground, holes, terrain.Mesh.SurfaceGetMaterial(0));

    /// <summary>
    /// The land pieces' geometry (patch builder 00b6df40, piece P1; <see cref="RiverGeometry"/>): per tile four triangles
    /// around its centre, refined at half-tile points where chunk 10 is set (00b15090), heights from the record grid with
    /// the river / lake beds carved by chunk 10 / 128 (00c0e5b0). Normals: the record grid's f2 / f3 gradients read
    /// bilinearly at the vertex, normalize(r3, r2, 1) (009da180 → 009d9bf0; <see cref="RiverGeometry.NormalAt"/>).
    /// </summary>
    static ArrayMesh BuildMesh(TerrainData t, bool underground, bool[]? holes, Material material)
    {
        int vw = t.Heights.Width, vh = t.Heights.Height;
        var (f2, f3) = RiverGeometry.Gradients(t, underground);
        var rec = RiverGeometry.Records(t);
        var marked = RiverGeometry.Marked(t);
        var verts = new List<Vector3>();
        var norms = new List<Vector3>();
        var uv = new List<Vector2>();
        var uv2 = new List<Vector2>();
        var cache = new Dictionary<(int, int), int>();
        var idxList = new List<int>();
        int Vert((int X, int Y) q)
        {
            if (cache.TryGetValue(q, out int i)) return i;
            float x = q.X * 0.25f, y = q.Y * 0.25f; // tile units
            float h = RiverGeometry.HeightAt(rec, 2 * x, 2 * y);
            var (nx, ny, nz) = RiverGeometry.NormalAt(f2, f3, 2 * x, 2 * y);
            var n = new Vector3(nx, nz, -ny);
            i = verts.Count; cache[q] = i;
            verts.Add(new Vector3(x * AdvWorld.Unit, h, -y * AdvWorld.Unit));
            norms.Add(n);
            uv.Add(new Vector2(x, y));
            uv2.Add(new Vector2((x + 0.5f) / vw, (y + 0.5f) / vh));
            return i;
        }
        for (int y = 0; y < vh - 1; y++)
        for (int x = 0; x < vw - 1; x++)
        {
            if (holes != null && IsHole(holes, t, x, y)) continue;
            foreach (var (A, B, C) in RiverGeometry.TileTriangles(x, y, marked))
            {
                // Same winding as the combat terrain: clockwise seen from above (negative area in map x / y).
                long area = (long)(B.X - A.X) * (C.Y - A.Y) - (long)(B.Y - A.Y) * (C.X - A.X);
                idxList.Add(Vert(A));
                if (area < 0) { idxList.Add(Vert(B)); idxList.Add(Vert(C)); }
                else { idxList.Add(Vert(C)); idxList.Add(Vert(B)); }
            }
        }
        var idx = idxList.ToArray();

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.Normal] = norms.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uv.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, material);
        return mesh;
    }

    static bool IsHole(bool[] holes, TerrainData t, int x, int y) =>
        x < t.TilesX && y < t.TilesY && y * t.TilesX + x < holes.Length && holes[y * t.TilesX + x];

    /// <summary>
    /// The floor terrain's material for model surfaces that show the terrain under them (the CragTerrain surfaces of
    /// terrain objects, <see cref="TerrainBuilder.IsCragTerrain"/>): same layers and weights, looked up by world position,
    /// lit with the terrain's vertex normals, each vertex lifted by the terrain's height under it: the terrain piece
    /// the exe draws such a part with (009d9270 / 009db180, vtable 00e66398) interpolates the terrain grid's record at
    /// every vertex's map position (009d9920 → 009d9bf0: 009d9df0 cell + fraction, 009d9f40 bilinear) and adds the
    /// result to the vertex's z, so the surface's rim (z = 0 in the models) meets the ground around the hole tiles.
    /// As the arena's <see cref="TerrainBuilder.WorldMapped"/>.
    /// </summary>
    public static ShaderMaterial WorldMapped(MeshInstance3D terrain, TerrainData t, bool underground)
    {
        var m = (ShaderMaterial)((ShaderMaterial)terrain.Mesh.SurfaceGetMaterial(0)).Duplicate();
        m.SetShaderParameter("world_mapped", true);
        m.SetShaderParameter("tile_size", AdvWorld.Unit);
        int vw = t.Heights.Width, vh = t.Heights.Height;
        m.SetShaderParameter("map_vertices", new Vector2(vw, vh));
        var normals = t.ComputeNormals();
        var data = new byte[vw * vh * 3];
        for (int i = 0; i < vw * vh; i++)
        {
            // Same source → Godot axis change as the terrain mesh's normals (Build).
            var n = new Vector3(normals[i].X, normals[i].Z, -normals[i].Y);
            data[i * 3] = (byte)Math.Clamp((int)MathF.Round((n.X * 0.5f + 0.5f) * 255f), 0, 255);
            data[i * 3 + 1] = (byte)Math.Clamp((int)MathF.Round((n.Y * 0.5f + 0.5f) * 255f), 0, 255);
            data[i * 3 + 2] = (byte)Math.Clamp((int)MathF.Round((n.Z * 0.5f + 0.5f) * 255f), 0, 255);
        }
        using var img = Image.CreateFromData(vw, vh, false, Image.Format.Rgb8, data);
        m.SetShaderParameter("terrain_normals", ImageTexture.CreateFromImage(img));
        // The heights the surface's vertices are laid on (the shader's terrain_heights): the record grid with the river /
        // lake beds carved, the grid the terrain's own vertices are read from (009d9bf0, +0x68 = the grid at +0x9c of the
        // piece's source; the terrain pieces call it through 009da180, the object's mesh piece directly from 009d9920),
        // read bilinearly at half-tile resolution. With the tile-vertex heights instead, a CragTerrain rim stood at the
        // uncarved height where the ground beside it dips into a bed (the sky showed between them, stock A1M5 (33,50)).
        // Green / blue: the records' slope terms r2 / r3 (RiverGeometry.Gradients), which bend the surface's normals
        // (009d9bf0: normalize(n + (r3, r2, 0)); H5Lit's on_terrain).
        // Red: the height the vertices are lifted by. The crag and ProjectOnTerrain pieces get STerrainInfo +0x64 (chunk 14,
        // 00b6df8d) as their +0x55 byte (00b6e7d1 / 00b6fa20), and with it set 009d9bf0 adds the record's second value
        // plus 18 (0x00e44678) instead of the first (00b6df40's ground pieces keep +0x55 = 0): r1 + 18 with r1 = the
        // record grid's f1 = height − chunk 7 · 1.125 (00c0e5b0; RiverGeometry.Records1), the same as r0 where chunk 7 is
        // 16. +0x64 is "floor ≠ 0", written by the map load over the chunk 14 byte (00c0faa0), so only the underground's
        // pieces take r1 + 18; the ground floor's take r0. (Was: the chunk 14 byte, set on every map, so a ground-floor
        // crag on a chunk 7 = 32 plateau sank 18 below its hole tiles and the sky showed through them: A2M5 (60..64, 43..45).)
        var rec = RiverGeometry.Records(t);
        var lift = underground ? RiverGeometry.Records1(t, true) : null;
        var (f2, f3) = RiverGeometry.Gradients(t, underground);
        var hv = new float[rec.Width * rec.Height * 3];
        for (int i = 0; i < rec.Width * rec.Height; i++)
        {
            hv[i * 3] = lift != null ? lift.Data[i] + 18f : rec.Data[i];
            hv[i * 3 + 1] = f2.Data[i];
            hv[i * 3 + 2] = f3.Data[i];
        }
        var hb = new byte[hv.Length * 4];
        Buffer.BlockCopy(hv, 0, hb, 0, hb.Length);
        using var himg = Image.CreateFromData(rec.Width, rec.Height, false, Image.Format.Rgbf, hb);
        m.SetShaderParameter("terrain_heights", ImageTexture.CreateFromImage(himg));
        m.SetShaderParameter("height_records", true);
        m.SetShaderParameter("record_size", new Vector2(rec.Width, rec.Height));
        return m;
    }

    /// <summary>
    /// A copy of an H5Lit material whose vertices stand on the terrain as <paramref name="worldMapped"/>'s do
    /// (<see cref="WorldMapped"/>): the ProjectOnTerrain mesh of a terrain object, which lies on its CragTerrain copy.
    /// </summary>
    public static ShaderMaterial OnTerrain(ShaderMaterial lit, ShaderMaterial worldMapped)
    {
        var m = (ShaderMaterial)lit.Duplicate();
        m.SetShaderParameter("on_terrain", true);
        m.SetShaderParameter("tile_size", worldMapped.GetShaderParameter("tile_size"));
        m.SetShaderParameter("map_vertices", worldMapped.GetShaderParameter("map_vertices"));
        m.SetShaderParameter("terrain_heights", worldMapped.GetShaderParameter("terrain_heights"));
        m.SetShaderParameter("height_records", worldMapped.GetShaderParameter("height_records"));
        m.SetShaderParameter("record_size", worldMapped.GetShaderParameter("record_size"));
        m.RenderPriority = lit.RenderPriority;
        return m;
    }

    static ShaderMaterial BuildMaterial(TerrainData t)
    {
        _shader ??= GD.Load<Shader>("res://src/Adventure/AdvTerrain.gdshader");
        var mat = new ShaderMaterial { Shader = _shader };
        int count = Math.Min(t.Layers.Count, MaxLayers);

        var sources = new List<Image?>();
        int size = 64;
        for (int i = 0; i < count; i++)
        {
            Image? img = null;
            if (Tile(t.Layers[i].TilePath).Texture is { } path && Game.Instance.LoadTexture(path) is { } tex)
            {
                img = tex.GetImage();
                if (img.IsCompressed()) img.Decompress();
                size = Math.Max(size, Math.Min(MaxLayerTextureSize, Math.Max(img.GetWidth(), img.GetHeight())));
            }
            sources.Add(img);
        }
        var images = new Godot.Collections.Array<Image>();
        for (int i = 0; i < count; i++)
        {
            var img = sources[i] ?? Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            img.Convert(Image.Format.Rgba8);
            if (img.GetWidth() != size || img.GetHeight() != size) img.Resize(size, size, Image.Interpolation.Cubic);
            img.ClearMipmaps();
            img.GenerateMipmaps();
            images.Add(img);
        }
        var array = new Texture2DArray();
        array.CreateFromImages(images);
        // Uploaded: free the decoded layer images now (not when the GC finalizes their wrappers).
        foreach (var img in images) img.Dispose();
        images.Clear();
        mat.SetShaderParameter("layers", array);
        mat.SetShaderParameter("layer_count", count);
        mat.SetShaderParameter("tiles_per_texture", TerrainBuilder.TilesPerTexture);

        // The land layers' vertex weights as the land piece P1's vertices carry them (009da180): 009da3e0 reads the four
        // corner weights remapped by 009da4c0 (terra_quality row 0: min(255, 2w)) bilinearly; the texture's linear
        // filter does that read here. (009da180 then scales by (0x18 − v) · 2 >> 4 with v = 0x10 unless the piece's
        // +0x54 is set — ×1 — and keeps a non-zero weight at least 1: not reproduced.)
        // One array texture for the weights (four layers per slice), not one texture each: with eight more samplers
        // the shader reached the unit the Compatibility renderer keeps for its shadow map (16 units in WebGL 2; "two
        // textures of different types use the same sampler location", the map's ground stayed black in the browser).
        int vw = t.Heights.Width, vh = t.Heights.Height;
        var slices = new Godot.Collections.Array<Image>();
        var drawnAsWater = new HashSet<int>(Water.SeaSurface.DrawnAsWater(t));
        for (int w = 0; w < MaxLayers / 4; w++)
        {
            var data = new byte[vw * vh * 4];
            for (int c = 0; c < 4; c++)
            {
                int layer = w * 4 + c;
                if (layer >= count) continue;
                var src = t.Layers[layer].Weights;
                if (drawnAsWater.Contains(layer)) continue; // drawn by the water pieces (P2), not the land pieces (P1)
                for (int y = 0; y < vh; y++)
                for (int x = 0; x < vw; x++)
                    data[(y * vw + x) * 4 + c] = x < src.Width && y < src.Height ? (byte)RiverGeometry.Remap(src[x, y]) : (byte)0;
            }
            slices.Add(Image.CreateFromData(vw, vh, false, Image.Format.Rgba8, data));
        }
        var weights = new Texture2DArray();
        weights.CreateFromImages(slices);
        foreach (var img in slices) img.Dispose();
        mat.SetShaderParameter("weights", weights);
        return mat;
    }

    /// <summary>The minimap's water colour (the static at H5_Game.exe 00f349f8 = 0xff027df9, passed by 005acd00).</summary>
    public const uint MinimapWater = 0xff027df9;

    /// <summary>
    /// The minimap's terrain buffer of a floor (H5_Game.exe 00c1c520, <see cref="H5.Adventure.Map.TerrainPassability.MinimapColours"/>):
    /// one pixel per tile, row 0 = map y 0. <paramref name="objectBlocked"/> are the blocked tiles of the floor's objects.
    /// </summary>
    public static Image MinimapImage(H5.Adventure.Map.MapFloor floor, IEnumerable<(int X, int Y)> objectBlocked)
    {
        int w = floor.Width, h = floor.Height;
        var t = floor.Data;
        uint? Colour(int layer)
        {
            var path = t!.Layers[layer].TilePath;
            if (string.IsNullOrEmpty(path) || !Game.Instance.Fs.Exists(path)) return null;
            var c = Tile(path).Minimap;
            // (int)(channel · 255) under the truncating control word, the low byte kept (00c1c5c3..).
            static uint B(float v) => (uint)(int)(v * 255f) & 0xff;
            return B(c.R) << 16 | B(c.G) << 8 | B(c.B);
        }
        var px = H5.Adventure.Map.TerrainPassability.MinimapColours(floor, Colour, MinimapWater, objectBlocked);
        var data = new byte[w * h * 4];
        for (int i = 0; i < px.Length; i++)
        {
            data[i * 4] = (byte)(px[i] >> 16); data[i * 4 + 1] = (byte)(px[i] >> 8); data[i * 4 + 2] = (byte)px[i]; data[i * 4 + 3] = (byte)(px[i] >> 24);
        }
        return Image.CreateFromData(w, h, false, Image.Format.Rgba8, data);
    }
}
