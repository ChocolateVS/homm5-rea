using Godot;
using H5.Adventure.Map;
using H5.Assets.Terrain;

namespace H5Reborn.Adventure.Water;

/// <summary>
/// The adventure-map sea as H5_Game.exe draws it (docs/rules/ADVENTURE_RENDER.md, "Sea surface look"): the terrain
/// patches' water geometry (<see cref="SeaGeometry"/>, 00883680 / 008838b0: flat at 1.5, per-vertex opacity from the
/// chunk 7 level) with /_(Material)/dev/ReflectiveWater (M_REFLECT_WATER, description 0089b720), drawn in pass 0x65
/// (vs 00f55dc8 / ps 00f63a08, constants 008988b0):
/// <list type="bullet">
/// <item>stage 0 = the Bump (ReflectiveWaterBump: 4×4 atlas of normal frames), stage 3 = the Texture (Water.dds),
/// both at uv · c6.x · 0.25 + frame offset (frame = tick / 75 ms mod 16; column frame % 4, row frame / 4, step 0.25);</item>
/// <item>the bump texel (bx2) offsets a screen-space lookup into the reflection target: u = sx · (0.1·nx + nz),
/// v = sy · (0.1·ny + nz), sx, sy = 0.5 · ndc + 0.5;</item>
/// <item>colour = lerp(Water.rgb, reflection, Water.a) × the fog-of-war w, then distance fog as the lit geometry;
/// opacity = vertex byte / 255 × c34.z, c34.z = description +0x1c = desc +0x34 = the material's DielMirror
/// (SMaterial +0x6c, copied by 00b83010): 0.9 in the stock data, 0.6 in MMH 5.5 (MMH55-HDTex.pak overrides the file);</item>
/// <item>blended (AM_TRANSPARENT) on the 8-bit target in gamma space: done here through the screen texture, since
/// Godot blends in linear space.</item>
/// </list>
/// The reflection target is the scene mirrored about the water (<see cref="SeaReflection"/>).
/// The water layers of the terrain (rivers, lakes) drawn with the same material (<see cref="RiverGeometry"/>, piece P2).
/// Not ported (GAP rows): the patches' per-tile flag grid, the Surf pieces (M_SURF, 00c15bc0), the pass without a
/// reflection target (pass 100, gfx_water_reflection = 0).
/// Shader is Compatibility-renderer safe (docs/WEB_PORT.md): 4 samplers.
/// </summary>
public static class SeaSurface
{
    /// <summary>Height heroes, ships, path markers and sea objects stand at on the sea (the old plane's height,
    /// not traced against the exe).</summary>
    public const float StandLevel = 1.0f;

    /// <summary>Render layer of the sea surface (left out of the reflection camera's view).</summary>
    public const uint SeaLayer = 1u << 3;

    /// <summary>c6.x of the water vertex shader: c6 is the shared TexCoordScale constant (CTAB name), (1/2048, 1/65536,
    /// 0.5, 0) loaded once at device set-up (009b01f0), the factor every model vertex shader applies to its packed
    /// (×2048) texcoords; the water's uv taken as packed the same way gives a net 1 (the packer itself not traced).</summary>
    const float UvScale = 1f;

    /// <summary>The material's DielMirror (ReflectiveWater.xdb), c34.z.</summary>
    const float DielMirrorFallback = 0.6f;

    static Shader? _shader;

    public static bool HasSea(MapFloor floor) => SeaGeometry.HasSea(floor.Data);

    public static Node3D? Build(MapFloor floor, float unit) => Build(floor.Data, unit, true);

    /// <summary>
    /// The water layers drawn by their own material (piece P2 of 00b6df40, <see cref="RiverGeometry"/>): the layers whose
    /// tile is TT_SMALL_WATER / TT_BIG_WATER with the ReflectiveWater material (Water/Water.xdb). The other water tiles
    /// (Bog, LavaFlow: no Material, the exe's CAnimWaterMaterial, not traced) stay in the terrain's layer blend.
    /// </summary>
    public static List<int> ReflectiveWaterLayers(TerrainData t)
    {
        var res = new List<int>();
        for (int i = 0; i < t.Layers.Count; i++)
        {
            var tile = AdvTerrain.Tile(t.Layers[i].TilePath);
            if (tile.Water && tile.Type is "TT_SMALL_WATER" or "TT_BIG_WATER") res.Add(i);
        }
        return res;
    }

    public static Node3D? Build(TerrainData? data, float unit, bool waterLayers = false)
    {
        if (data == null) return null;
        var patches = SeaGeometry.HasSea(data) ? SeaGeometry.Build(data) : new List<SeaGeometry.Patch>();
        var rivers = waterLayers ? RiverGeometry.BuildWater(data, ReflectiveWaterLayers(data)) : new List<RiverGeometry.Piece>();
        if (patches.Count == 0 && rivers.Count == 0) return null;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var cols = new List<Color>();
        var idx = new List<int>();
        foreach (var p in patches)
        {
            int b = verts.Count;
            foreach (var v in p.Vertices)
            {
                verts.Add(new Vector3(v.MapX * unit, v.Height, -v.MapY * unit));
                uvs.Add(new Vector2(v.U, v.V));
                cols.Add(new Color(1, 1, 1, v.Alpha / 255f));
            }
            foreach (int i in p.Indices) idx.Add(b + i);
        }
        // Rivers and lakes (half-tile units: one tile = 2), after the sea, top layer first.
        foreach (var p in rivers)
        {
            int b = verts.Count;
            foreach (var v in p.Vertices)
            {
                verts.Add(new Vector3(v.X * 0.5f * unit, v.Height, -v.Y * 0.5f * unit));
                uvs.Add(new Vector2(v.U, v.V));
                cols.Add(new Color(1, 1, 1, v.Alpha / 255f));
            }
            foreach (int i in p.Indices) idx.Add(b + i);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = cols.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        var mat = Material();
        var mi = new MeshInstance3D
        {
            Name = "Surface", Mesh = mesh, MaterialOverride = mat, Layers = SeaLayer,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        var root = new Node3D { Name = "Sea" };
        root.AddChild(mi);
        // The mirror plane: 00c45680 averages the visible water's heights (per frame, not ported): the sea's 1.5, or on a
        // map with rivers / lakes only, the mean height of their vertices.
        float mirror = patches.Count > 0 ? SeaGeometry.BaseHeight : (float)rivers.SelectMany(p => p.Vertices).Average(v => v.Height);
        root.AddChild(new SeaReflection(mat, mirror, mesh.GetAabb()) { Name = "Reflection" });
        return root;
    }

    static ShaderMaterial Material()
    {
        _shader ??= new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, cull_disabled, specular_disabled, depth_draw_never, blend_mix;
                #include "res://src/Render/H5Lit.gdshaderinc"
                uniform sampler2D bump : filter_linear_mipmap, repeat_enable;      // raw texels, read as bx2 normals
                uniform sampler2D water_tex : filter_linear_mipmap, repeat_enable; // raw (gamma-space) texels
                uniform sampler2D reflection : filter_linear, repeat_disable;     // the mirrored scene (SeaReflection)
                uniform sampler2D screen_tex : hint_screen_texture, filter_nearest; // the opaque scene under the water (linear)
                uniform bool has_reflection = false;
                uniform float uv_scale = 1.0;     // c6.x
                uniform float diel_mirror = 0.6;  // c34.z
                varying float v_fog;
                varying float v_war;
                void vertex() {
                    vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
                    v_fog = h5_fog_factor(-(VIEW_MATRIX * vec4(wp, 1.0)).z, wp.y);
                    v_war = h5_warfog_at(wp);
                    // c31.xy: frame = (tick / 75 ms) mod 16, (frame % 4, frame / 4) * 0.25; c32.xy = 0.25.
                    int frame = int(mod(floor(TIME * (1000.0 / 75.0)), 16.0));
                    UV = UV * uv_scale * 0.25 + vec2(float(frame % 4), float(frame / 4)) * 0.25;
                }
                void fragment() {
                    vec4 w = texture(water_tex, UV);                 // tex t3
                    vec3 c = w.rgb;
                    if (has_reflection) {
                        vec3 n = texture(bump, UV).rgb * 2.0 - 1.0;  // tex t0, _bx2
                        // texm3x2pad / texm3x2tex: (u, v) = (sx·(0.1 nx + nz), sy·(0.1 ny + nz)), D3D screen 0..1, y up.
                        float sx = SCREEN_UV.x, sy = 1.0 - SCREEN_UV.y;
                        vec2 r = vec2(sx * (0.1 * n.x + n.z), sy * (0.1 * n.y + n.z));
                        // SeaReflection renders the mirror image flipped left-right (a proper camera); y down in Godot.
                        vec3 refl = texture(reflection, vec2(1.0 - r.x, 1.0 - r.y)).rgb;
                    #if CURRENT_RENDERER == RENDERER_COMPATIBILITY
                        // The Compatibility renderer leaves a SubViewport's 3D image in linear values (Forward+ stores
                        // it sRGB-encoded): back to the gamma-space texel the exe's target holds.
                        refl = h5_linear_to_srgb(refl);
                    #endif
                        c = mix(w.rgb, refl, w.a);                   // lrp r0.rgb, t3.a, t2, t3
                    }
                    c *= v_war;                                      // mul r0.rgb, r0, v1.a
                    c = mix(h5_fog_color, c, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
                    float a = COLOR.a * diel_mirror;                 // mov r0.a, v0.a (oD0.w = normal.w · c34.z)
                    // AM_TRANSPARENT: D3D9 blends lerp(dst, src, a) on the 8-bit target, in gamma space. Godot blends in
                    // linear space, where the bright sea bed outweighs the dark water (at a = 0.6 a sand bed came out
                    // about a third brighter). As the blended cards in ModelBuilder: read the opaque scene and write the
                    // linear value whose blend gives the gamma-space result.
                    vec3 dst_l = textureLod(screen_tex, SCREEN_UV, 0.0).rgb;
                    vec3 dst_g = h5_linear_to_srgb(dst_l);
                    vec3 target = h5_srgb_to_linear(mix(dst_g, clamp(c, 0.0, 1.0), a));
                    ALBEDO = a > 0.001 ? max((target - dst_l * (1.0 - a)) / a, vec3(0.0)) : vec3(0.0);
                    ALPHA = a;
                }
                """,
        };
        var m = new ShaderMaterial { Shader = _shader, RenderPriority = 0 };
        var tex = Game.Instance.LoadTexture("Textures/Terrain/Water/Water.xdb");
        var bump = Game.Instance.LoadTexture("Textures/Terrain/Water/ReflectiveWaterBump.xdb");
        if (tex != null) m.SetShaderParameter("water_tex", tex);
        if (bump != null) m.SetShaderParameter("bump", bump);
        m.SetShaderParameter("uv_scale", UvScale);
        m.SetShaderParameter("diel_mirror", DielMirror());
        return m;
    }

    /// <summary>DielMirror of /_(Material)/dev/ReflectiveWater (0.9 stock, 0.6 MMH 5.5).</summary>
    static float DielMirror()
    {
        try
        {
            var x = Game.Instance.Xdb.Load("/_(Material)/dev/ReflectiveWater.xdb").Root;
            if (x?.Element("DielMirror") is { } e) return H5.Core.Data.XmlHelpers.FloatValue(e);
        }
        catch (Exception) { }
        return DielMirrorFallback;
    }
}
