shader_type spatial;
render_mode cull_back, specular_disabled, ambient_light_disabled, diffuse_lambert;

#include "res://src/Render/H5Lit.gdshaderinc"

// Adventure-map terrain. Same blending as the combat terrain (layer 0 is the base,
// every later layer is laid over the result with its per-vertex weight, in draw
// order) but with up to 32 layers, as adventure maps use 20+ tile types.
// Texels are sampled raw (gamma space) and lit like the original renderer
// (per-vertex colours, shadow selection, fog: see H5Lit.gdshaderinc).
uniform sampler2DArray layers : filter_linear_mipmap_anisotropic, repeat_enable;
// Layer weights, four layers per slice (one array: see AdvTerrain.BuildMaterial on the sampler count).
uniform sampler2DArray weights : filter_linear, repeat_disable;
uniform int layer_count = 1;
uniform float tiles_per_texture = 8.0;
// World-mapped variant (AdvTerrain.WorldMapped): a model surface textured and lit as the terrain under it (the
// CragTerrain surfaces of terrain objects), its map position taken from the world position (map x = X / tile_size,
// map y = -Z / tile_size) instead of UV / UV2; its normal the model's bent by the record grid's slope terms (009d9bf0;
// terrain_heights .gb), or with the tile-vertex heights the terrain's vertex normals (xyz * 0.5 + 0.5).
uniform bool world_mapped = false;
uniform float tile_size = 2.0;
uniform vec2 map_vertices = vec2(1.0);
uniform sampler2D terrain_normals : filter_linear, repeat_disable;
// World-mapped vertices stand on the terrain: their height above the model's origin is kept and the origin's height
// replaced by the terrain's (one float per map vertex, interpolated in the vertex's tile) under the vertex.
uniform sampler2D terrain_heights : filter_nearest, repeat_disable;
// Adventure map: terrain_heights holds the record grid ((2W+1) × (2H+1), record_size) read as the exe does.
uniform bool height_records = false;
uniform vec2 record_size = vec2(1.0);

varying vec3 v_lit;
varying vec3 v_shadow;
varying float v_fog;
varying float v_war;
varying vec3 v_tex;
varying vec2 v_map;

vec4 weight_texel(int t, vec2 uv) {
	return texture(weights, vec3(uv, float(t)));
}

void vertex() {
	vec3 wp = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	v_map = vec2(wp.x, -wp.z) / tile_size;
	vec3 wn = (MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz;
	if (world_mapped) {
		float lift = (height_records ? h5_record_height(terrain_heights, record_size, 2.0 * v_map) : h5_terrain_height(terrain_heights, map_vertices, v_map)) - MODEL_MATRIX[3].y;
		wp.y += lift;
		VERTEX += inverse(mat3(MODEL_MATRIX)) * vec3(0.0, lift, 0.0);
		if (height_records) {
			// 009d9bf0: the model's normal + the record grid's slope terms (r3, r2, 0), normalized (H5Lit's on_terrain).
			vec2 sl = h5_record_slopes(terrain_heights, record_size, 2.0 * v_map);
			wn = normalize(normalize(wn) + vec3(sl.y, 0.0, -sl.x));
		} else wn = normalize(textureLod(terrain_normals, (v_map + 0.5) / map_vertices, 0.0).xyz * 2.0 - 1.0);
		NORMAL = (inverse(MODEL_MATRIX) * vec4(wn, 0.0)).xyz;
	}
	vec3 lit_c, shadow_c;
	h5_vertex_colors(wn, lit_c, shadow_c);
	h5_point_lights_add(wp, wn, lit_c, shadow_c);
	v_lit = lit_c;
	v_shadow = shadow_c;
	v_fog = h5_fog_factor(-(VIEW_MATRIX * vec4(wp, 1.0)).z, wp.y);
	v_war = h5_warfog_at(wp);
}

void fragment() {
	if (h5_reflect_clipped(VERTEX, INV_VIEW_MATRIX, CAMERA_POSITION_WORLD)) discard;
	vec2 map = world_mapped ? v_map : UV;
	vec2 wuv = world_mapped ? (v_map + 0.5) / map_vertices : UV2;
	vec2 uv = map / tiles_per_texture;
	vec3 col = texture(layers, vec3(uv, 0.0)).rgb;
	vec4 w4 = vec4(0.0);
	for (int i = 1; i < layer_count; i++) {
		int c = i % 4;
		if (c == 0 || i == 1) w4 = weight_texel(i / 4, wuv);
		float w = c == 0 ? w4.r : (c == 1 ? w4.g : (c == 2 ? w4.b : w4.a));
		if (w > 0.002) {
			col = mix(col, texture(layers, vec3(uv, float(i))).rgb, w);
		}
	}
	v_tex = col;
	ALBEDO = vec3(1.0);
}

void light() {
	if (LIGHT_IS_DIRECTIONAL) {
		DIFFUSE_LIGHT += h5_srgb_to_linear(h5_finish(v_tex, mix(v_shadow, v_lit, ATTENUATION), v_fog, v_war));
	} else {
		float ndl = max(dot(NORMAL, LIGHT), 0.0);
		DIFFUSE_LIGHT += h5_srgb_to_linear(clamp(h5_light_scale * v_tex * LIGHT_COLOR * ndl * ATTENUATION / PI, 0.0, 1.0)) * v_fog * v_war;
	}
}
