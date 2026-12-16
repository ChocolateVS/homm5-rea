// Opaque / alpha-tested original material lit like H5_Game.exe (see H5Lit.gdshaderinc).
shader_type spatial;
render_mode specular_disabled, ambient_light_disabled, diffuse_lambert;

#ifdef H5_BLEND
#define H5_SCREEN_BLEND
#endif
#include "res://src/Render/H5Lit.gdshaderinc"

uniform sampler2D tex : filter_linear_mipmap, repeat_enable;   // raw (gamma-space) texels
uniform float alpha_scissor = -1.0;   // < 0: opaque
uniform float receive_shadow = 1.0;   // material ReceiveShadow
uniform float self_illum = 0.0;       // L_SELFILLUM: texture shown as is
uniform float opacity = 1.0;
uniform bool use_fog = true;          // material AffectedByFog
// A skinned model's rest box, centre and half diagonal in model space (ModelBuilder); w < 0: lit per vertex.
uniform vec4 skin_bounds = vec4(0.0, 0.0, 0.0, -1.0);
uniform bool static_lights = true;    // false: a lightmapped part, the static point lights skip it (FUN_00cfa830)
#ifdef H5_LIGHTMAP
// A town part's baked lightmap page (H5LitMaterials.Lightmapped), linear, no mips, clamped (sampler preset 3, texture
// without the wrap flag). Its coordinates: vs 0x1e (00f51c68) oT1 = TEXCOORD1 * c31.x + c31.y, c31 = (1/65536, 0.5) set
// by pass 102 (00897810); TEXCOORD1 is the geometry's second short pair (UV2 here, already / 2048).
uniform sampler2D lightmap : filter_linear, repeat_disable;
varying vec4 v_lm;
#endif
// Surfaces drawn with the terrain (AdvTerrain.OnTerrain): each vertex keeps its height above the model's origin and
// stands on the terrain under it, as the world-mapped CragTerrain surface it lies on (AdvTerrain.gdshader).
uniform bool on_terrain = false;
uniform float tile_size = 2.0;
uniform vec2 map_vertices = vec2(1.0);
uniform sampler2D terrain_heights : filter_nearest, repeat_disable;
// Adventure map: terrain_heights holds the record grid ((2W+1) × (2H+1), record_size) read as the exe does.
uniform bool height_records = false;
uniform vec2 record_size = vec2(1.0);

varying vec3 v_lit;
varying vec3 v_shadow;
varying float v_fog;
varying float v_war;
varying vec3 v_tex;
#ifdef H5_BLEND
varying vec3 v_dst;     // the opaque scene under the fragment (Forward+ only, see h5_blend_mix)
varying float v_alpha;  // the surface's alpha
varying float v_alpha2; // the ALPHA written (Forward+: raised by h5_blend_alpha where needed)
#endif

// A blended variant's gamma-space colour as the value its blend needs: AM_TRANSPARENT mixes it with the target in
// gamma space, AddPlaced (H5_ADD, SRCALPHA / ONE) adds colour × alpha (H5Lit.gdshaderinc h5_blend_mix). Forward+: the
// linear value (ALBEDO / DIFFUSE_LIGHT space alike); Compatibility: the gamma colour itself (the hardware blends gamma
// values with ALPHA = a), which the caller writes through h5_compat_albedo (EMISSION) or h5_diffuse (DIFFUSE_LIGHT).
#ifdef H5_BLEND
vec3 h5_blended(vec3 c, float a, float a2, vec3 dst) {
	if (OUTPUT_IS_SRGB) return clamp(c, 0.0, 1.0);
#ifdef H5_ADD
	return h5_blend_add(c * a, dst);
#else
	return h5_blend_solve(h5_blend_target(c, a, dst), a2, dst);
#endif
}
#endif

void vertex() {
	vec3 wn = (MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz;
	vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	if (on_terrain) {
		// 009d9bf0: z += the record grid's r0 and the normal = normalize(n + (r3, r2, 0)), r2 / r3 the record's slope terms
		// (00c0e5b0: f1(x, y - 1) - f1(x, y + 1), f1(x - 1, y) - f1(x + 1, y)), all read bilinearly in the same cell.
		vec2 mp = vec2(wp.x, -wp.z) / tile_size;
		float lift = (height_records ? h5_record_height(terrain_heights, record_size, 2.0 * mp) : h5_terrain_height(terrain_heights, map_vertices, mp)) - MODEL_MATRIX[3].y;
		wp.y += lift;
		VERTEX += inverse(mat3(MODEL_MATRIX)) * vec3(0.0, lift, 0.0);
		if (height_records) {
			vec2 s = h5_record_slopes(terrain_heights, record_size, 2.0 * mp);   // (r2, r3)
			wn = normalize(normalize(wn) + vec3(s.y, 0.0, -s.x));   // map (x, y, z) = Godot (x, -z, y)
			NORMAL = normalize((inverse(MODEL_MATRIX) * vec4(wn, 0.0)).xyz);
		}
	}
	vec3 lit_c, shadow_c;
	h5_vertex_colors(wn, lit_c, shadow_c);
	if (static_lights) {
		if (skin_bounds.w >= 0.0)
			h5_point_lights_object((MODEL_MATRIX * vec4(skin_bounds.xyz, 1.0)).xyz, skin_bounds.w * length(MODEL_MATRIX[0].xyz), wn, lit_c, shadow_c);
		else h5_point_lights_add(wp, wn, lit_c, shadow_c);
	}
	v_lit = lit_c;
	v_shadow = shadow_c;
	float depth = -(VIEW_MATRIX * vec4(wp, 1.0)).z;
	v_fog = use_fog ? h5_fog_factor(depth, wp.y) : 1.0;
	v_war = h5_warfog_at(wp);
}

void fragment() {
	if (h5_reflect_clipped(VERTEX, INV_VIEW_MATRIX, CAMERA_POSITION_WORLD)) discard;
	vec4 t = texture(tex, UV);
#ifdef H5_LIGHTMAP
	v_lm = texture(lightmap, UV2 / 32.0 + 0.5);
#endif
	if (alpha_scissor >= 0.0 && t.a < alpha_scissor) discard;
	v_tex = t.rgb;
	ALBEDO = vec3(1.0);
#ifdef H5_BLEND
	// Only blended variants write ALPHA: any ALPHA write moves a Godot material into the
	// transparent pass (no depth write, drawn last), which made opaque scenery cover objects.
	v_alpha = t.a * opacity;
	v_dst = H5_SCREEN_DST;
	vec3 e = mix(h5_fog_color, t.rgb * v_war, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
#ifdef H5_ADD
	v_alpha2 = OUTPUT_IS_SRGB ? v_alpha : 1.0;   // Forward+ writes the finished sum (h5_blend_add)
#else
	// The light pass picks the lit or the shadowed colour (shadow map): an alpha that serves both.
#ifdef H5_LIGHTMAP
	vec3 c_lit = h5_finish_lightmap(t.rgb, v_shadow, v_fog, v_war, v_lm.rgb);
	vec3 c_sh = c_lit;
#else
	vec3 c_lit = h5_finish(t.rgb, v_lit, v_fog, v_war);
	vec3 c_sh = h5_finish(t.rgb, v_shadow, v_fog, v_war);
#endif
	if (self_illum > 0.5) {
		c_lit = e;
		c_sh = e;
	}
	v_alpha2 = max(h5_blend_alpha(h5_blend_target(c_lit, v_alpha, v_dst), v_alpha, v_dst),
		h5_blend_alpha(h5_blend_target(c_sh, v_alpha, v_dst), v_alpha, v_dst));
#endif
	ALPHA = v_alpha2;
#endif
	if (self_illum > 0.5) {
		// Unlit: no light pass contributes, so emit the texel directly.
#ifdef H5_BLEND
		vec3 be = h5_blended(e, v_alpha, v_alpha2, v_dst);
		EMISSION = OUTPUT_IS_SRGB ? h5_compat_albedo(be) : be;
#else
		vec3 e = mix(h5_fog_color, t.rgb * v_war, clamp(v_fog + 1.0 - v_war, 0.0, 1.0));
		EMISSION = h5_albedo(e);
#endif
		ALBEDO = vec3(0.0);
	}
}

void light() {
	if (LIGHT_IS_DIRECTIONAL) {
		float s = receive_shadow > 0.5 ? ATTENUATION : 1.0;
		vec3 vc = mix(v_shadow, v_lit, s);
#ifdef H5_LIGHTMAP
		// The shadowed vertex colour plus the lightmap; no shadow map (ps_1_1 0x11 does not sample one).
		vec3 c = h5_finish_lightmap(v_tex, v_shadow, v_fog, v_war, v_lm.rgb);
#else
		vec3 c = h5_finish(v_tex, vc, v_fog, v_war);
#endif
#ifdef H5_BLEND
		// DIFFUSE_LIGHT is linear in both renderers; h5_blended gives an ALBEDO-space value.
		vec3 b = h5_blended(c, v_alpha, v_alpha2, v_dst);
		DIFFUSE_LIGHT += OUTPUT_IS_SRGB ? h5_diffuse(b) : b;
#else
		DIFFUSE_LIGHT += h5_diffuse(c);
#endif
	} else {
		// Dynamic point lights add to the vertex colour in the original; approximate per pixel.
		float ndl = max(dot(NORMAL, LIGHT), 0.0);
		DIFFUSE_LIGHT += h5_diffuse(clamp(h5_light_scale * v_tex * LIGHT_COLOR * ndl * ATTENUATION / PI, 0.0, 1.0)) * v_fog * v_war;
	}
}
