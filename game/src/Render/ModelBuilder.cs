using Godot;
using H5.Assets.Model;
using SN = System.Numerics;

namespace H5Reborn.Render;

/// <summary>
/// Converts decoded original models (engine-neutral <see cref="ModelAsset"/>) into
/// Godot nodes. Source space is Z-up right-handed; Godot is Y-up right-handed,
/// so (x, y, z) maps to (x, z, -y). Source triangles are counter-clockwise while
/// Godot treats clockwise as front-facing, so each triangle's winding is reversed.
/// </summary>
public static class ModelBuilder
{
    public static Vector3 ToGodot(SN.Vector3 v) => new(v.X, v.Z, -v.Y);

    /// <summary>The basis change is a proper rotation, so a quaternion's vector part maps like a vector.</summary>
    public static Quaternion ToGodot(SN.Quaternion q) => new(q.X, q.Z, -q.Y, q.W);

    /// <summary>Per-axis scale under the axis permutation x→x, y→z, z→y.</summary>
    public static Vector3 ScaleToGodot(SN.Vector3 s) => new(s.X, s.Z, s.Y);

    /// <summary>
    /// A skeleton bone's rest and pose from its source local transform: T·R·S, the scale applied first along the bone's
    /// own axes (GrannyPose.Local, row-vector S·R·T), i.e. Basis(R).ScaledLocal(S), not Scaled (that scales along the
    /// parent's axes and skews the basis when the scale is uneven). The pose is set from the components instead of
    /// Skeleton3D.ResetBonePoses, which reads them back with get_rotation_quaternion: that fails ("Basis must be
    /// normalized … Quaternion") on bones with a zero or near-zero scale axis, whose basis has no recoverable rotation.
    /// </summary>
    public static void SetBone(Skeleton3D skel, int bone, SN.Vector3 translation, SN.Quaternion rotation, SN.Vector3 scale)
    {
        var t = ToGodot(translation);
        var r = ToGodot(rotation).Normalized();
        var s = ScaleToGodot(scale);
        skel.SetBoneRest(bone, new Transform3D(new Basis(r).ScaledLocal(s), t));
        skel.SetBonePosePosition(bone, t);
        skel.SetBonePoseRotation(bone, r);
        skel.SetBonePoseScale(bone, s);
    }

    /// <summary>
    /// Converts a source row-vector matrix (v' = v·M, translation in the last row) into a
    /// Godot transform: G = C · Mᵀ · C⁻¹ with C the Z-up → Y-up basis change.
    /// </summary>
    public static Transform3D ToGodot(SN.Matrix4x4 m)
    {
        var x = ToGodot(new SN.Vector3(m.M11, m.M12, m.M13));
        var y = ToGodot(new SN.Vector3(m.M21, m.M22, m.M23));
        var z = ToGodot(new SN.Vector3(m.M31, m.M32, m.M33));
        var t = ToGodot(new SN.Vector3(m.M41, m.M42, m.M43));
        // Source basis vector images expressed in Godot space; Godot axis X = source X,
        // Godot Y = source Z, Godot Z = -source Y.
        var basis = new Basis(x, z, -y);
        return new Transform3D(basis, t);
    }

    public static Node3D Build(ModelAsset model)
    {
        var root = new Node3D { Name = System.IO.Path.GetFileNameWithoutExtension(model.SourcePath) };
        root.AddChild(new MeshInstance3D { Name = "Mesh", Mesh = BuildMesh(model, skinned: false) });
        return root;
    }

    /// <summary>
    /// Meta set on the materials built from /_(Material)/dev/Test/Malkovsky/CragTerrain
    /// (<see cref="H5Reborn.Arena.TerrainBuilder.IsCragTerrain"/>): surfaces the world draws with its terrain's material.
    /// </summary>
    public const string CragTerrainMeta = "h5_crag_terrain";

    /// <summary>True when a surface's material came from CragTerrain (<see cref="CragTerrainMeta"/>).</summary>
    public static bool IsCragTerrain(Material? m) => m != null && m.HasMeta(CragTerrainMeta);

    /// <summary>Meta set on the materials whose xdb has ProjectOnTerrain true.</summary>
    public const string ProjectOnTerrainMeta = "h5_project_on_terrain";

    /// <summary>True when a surface's material has ProjectOnTerrain (<see cref="ProjectOnTerrainMeta"/>).</summary>
    public static bool IsProjectOnTerrain(Material? m) => m != null && m.HasMeta(ProjectOnTerrainMeta);

    /// <summary>Meta on a built mesh: per surface the part's <see cref="H5.Assets.Model.MeshPart.LightmapPage"/> (−1 for skinned parts).</summary>
    public const string LightmapPagesMeta = "h5_lightmap_pages";

    /// <summary>Builds the surfaces; with <paramref name="skinned"/> the bone indices/weights are included.</summary>
    public static ArrayMesh BuildMesh(ModelAsset model, bool skinned)
    {
        var mesh = new ArrayMesh();
        var effects = MaterialEffects(model);
        var materials = model.Materials.Select((m, i) => BuildMaterial(m, i < effects.Count ? effects[i] : default)).ToList();
        for (int i = 0; i < materials.Count; i++)
        {
            if (H5Reborn.Arena.TerrainBuilder.IsCragTerrain(model.Materials[i])) materials[i].SetMeta(CragTerrainMeta, true);
            if (model.Materials[i].ProjectOnTerrain) materials[i].SetMeta(ProjectOnTerrainMeta, true);
        }

        var pages = new List<int>();
        foreach (var part in model.Mesh.Parts)
        {
            if (part.Positions.Length == 0 || part.Indices.Length == 0) continue;
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = part.Positions.Select(ToGodot).ToArray();
            if (part.Normals.Length == part.Positions.Length)
                arrays[(int)Mesh.ArrayType.Normal] = part.Normals.Select(ToGodot).ToArray();
            if (part.UV0.Length == part.Positions.Length)
                arrays[(int)Mesh.ArrayType.TexUV] = part.UV0.Select(u => new Vector2(u.X, u.Y)).ToArray();
            if (part.UV1 is { } uv1 && uv1.Length == part.Positions.Length)
                arrays[(int)Mesh.ArrayType.TexUV2] = uv1.Select(u => new Vector2(u.X, u.Y)).ToArray();
            if (skinned && part.Skin is { } skin && skin.Length == part.Positions.Length)
            {
                var bones = new int[skin.Length * 4];
                var weights = new float[skin.Length * 4];
                for (int i = 0; i < skin.Length; i++)
                {
                    var s = skin[i];
                    // Slots with zero weight may hold filler indices; point them at bone 0.
                    bones[i * 4] = s.W0 > 0 ? s.B0 : 0;
                    bones[i * 4 + 1] = s.W1 > 0 ? s.B1 : 0;
                    bones[i * 4 + 2] = s.W2 > 0 ? s.B2 : 0;
                    bones[i * 4 + 3] = s.W3 > 0 ? s.B3 : 0;
                    weights[i * 4] = s.W0; weights[i * 4 + 1] = s.W1;
                    weights[i * 4 + 2] = s.W2; weights[i * 4 + 3] = s.W3;
                }
                arrays[(int)Mesh.ArrayType.Bones] = bones;
                arrays[(int)Mesh.ArrayType.Weights] = weights;
            }

            var idx = new int[part.Indices.Length];
            for (int t = 0; t + 2 < idx.Length; t += 3)
            {
                idx[t] = part.Indices[t];
                idx[t + 1] = part.Indices[t + 2];
                idx[t + 2] = part.Indices[t + 1];
            }
            arrays[(int)Mesh.ArrayType.Index] = idx;

            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            var surface = mesh.GetSurfaceCount() - 1;
            mesh.SurfaceSetName(surface, part.Name);
            if (part.MaterialIndex >= 0 && part.MaterialIndex < materials.Count)
                mesh.SurfaceSetMaterial(surface, materials[part.MaterialIndex]);
            pages.Add(part.Skin == null ? part.LightmapPage : -1);
        }
        mesh.SetMeta(LightmapPagesMeta, pages.ToArray());
        // A skinned object takes one point light vector for the whole object, from its box's centre and half diagonal
        // (H5_Game.exe 00c6b4a0 → 00465750 → 00cf9880). Ours: the model's rest box, carried by the instance transform.
        // Dev: H5_SKIN_LIGHT=vertex lights skinned models per vertex like scenery (to compare).
        if (skinned && System.Environment.GetEnvironmentVariable("H5_SKIN_LIGHT") != "vertex" && model.Mesh.Parts.Any(p => p.Skin != null && p.Positions.Length > 0))
        {
            var pts = model.Mesh.Parts.Where(p => p.Indices.Length > 0).SelectMany(p => p.Positions).Select(ToGodot).ToArray();
            var lo = pts.Aggregate((a, c) => new Vector3(Math.Min(a.X, c.X), Math.Min(a.Y, c.Y), Math.Min(a.Z, c.Z)));
            var hi = pts.Aggregate((a, c) => new Vector3(Math.Max(a.X, c.X), Math.Max(a.Y, c.Y), Math.Max(a.Z, c.Z)));
            var centre = (lo + hi) * 0.5f;
            var bounds = new Vector4(centre.X, centre.Y, centre.Z, ((hi - lo) * 0.5f).Length());
            foreach (var m in materials)
                if (H5LitMaterials.IsH5Lit(m)) ((ShaderMaterial)m).SetShaderParameter("skin_bounds", bounds);
        }
        return mesh;
    }

    /// <summary>Per-material Effect and FloatParam from the (Model) xdb (not carried by MaterialData).</summary>
    internal static List<(string? Effect, float Param, bool AddPlaced, float DielMirror)> MaterialEffects(ModelAsset model)
    {
        var list = new List<(string?, float, bool, float)>();
        try
        {
            if (string.IsNullOrEmpty(model.SourcePath) || !Game.Instance.Fs.Exists(model.SourcePath)) return list;
            var xdb = Game.Instance.Xdb;
            foreach (var item in xdb.Load(model.SourcePath).Root?.Element("Materials")?.Elements("Item") ?? Enumerable.Empty<System.Xml.Linq.XElement>())
            {
                var mat = xdb.Resolve(item, model.SourcePath);
                float param = H5.Core.Data.XmlHelpers.FloatValue(mat?.Element("FloatParam"));
                list.Add(((string?)mat?.Element("Effect"), param, (string?)mat?.Element("AddPlaced") == "true",
                    H5.Core.Data.XmlHelpers.FloatValue(mat?.Element("DielMirror"))));
            }
        }
        catch (Exception e) { GD.PushWarning($"[H5] material effects {model.SourcePath}: {e.Message}"); }
        return list;
    }

    static readonly Dictionary<string, Shader> _cloudsShaders = new();

    /// <summary>
    /// M_CLOUDS_H5 (lava, cloud layers, sun rays): a self-illuminated texture drifting over the surface.
    /// FloatParam drives the drift speed; the exact original shader wasn't traced (exe FUN_00c76410
    /// registers the effect), so direction and rate here are an approximation. The material's own
    /// alpha mode still applies: AM_TRANSPARENT surfaces blend by texture alpha (AddPlaced ones
    /// additively, e.g. the Rays_* sunbeam cards) and don't write depth; Is2Sided disables culling.
    /// </summary>
    static Material CloudsMaterial(Texture2D? tex, float param, bool selfIllum, bool transparent, bool additive, bool twoSided)
    {
        var modes = new List<string> { twoSided ? "cull_disabled" : "cull_back" };
        if (transparent) { modes.Add(additive ? "blend_add" : "blend_mix"); modes.Add("depth_draw_never"); modes.Add("unshaded"); }
        else if (selfIllum) modes.Add("unshaded");
        var key = string.Join(",", modes);
        if (!_cloudsShaders.TryGetValue(key, out var shader))
        {
            // Blended cards (sunbeams Rays_*, cloud layers): the exe's ps_1_1 00f71e14 outputs t·c0 × v0 (v0 = the
            // fog-of-war w) and D3D9 blends it on the 8-bit target in gamma space (additive: dst + t·w·α; mix:
            // lerp(dst, t·w, α), blend states FUN_009ad560). The Compatibility renderer blends so itself; Forward+
            // blends in linear space, which made a beam over the black unexplored ground about 2.5x brighter and
            // showed the black scenery cut out of it, so there the card reads the opaque scene (screen texture) and
            // writes the linear value whose blend gives the gamma-space result (h5_blend_add / h5_blend_mix): exact
            // over every opaque background; overlapping cards add up in linear.
            string blended = additive
                ? """
                        ALBEDO = h5_blend_add(src_g * c.a, H5_SCREEN_DST);
                        ALPHA = 1.0;
                    """
                : """
                        vec4 m = h5_blend_mix(src_g, c.a, H5_SCREEN_DST);
                        ALBEDO = m.rgb;
                        ALPHA = m.a;
                    """;
            shader = new Shader
            {
                Code = transparent ? $$"""
                    shader_type spatial;
                    render_mode {{key}};
                    #define H5_SCREEN_BLEND
                    #include "res://src/Render/H5Lit.gdshaderinc"
                    uniform sampler2D tex : filter_linear_mipmap, repeat_enable;   // raw (gamma-space) texels
                    uniform float speed = 0.3;
                    uniform float opacity = 1.0;   // an effect model's animated object opacity (EffectPlayer), 1 elsewhere
                    varying float war;
                    // Adventure fog of war (1 elsewhere): transparent objects are scaled by it too
                    // (FUN_00cf9a80 from the CTransparentRenderer).
                    void vertex() { war = h5_warfog_at((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz); }
                    void fragment() {
                        vec2 drift = vec2(1.0, 0.6) * speed * 0.05 * TIME;
                        vec4 a = texture(tex, UV + drift);
                        vec4 b = texture(tex, UV * 0.9 - drift * 0.7);
                        vec4 c = (a + b) * 0.5;
                        c.a *= opacity;
                        vec3 src_g = c.rgb * war;
                    {{blended}}
                    }
                    """ : $$"""
                    shader_type spatial;
                    render_mode {{key}};
                    #include "res://src/Render/H5Lit.gdshaderinc"
                    uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_enable;
                    uniform float speed = 0.3;
                    varying float war;
                    void vertex() { war = h5_warfog_at((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz); }
                    void fragment() {
                        vec2 drift = vec2(1.0, 0.6) * speed * 0.05 * TIME;
                        vec4 a = texture(tex, UV + drift);
                        vec4 b = texture(tex, UV * 0.9 - drift * 0.7);
                        vec4 c = (a + b) * 0.5;
                        ALBEDO = h5_war_mul(c.rgb, war);
                    }
                    """,
            };
            _cloudsShaders[key] = shader;
        }
        var m = new ShaderMaterial { Shader = shader };
        m.SetShaderParameter("tex", tex);
        m.SetShaderParameter("speed", param);
        return m;
    }

    /// <summary>
    /// Original-renderer lighting (H5Lit shaders driven by <see cref="H5Lighting"/>) instead of
    /// Godot's PBR materials.
    /// </summary>
    public static bool UseOriginalLighting = System.Environment.GetEnvironmentVariable("H5_LIGHTING") != "pbr";

    /// <summary>Meta on an M_REFLECT_WATER material: [Texture path or "", Bump path or "", DielMirror, FloatParam]
    /// (a scene with a reflection target swaps it for <see cref="Adventure.Water.SeaSurface.ReflectMaterial"/>).</summary>
    public const string ReflectWaterMeta = "h5_reflect_water";

    static Material BuildMaterial(MaterialData m, (string? Effect, float Param, bool AddPlaced, float DielMirror) fx)
    {
        if (fx.Effect == "M_REFLECT_WATER")
        {
            var water = WaterMaterial.Create(m.BumpTexture != null ? Game.Instance.LoadTexture(m.BumpTexture) : null);
            water.SetMeta(ReflectWaterMeta, new Godot.Collections.Array
                { m.DiffuseTexture ?? "", m.BumpTexture ?? "", fx.DielMirror, fx.Param });
            return water;
        }
        if (fx.Effect == "M_CLOUDS_H5")
            return CloudsMaterial(m.DiffuseTexture != null ? Game.Instance.LoadTexture(m.DiffuseTexture) : null, fx.Param,
                m.LightingMode == "L_SELFILLUM", m.AlphaMode is "AM_TRANSPARENT" or "AM_ALPHA_BLEND", fx.AddPlaced, m.TwoSided);

        if (UseOriginalLighting)
        {
            // The original renderer's lighting model (H5Lit; see H5Lighting for the evidence).
            var texture = m.DiffuseTexture != null ? Game.Instance.LoadTexture(m.DiffuseTexture) : null;
            var blend = m.AlphaMode switch
            {
                "AM_ALPHA_TEST" => H5LitMaterials.Blend.AlphaTest,
                // AddPlaced is not additive blending for world models: such surfaces (map markers,
                // helper cards) carry ~zero alpha and must stay invisible, as with alpha blending.
                "AM_TRANSPARENT" or "AM_ALPHA_BLEND" => H5LitMaterials.Blend.Alpha,
                "AM_OVERLAY" or "AM_OVERLAY_ZWRITE" => H5LitMaterials.Blend.Alpha,
                _ => H5LitMaterials.Blend.Opaque,
            };
            var lit = H5LitMaterials.Create(texture, blend, m.TwoSided, selfIllum: m.LightingMode is "L_NONE" or "L_SELFILLUM");
            if (m.AlphaMode is "AM_OVERLAY" or "AM_OVERLAY_ZWRITE") lit.RenderPriority = 1;
            return lit;
        }

        var mat = new StandardMaterial3D
        {
            CullMode = m.TwoSided ? BaseMaterial3D.CullModeEnum.Disabled : BaseMaterial3D.CullModeEnum.Back,
            Roughness = 1f - Math.Clamp(m.SpecFactor, 0f, 1f) * 0.5f,
        };
        if (m.DiffuseTexture != null && Game.Instance.LoadTexture(m.DiffuseTexture) is { } tex)
            mat.AlbedoTexture = tex;
        switch (m.AlphaMode)
        {
            case "AM_ALPHA_TEST":
                mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor;
                mat.AlphaScissorThreshold = 0.5f;
                break;
            case "AM_TRANSPARENT":
            case "AM_ALPHA_BLEND":
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                break;
            // Nival "overlay" materials are alpha-blended layers drawn over the terrain and
            // scenery (ground decals, cliff skirts with ragged alpha edges, cave floors);
            // they are lit like any surface. The _ZWRITE variant also writes depth.
            case "AM_OVERLAY":
                mat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
                mat.RenderPriority = 1;
                break;
            case "AM_OVERLAY_ZWRITE":
                mat.Transparency = BaseMaterial3D.TransparencyEnum.AlphaDepthPrePass;
                mat.RenderPriority = 1;
                break;
        }
        // L_SELFILLUM surfaces (lava, glowing crystals) light themselves; L_NONE is unlit.
        if (m.LightingMode is "L_NONE" or "L_SELFILLUM") mat.ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded;
        return mat;
    }
}
