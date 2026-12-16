using Godot;
using H5.Adventure.Map;
using H5.Assets.Terrain;
using H5.Core.Xdb;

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
/// <item>blended (AM_TRANSPARENT) on the 8-bit target in gamma space: the Compatibility renderer blends so itself; in
/// Forward+, which blends in linear space, through the screen texture (H5Lit.gdshaderinc h5_blend_mix).</item>
/// </list>
/// The reflection target is the scene mirrored about the water (<see cref="SeaReflection"/>).
/// The water layers of the terrain (rivers, lakes) drawn with the same material (<see cref="RiverGeometry"/>, piece P2).
/// Not ported (GAP rows): the patches' per-tile flag grid, the Surf pieces (M_SURF, 00c15bc0), the pass without a
/// reflection target (pass 100, gfx_water_reflection = 0).
/// Shader is Compatibility-renderer safe (docs/WEB_PORT.md): 4 samplers in Forward+, 3 in the Compatibility renderer
/// (no screen texture: it blends in gamma space itself).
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
    /// (Bog, LavaFlow: no Material) get the CAnimWaterMaterial (<see cref="AnimWaterLayers"/>).
    /// </summary>
    public static List<int> ReflectiveWaterLayers(TerrainData t) => WaterLayers(t, true);

    /// <summary>
    /// The water layers without a Material (Water/Bog, Water/LavaFlow): b6df40 makes them a CAnimWaterMaterial (00898d70)
    /// and draws them with the same water pieces (P2) as the ReflectiveWater layers (<see cref="BuildAnimWater"/>).
    /// </summary>
    public static List<int> AnimWaterLayers(TerrainData t) => WaterLayers(t, false);

    /// <summary>Every layer drawn by the water pieces (P2) and so left out of the land layers' blend (P1).</summary>
    public static IEnumerable<int> DrawnAsWater(TerrainData t) => WaterLayers(t, true).Concat(WaterLayers(t, false));

    static List<int> WaterLayers(TerrainData t, bool reflective)
    {
        var res = new List<int>();
        for (int i = 0; i < t.Layers.Count; i++)
        {
            var tile = AdvTerrain.Tile(t.Layers[i].TilePath);
            if (tile.Type is not ("TT_SMALL_WATER" or "TT_BIG_WATER")) continue;
            if (reflective ? tile.Water : !tile.Water && !HasMaterial(t.Layers[i].TilePath)) res.Add(i);
        }
        return res;
    }

    static bool HasMaterial(string tilePath) =>
        Game.Instance.Fs.Exists(tilePath) && !string.IsNullOrEmpty((string?)Game.Instance.Xdb.Load(tilePath).Root?.Element("Material")?.Attribute("href"));

    public static Node3D? Build(TerrainData? data, float unit, bool waterLayers = false)
    {
        if (data == null) return null;
        var patches = SeaGeometry.HasSea(data) ? SeaGeometry.Build(data) : new List<SeaGeometry.Patch>();
        var rivers = waterLayers ? RiverGeometry.BuildWater(data, ReflectiveWaterLayers(data)) : new List<RiverGeometry.Piece>();
        var anim = waterLayers ? BuildAnimWater(data).ToList() : new List<MeshInstance3D>();
        if (patches.Count == 0 && rivers.Count == 0)
        {
            if (anim.Count == 0) return null;
            var only = new Node3D { Name = "Sea" };
            foreach (var a in anim) only.AddChild(a);
            return only;
        }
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
        if (patches.Count > 0 && BuildSurf(data) is { } surf) root.AddChild(surf);
        foreach (var a in anim) root.AddChild(a);
        // The mirror plane: 00c45680 averages the visible water's heights (per frame, not ported): the sea's 1.5, or on a
        // map with rivers / lakes only, the mean height of their vertices.
        float mirror = patches.Count > 0 ? SeaGeometry.BaseHeight : (float)rivers.SelectMany(p => p.Vertices).Average(v => v.Height);
        root.AddChild(new SeaReflection(mat, mirror, mesh.GetAabb()) { Name = "Reflection" });
        return root;
    }

    static Shader? _surfShader;

    /// <summary>
    /// The coast surf (<see cref="SurfGeometry"/>; CSurfMaterial 0089b640, Malkovsky/Surf.(Material).xdb). Queue 0089a2e0:
    /// pass 100 with sort byte Priority (100) + 0x1f = 131, after the sea's 130; flags 0x150: alpha blend, z test, no z
    /// write; not queued in the shadow pass. Vertex shader id 57 (00f71a54, apply 00896890): T = time · 1.6666666e-4
    /// (c32; the time node in ms, as the anim-water clock), p = frac(v + T): in the first half the landward vertex (v ≥ 1)
    /// runs out by e · D with e = 1 − (1 − 2p)², opacity e; in the second half both fall back by 0.5 · e · D with
    /// e = (2p − 1)², opacity 1 − e; texture (frac(u) · 2, floor(u) ≥ 1.5). Pixel shader id 7 (00f71b44): rgb =
    /// sat(lit · texture) (the shadowed branch not ported: the terrain's lit colour for an upward normal), alpha =
    /// texture alpha · vertex opacity; war fog and distance fog as the sea.
    /// </summary>
    static MeshInstance3D? BuildSurf(TerrainData data)
    {
        var patches = SurfGeometry.Build(data);
        if (patches.Count == 0) return null;
        var verts = new List<Vector3>();
        var uvs = new List<Vector2>();
        var disp = new List<Vector2>();
        var cols = new List<Color>();
        var idx = new List<int>();
        foreach (var p in patches)
        {
            int b = verts.Count;
            foreach (var v in p.Vertices)
            {
                verts.Add(new Vector3(v.X, v.Z, -v.Y));
                uvs.Add(new Vector2(v.U, v.V));
                disp.Add(new Vector2(v.DispX, -v.DispY));
                cols.Add(new Color(1, 1, 1, v.Alpha / 255f));
            }
            foreach (int i in p.Indices) idx.Add(b + i);
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = verts.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV] = uvs.ToArray();
        arrays[(int)Mesh.ArrayType.TexUV2] = disp.ToArray();
        arrays[(int)Mesh.ArrayType.Color] = cols.ToArray();
        arrays[(int)Mesh.ArrayType.Index] = idx.ToArray();
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        _surfShader ??= new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, cull_disabled, specular_disabled, depth_draw_never, blend_mix;
                #define H5_SCREEN_BLEND
                #include "res://src/Render/H5Lit.gdshaderinc"
                uniform sampler2D surf_tex : filter_linear_mipmap, repeat_enable; // raw (gamma-space) texels
                varying float v_fog;
                varying float v_war;
                varying float v_a;
                varying vec3 v_lit;
                void vertex() {
                    float u = UV.x, v = UV.y;
                    float isb = v >= 1.0 ? 1.0 : 0.0;
                    vec3 d = vec3(UV2.x, 0.0, UV2.y);
                    float p = fract(v + TIME * 1000.0 * 1.6666666e-4);
                    float a;
                    if (p < 0.5) {
                        float e = 1.0 - (1.0 - 2.0 * p) * (1.0 - 2.0 * p);
                        VERTEX += isb * e * d; a = e;
                    } else {
                        float e = (2.0 * p - 1.0) * (2.0 * p - 1.0);
                        VERTEX += isb * d - 0.5 * e * d; a = 1.0 - e;
                    }
                    v_a = COLOR.a * a;
                    UV = vec2(fract(u) * 2.0, floor(u) >= 1.5 ? 1.0 : 0.0);
                    vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
                    vec3 lit, shadowed;
                    h5_vertex_colors(vec3(0.0, 1.0, 0.0), lit, shadowed);
                    v_lit = lit;
                    v_fog = h5_fog_factor(-(VIEW_MATRIX * vec4(wp, 1.0)).z, wp.y);
                    v_war = h5_warfog_at(wp);
                }
                void fragment() {
                    vec4 t = texture(surf_tex, UV);
                    vec3 c = clamp(v_lit * t.rgb, 0.0, 1.0) * v_war;
                    c = mix(h5_fog_color, c, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
                    vec4 b = h5_blend_mix(c, t.a * v_a, H5_SCREEN_DST);
                    ALBEDO = b.rgb;
                    ALPHA = b.a;
                }
                """,
        };
        var m = new ShaderMaterial { Shader = _surfShader, RenderPriority = 1 };
        if (Game.Instance.LoadTexture("Textures/Test/Malkovsky/Surf.xdb") is { } tex) m.SetShaderParameter("surf_tex", tex);
        return new MeshInstance3D
        {
            Name = "Surf", Mesh = mesh, MaterialOverride = m, Layers = SeaLayer, ExtraCullMargin = 4f,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
    }

    static Shader? _animShader;

    /// <summary>
    /// The Bog / LavaFlow layers: the water pieces (P2, <see cref="RiverGeometry.BuildWater"/>) of each such layer with its
    /// CAnimWaterMaterial (b6df40: a water layer (00c0e320 kind 3 / 4) whose tile has no Material (+0x54 = 0) → 00898d70, Effect M_ANIM_WATER; the tile's Texture and SecondTexture, a
    /// 4 × 4 frame atlas, or 1 × 1 when both name the same texture (00bf67a0, a case-blind name compare), as both Bog and
    /// LavaFlow do). Queue 0089a100: pass 100, alpha blend, z test, no z write. Apply 00897cc0 (+0x3e = 0): c31 = the
    /// frame's corner ((i % cols) / cols, (i / cols) / rows) with i = (time node / 75) % (cols · rows), c32.xy = (1 / cols,
    /// 1 / rows); VS 00f719f4 (id 49): uv · c32.xy + c31.xy, opacity = the vertex byte × the item colour's alpha (c29);
    /// PS 00f71b8c (id 9, unshadowed): rgb = sat(lit · t0), a = t0.a · opacity. So with 1 × 1 the texture lies still,
    /// one copy per patch (uv 0..1 over 8 tiles).
    /// </summary>
    static IEnumerable<MeshInstance3D> BuildAnimWater(TerrainData data)
    {
        foreach (int layer in AnimWaterLayers(data))
        {
            var pieces = RiverGeometry.BuildWater(data, new[] { layer });
            if (pieces.Count == 0) continue;
            string tilePath = data.Layers[layer].TilePath;
            var root = Game.Instance.Xdb.Load(tilePath).Root!;
            string? Href(string n) => (string?)root.Element(n)?.Attribute("href") is { Length: > 0 } h ? XdbRef.Parse(h, tilePath).Path : null;
            string? tex = Href("Texture"), second = Href("SecondTexture");
            int cells = tex != null && second != null && string.Equals(tex, second, StringComparison.OrdinalIgnoreCase) ? 1 : 4;
            var verts = new List<Vector3>();
            var uvs = new List<Vector2>();
            var cols = new List<Color>();
            var idx = new List<int>();
            foreach (var p in pieces)
            {
                int b = verts.Count;
                foreach (var v in p.Vertices)
                {
                    verts.Add(new Vector3(v.X * 0.5f * AdvWorld.Unit, v.Height, -v.Y * 0.5f * AdvWorld.Unit));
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
            _animShader ??= new Shader
            {
                Code = """
                    shader_type spatial;
                    render_mode unshaded, cull_disabled, specular_disabled, depth_draw_never, blend_mix;
                    #define H5_SCREEN_BLEND
                    #include "res://src/Render/H5Lit.gdshaderinc"
                    uniform sampler2D water_tex : filter_linear_mipmap, repeat_enable; // raw (gamma-space) texels
                    uniform float cells = 1.0;
                    varying float v_fog;
                    varying float v_war;
                    varying vec3 v_lit;
                    void vertex() {
                        float n = cells * cells;
                        float i = mod(floor(TIME * 1000.0 / 75.0), n);
                        UV = UV / cells + vec2(mod(i, cells), floor(i / cells)) / cells;
                        vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
                        vec3 lit, shadowed;
                        h5_vertex_colors(vec3(0.0, 1.0, 0.0), lit, shadowed);
                        v_lit = lit;
                        v_fog = h5_fog_factor(-(VIEW_MATRIX * vec4(wp, 1.0)).z, wp.y);
                        v_war = h5_warfog_at(wp);
                    }
                    void fragment() {
                        vec4 t = texture(water_tex, UV);
                        vec3 c = clamp(v_lit * t.rgb, 0.0, 1.0) * v_war;
                        c = mix(h5_fog_color, c, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
                        vec4 b = h5_blend_mix(c, t.a * COLOR.a, H5_SCREEN_DST);
                        ALBEDO = b.rgb;
                        ALPHA = b.a;
                    }
                    """,
            };
            var m = new ShaderMaterial { Shader = _animShader, RenderPriority = 1 };
            m.SetShaderParameter("cells", (float)cells);
            if (tex != null && Game.Instance.LoadTexture(tex) is { } t) m.SetShaderParameter("water_tex", t);
            yield return new MeshInstance3D
            {
                Name = "AnimWater", Mesh = mesh, MaterialOverride = m, Layers = SeaLayer,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            };
        }
    }

    static ShaderMaterial Material() =>
        ReflectMaterial(Game.Instance.LoadTexture("Textures/Terrain/Water/Water.xdb"),
            Game.Instance.LoadTexture("Textures/Terrain/Water/ReflectiveWaterBump.xdb"), DielMirror(), UvScale);

    /// <summary>
    /// The M_REFLECT_WATER pass 0x65 material (008988b0) for any water: stage 3 = the material's Texture
    /// (<paramref name="water"/>; none = D3D9's sample of an empty stage, (0, 0, 0, 1), so the colour is the reflection
    /// alone), stage 0 = its Bump, c34.z = its DielMirror (the opacity with the vertex normal's w). Model meshes give
    /// float uvs (c6.x · their packed ×2048 texcoords): <paramref name="uvScale"/> 1. Without a reflection target bound
    /// (<see cref="SeaReflection"/>) the colour is the texture's.
    /// </summary>
    public static ShaderMaterial ReflectMaterial(Texture2D? water, Texture2D? bump, float dielMirror, float uvScale)
    {
        _shader ??= new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, cull_disabled, specular_disabled, depth_draw_never, blend_mix;
                #define H5_SCREEN_BLEND
                #include "res://src/Render/H5Lit.gdshaderinc"
                uniform sampler2D bump : filter_linear_mipmap, repeat_enable;      // raw texels, read as bx2 normals
                uniform sampler2D water_tex : filter_linear_mipmap, repeat_enable; // raw (gamma-space) texels
                uniform sampler2D reflection : filter_linear, repeat_disable;     // the mirrored scene (SeaReflection), sRGB-encoded
                uniform bool has_reflection = false;
                uniform bool has_water_tex = false;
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
                    // Not drawn into its own reflection: the mirrored camera is the one below the clip height (the sea
                    // is also on SeaLayer, which that camera leaves out; town water shares meshes with other parts).
                    if (CAMERA_POSITION_WORLD.y < h5_reflect_clip) discard;
                    vec4 w = has_water_tex ? texture(water_tex, UV) : vec4(0.0, 0.0, 0.0, 1.0); // tex t3
                    vec3 c = w.rgb;
                    if (has_reflection) {
                        vec3 n = texture(bump, UV).rgb * 2.0 - 1.0;  // tex t0, _bx2
                        // texm3x2pad / texm3x2tex: (u, v) = (sx·(0.1 nx + nz), sy·(0.1 ny + nz)), D3D screen 0..1, y up.
                        float sx = SCREEN_UV.x, sy = 1.0 - SCREEN_UV.y;
                        vec2 r = vec2(sx * (0.1 * n.x + n.z), sy * (0.1 * n.y + n.z));
                        // SeaReflection renders the mirror image flipped left-right (a proper camera); y down in Godot.
                        // The target's texels are sRGB-encoded in both renderers, i.e. the gamma-space colours the exe's holds.
                        vec3 refl = texture(reflection, vec2(1.0 - r.x, 1.0 - r.y)).rgb;
                        c = mix(w.rgb, refl, w.a);                   // lrp r0.rgb, t3.a, t2, t3
                    }
                    c *= v_war;                                      // mul r0.rgb, r0, v1.a
                    c = mix(h5_fog_color, c, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
                    float a = COLOR.a * diel_mirror;                 // mov r0.a, v0.a (oD0.w = normal.w · c34.z)
                    // AM_TRANSPARENT: D3D9 blends lerp(dst, src, a) on the 8-bit target, in gamma space (h5_blend_mix:
                    // the Compatibility renderer does the same; Forward+, which blends in linear space, reads the opaque
                    // scene and writes the linear value whose blend gives that result).
                    vec4 b = h5_blend_mix(c, a, H5_SCREEN_DST);
                    ALBEDO = b.rgb;
                    ALPHA = b.a;
                }
                """,
        };
        var m = new ShaderMaterial { Shader = _shader, RenderPriority = 0 };
        if (water != null) m.SetShaderParameter("water_tex", water);
        m.SetShaderParameter("has_water_tex", water != null);
        if (bump != null) m.SetShaderParameter("bump", bump);
        m.SetShaderParameter("uv_scale", uvScale);
        m.SetShaderParameter("diel_mirror", dielMirror);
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
