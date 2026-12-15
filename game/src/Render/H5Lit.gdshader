// Opaque / alpha-tested original material lit like H5_Game.exe (see H5Lit.gdshaderinc).
shader_type spatial;
render_mode specular_disabled, ambient_light_disabled, diffuse_lambert;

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

varying vec3 v_lit;
varying vec3 v_shadow;
varying float v_fog;
varying float v_war;
varying vec3 v_tex;

void vertex() {
	vec3 wn = (MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz;
	vec3 lit_c, shadow_c;
	h5_vertex_colors(wn, lit_c, shadow_c);
	vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	if (on_terrain) {
		// The same expression as AdvTerrain.gdshader's: the surface must coincide with the CragTerrain copy under it.
		float lift = h5_terrain_height(terrain_heights, map_vertices, vec2(wp.x, -wp.z) / tile_size) - MODEL_MATRIX[3].y;
		wp.y += lift;
		VERTEX += inverse(mat3(MODEL_MATRIX)) * vec3(0.0, lift, 0.0);
	}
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
	if (self_illum > 0.5) {
		// Unlit: no light pass contributes, so emit the texel directly.
		EMISSION = h5_srgb_to_linear(mix(h5_fog_color, t.rgb * v_war, clamp(v_fog + 1.0 - v_war, 0.0, 1.0)));
		ALBEDO = vec3(0.0);
	}
#ifdef H5_BLEND
	// Only blended variants write ALPHA: any ALPHA write moves a Godot material into the
	// transparent pass (no depth write, drawn last), which made opaque scenery cover objects.
	ALPHA = t.a * opacity;
#endif
}

void light() {
	if (LIGHT_IS_DIRECTIONAL) {
		float s = receive_shadow > 0.5 ? ATTENUATION : 1.0;
		vec3 vc = mix(v_shadow, v_lit, s);
#ifdef H5_LIGHTMAP
		// The shadowed vertex colour plus the lightmap; no shadow map (ps_1_1 0x11 does not sample one).
		DIFFUSE_LIGHT += h5_srgb_to_linear(h5_finish_lightmap(v_tex, v_shadow, v_fog, v_war, v_lm.rgb));
#else
		DIFFUSE_LIGHT += h5_srgb_to_linear(h5_finish(v_tex, vc, v_fog, v_war));
#endif
	} else {
		// Dynamic point lights add to the vertex colour in the original; approximate per pixel.
		float ndl = max(dot(NORMAL, LIGHT), 0.0);
		DIFFUSE_LIGHT += h5_srgb_to_linear(clamp(h5_light_scale * v_tex * LIGHT_COLOR * ndl * ATTENUATION / PI, 0.0, 1.0)) * v_fog * v_war;
	}
}
