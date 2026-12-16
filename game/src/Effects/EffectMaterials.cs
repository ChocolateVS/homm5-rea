using Godot;
using H5.Assets.Model;

namespace H5Reborn.Effects;

/// <summary>
/// Materials for effect meshes (glows, weapon trails). Effect textures are exported
/// premultiplied (CONVERT_TRANSPARENT) or with zero alpha for additive use
/// (CONVERT_TRANSPARENT_ADD), so AM_TRANSPARENT maps to a premultiplied blend that
/// covers both; L_SELFILLUM is unlit.
/// </summary>
public static class EffectMaterials
{
    static Shader? _premul, _premulLit;

    static Shader Premul(bool lit) => lit
        ? _premulLit ??= Make(lit: true)
        : _premul ??= Make(lit: false);

    static Shader Make(bool lit) => new()
    {
        Code = $$"""
            shader_type spatial;
            render_mode {{(lit ? "" : "unshaded, ")}}blend_premul_alpha, cull_back, depth_draw_never, shadows_disabled;
            {{(lit ? "" : "#define H5_SCREEN_BLEND")}}
            #include "res://src/Render/H5Lit.gdshaderinc"
            uniform sampler2D tex : source_color, filter_linear_mipmap;
            uniform bool two_sided = false;
            // Animated object opacity (Granny "Transparency" tracks); premultiplied, so it scales colour too.
            uniform float opacity = 1.0;
            // Adventure fog of war (1 elsewhere): an effect's models are model surfaces like any other, their colour
            // scaled by w in the vertex shader (H5_Game.exe VS table 00f715b0, c30 from 00896430).
            varying float war;
            void vertex() { war = h5_warfog_at((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz); }
            void fragment() {
                vec4 t = texture(tex, UV);
            {{(lit ? """
                ALBEDO = h5_war_mul(t.rgb, war) * opacity;
                ALPHA = t.a * opacity;
            """ : """
                // ONE / INVSRCALPHA on the 8-bit target, in gamma space (h5_blend_premul).
                vec4 b = h5_blend_premul(h5_gamma(t.rgb) * war * opacity, t.a * opacity, H5_SCREEN_DST);
                ALBEDO = b.rgb;
                ALPHA = b.a;
            """)}}
            }
            """,
    };

    static readonly Dictionary<(bool, bool, bool, bool), Shader> _selfIllum = new();
    static readonly Dictionary<Shader, Shader> _selfIllumFading = new();

    /// <summary>
    /// Opaque / alpha-tested L_SELFILLUM effect surface: the texture as is, times the fog of war. The
    /// <paramref name="fading"/> variant is blended by <c>opacity</c> (see <see cref="Fading"/>): mixed, or additive for an
    /// AddPlaced material — the generic material 00899720 queues an opaque surface without blending at full opacity and,
    /// for a faded instance (opacity &lt; 1, flags | 8), picks the additive blend (0x80) over the mixed one (0x140) when
    /// the material description's AddPlaced byte (00b83010: +0xb5 → desc +0x60 → 00898e10 +0x96) is set.
    /// </summary>
    static Shader SelfIllum(bool alphaTest, bool twoSided, bool fading = false, bool additive = false)
    {
        if (_selfIllum.TryGetValue((alphaTest, twoSided, fading, additive), out var s)) return s;
        s = new Shader
        {
            Code = $$"""
                shader_type spatial;
                render_mode unshaded, {{(twoSided ? "cull_disabled" : "cull_back")}}{{(fading && additive ? ", blend_add" : "")}};
                {{(fading ? "#define H5_SCREEN_BLEND" : "")}}
                #include "res://src/Render/H5Lit.gdshaderinc"
                uniform sampler2D tex : source_color, filter_linear_mipmap, repeat_enable;
                uniform bool has_tex = false;
                uniform float opacity = 1.0;
                // Adventure fog of war (1 elsewhere), as in the premultiplied shader above.
                varying float war;
                void vertex() { war = h5_warfog_at((MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz); }
                void fragment() {
                    vec4 t = has_tex ? texture(tex, UV) : vec4(1.0);
                    {{(alphaTest ? "if (t.a < 0.5) discard;" : "")}}
                {{(!fading ? """
                    ALBEDO = h5_war_mul(t.rgb, war);
                """ : additive ? """
                    // SRCALPHA / ONE in gamma space (h5_blend_add).
                    vec3 add = h5_gamma(t.rgb) * war;
                    ALBEDO = h5_blend_add(OUTPUT_IS_SRGB ? add : add * opacity, H5_SCREEN_DST);
                    ALPHA = OUTPUT_IS_SRGB ? opacity : 1.0;
                """ : """
                    // SRCALPHA / INVSRCALPHA in gamma space (h5_blend_mix).
                    vec4 b = h5_blend_mix(h5_gamma(t.rgb) * war, opacity, H5_SCREEN_DST);
                    ALBEDO = b.rgb;
                    ALPHA = b.a;
                """)}}
                }
                """,
        };
        _selfIllum[(alphaTest, twoSided, fading, additive)] = s;
        if (!fading) _selfIllumFading[s] = SelfIllum(alphaTest, twoSided, fading: true, additive);
        return s;
    }

    /// <summary>The alpha-blended twin of an opaque self-illuminated effect shader, for a surface whose animated opacity
    /// drops below 1 (an opaque material stays in the opaque pass until then); null for every other shader.</summary>
    public static Shader? Fading(Shader? s) => s != null && _selfIllumFading.TryGetValue(s, out var f) ? f : null;

    /// <summary>Per model material index: an override material, or null to keep ModelBuilder's.</summary>
    public static Material?[] ForModel(ModelAsset asset)
    {
        var result = new Material?[asset.Materials.Count];
        var effects = Render.ModelBuilder.MaterialEffects(asset);
        for (int i = 0; i < result.Length; i++)
        {
            var m = asset.Materials[i];
            // M_REFLECT_WATER on an effect model is the material whatever model carries it: ModelBuilder's. M_CLOUDS_H5 (the
            // main menu's `clouds` layers) stays on the effect shader below: ModelBuilder's clouds material rests on ps
            // 00f71e14's c0, which 00897c30 sets to the draw record's +0x14 float (queue 0089a790: *(*(ctx + 4) + 0x10)),
            // not traced further (GAP, docs/rules/ADVENTURE_RENDER.md); taken as 1 it washed the menu out in lavender.
            if (i < effects.Count && effects[i].Effect is "M_REFLECT_WATER") continue;
            var tex = m.DiffuseTexture != null ? Game.Instance.LoadTexture(m.DiffuseTexture) : null;
            switch (m.AlphaMode)
            {
                case "AM_TRANSPARENT":
                {
                    var mat = new ShaderMaterial { Shader = Premul(lit: m.LightingMode != "L_SELFILLUM") };
                    var premul = m.DiffuseTexture != null ? EffectAssets.LoadPremultipliedTexture(m.DiffuseTexture) : null;
                    if (premul != null) mat.SetShaderParameter("tex", premul);
                    if (m.TwoSided) mat.Shader = TwoSided(mat.Shader);
                    result[i] = mat;
                    break;
                }
                case "AM_OVERLAY":
                case "AM_OVERLAY_ZWRITE":
                    result[i] = Render.OverlayMaterial.Create(tex, m.TwoSided);
                    break;
                default:
                    if (m.LightingMode == "L_SELFILLUM")
                    {
                        bool addPlaced = i < effects.Count && effects[i].AddPlaced;
                        var lit = new ShaderMaterial { Shader = SelfIllum(m.AlphaMode == "AM_ALPHA_TEST", m.TwoSided, additive: addPlaced) };
                        lit.SetShaderParameter("tex", tex);
                        lit.SetShaderParameter("has_tex", tex != null);
                        result[i] = lit;
                    }
                    break;
            }
        }
        return result;
    }

    static readonly Dictionary<Shader, Shader> _twoSided = new();
    static Shader TwoSided(Shader s)
    {
        if (_twoSided.TryGetValue(s, out var t)) return t;
        t = new Shader { Code = s.Code.Replace("cull_back", "cull_disabled") };
        _twoSided[s] = t;
        return t;
    }

    /// <summary>
    /// Applies per-material overrides to a mesh built by ModelBuilder.BuildMesh, whose
    /// surfaces follow the model's parts in order, skipping parts without geometry.
    /// </summary>
    public static void Apply(MeshInstance3D mesh, ModelAsset asset, Material?[] materials)
    {
        int surface = 0;
        foreach (var part in asset.Mesh.Parts)
        {
            if (part.Positions.Length == 0 || part.Indices.Length == 0) continue;
            if (part.MaterialIndex >= 0 && part.MaterialIndex < materials.Length && materials[part.MaterialIndex] is { } m)
                mesh.SetSurfaceOverrideMaterial(surface, m);
            surface++;
        }
    }
}
