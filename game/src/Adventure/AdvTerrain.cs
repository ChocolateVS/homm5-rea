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
            float F(string n) => float.TryParse((string?)mc?.Element(n), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 0.3f;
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
    public static MeshInstance3D Build(TerrainData t, bool[]? holes = null) =>
        new() { Name = "Terrain", Mesh = BuildMesh(t, holes, BuildMaterial(t)), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };

    /// <summary>Builds the terrain's mesh again with another set of hole tiles (an object with hole tiles came or went), keeping its material.</summary>
    public static void SetHoles(MeshInstance3D terrain, TerrainData t, bool[]? holes) =>
        terrain.Mesh = BuildMesh(t, holes, terrain.Mesh.SurfaceGetMaterial(0));

    static ArrayMesh BuildMesh(TerrainData t, bool[]? holes, Material material)
    {
        int vw = t.Heights.Width, vh = t.Heights.Height;
        var normals = t.ComputeNormals();
        var verts = new Vector3[vw * vh];
        var norms = new Vector3[vw * vh];
        var uv = new Vector2[vw * vh];
        var uv2 = new Vector2[vw * vh];
        for (int y = 0; y < vh; y++)
        for (int x = 0; x < vw; x++)
        {
            int i = y * vw + x;
            verts[i] = new Vector3(x * AdvWorld.Unit, t.Heights.Data[i], -y * AdvWorld.Unit);
            var n = normals[i];
            norms[i] = new Vector3(n.X, n.Z, -n.Y);
            uv[i] = new Vector2(x, y);
            uv2[i] = new Vector2((x + 0.5f) / vw, (y + 0.5f) / vh);
        }

        // Same winding as the combat terrain: (a, c, b) is clockwise seen from above.
        int cut = 0;
        if (holes != null)
            for (int y = 0; y < vh - 1; y++)
            for (int x = 0; x < vw - 1; x++)
                if (IsHole(holes, t, x, y)) cut++;
        var idx = new int[((vw - 1) * (vh - 1) - cut) * 6];
        int k = 0;
        for (int y = 0; y < vh - 1; y++)
        for (int x = 0; x < vw - 1; x++)
        {
            if (holes != null && IsHole(holes, t, x, y)) continue;
            int a = y * vw + x, b = a + 1, c = a + vw, d = c + 1;
            idx[k++] = a; idx[k++] = c; idx[k++] = b;
            idx[k++] = b; idx[k++] = c; idx[k++] = d;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts;
        arrays[(int)Mesh.ArrayType.Normal] = norms;
        arrays[(int)Mesh.ArrayType.TexUV] = uv;
        arrays[(int)Mesh.ArrayType.TexUV2] = uv2;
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
    public static ShaderMaterial WorldMapped(MeshInstance3D terrain, TerrainData t)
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
        // The heights the surface's vertices are laid on (the shader's terrain_heights).
        var hb = new byte[vw * vh * 4];
        Buffer.BlockCopy(t.Heights.Data, 0, hb, 0, hb.Length);
        using var himg = Image.CreateFromData(vw, vh, false, Image.Format.Rf, hb);
        m.SetShaderParameter("terrain_heights", ImageTexture.CreateFromImage(himg));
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
        var water = new float[MaxLayers];
        for (int i = 0; i < count; i++)
        {
            var img = sources[i] ?? Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            img.Convert(Image.Format.Rgba8);
            if (img.GetWidth() != size || img.GetHeight() != size) img.Resize(size, size, Image.Interpolation.Cubic);
            img.ClearMipmaps();
            img.GenerateMipmaps();
            images.Add(img);
            water[i] = Tile(t.Layers[i].TilePath).Water ? 1f : 0f;
        }
        var array = new Texture2DArray();
        array.CreateFromImages(images);
        // Uploaded: free the decoded layer images now (not when the GC finalizes their wrappers).
        foreach (var img in images) img.Dispose();
        images.Clear();
        mat.SetShaderParameter("layers", array);
        mat.SetShaderParameter("layer_count", count);
        mat.SetShaderParameter("tiles_per_texture", TerrainBuilder.TilesPerTexture);
        mat.SetShaderParameter("layer_water", water);

        // One array texture for the weights (four layers per slice), not one texture each: with eight more samplers
        // the shader reached the unit the Compatibility renderer keeps for its shadow map (16 units in WebGL 2; "two
        // textures of different types use the same sampler location", the map's ground stayed black in the browser).
        int vw = t.Heights.Width, vh = t.Heights.Height;
        var slices = new Godot.Collections.Array<Image>();
        for (int w = 0; w < MaxLayers / 4; w++)
        {
            var data = new byte[vw * vh * 4];
            for (int c = 0; c < 4; c++)
            {
                int layer = w * 4 + c;
                if (layer >= count) continue;
                var src = t.Layers[layer].Weights;
                for (int y = 0; y < vh; y++)
                for (int x = 0; x < vw; x++)
                    data[(y * vw + x) * 4 + c] = x < src.Width && y < src.Height ? src[x, y] : (byte)0;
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
