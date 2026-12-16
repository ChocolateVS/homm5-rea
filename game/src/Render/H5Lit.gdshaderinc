// Original Heroes V lighting (H5_Game.exe), shared by model and terrain shaders.
//
// Per-vertex colours (MMX kernel FUN_00cf92c0, state FUN_00cf8950, light FUN_008fec90). The kernel adds
// base + c1 * max(d,0) + c2 * max(-d,0), and FUN_00b77910 hands it the record's colours as differences from the
// ambient colour (Light - Ambient, Shade - Ambient, IncidentShadow - Ambient), so:
//   d = dot(N, L)  (L = direction towards the sun)
//   lit    = Ambient + (Light    - Ambient) * max(d,0) + (Shade - Ambient) * max(-d,0)
//   shadow = Ambient + (Incident - Ambient) * max(d,0) + (Shade - Ambient) * max(-d,0)
// each clamped to [0,1] (stored as vertex bytes): a face towards the sun has the Light colour, a face edge-on the
// Ambient colour, a face turned away the Shade colour. The pixel shader picks lit or shadow with
// the shadow map and outputs saturate(4 * texture * colour) in gamma space (ps: mul_x4_sat / c7.x = 4;
// h5_light_scale, see H5Lighting.cs).
// Fog (FUN_009add40): f = min((MaxDist - viewDepth) / (MaxDist - MinDist),
//                             (MaxZ - worldZ) / (MaxZ - MinZ)), clamped, colour = lerp(fog, c, f).
// Fog of war (adventure map, FUN_005b1260 / FUN_00cf9420 / vs constants c30 in FUN_00896430):
// w = A*t + B*(1-t), sampled per vertex from the corner grids (WarFogGrid), multiplies the vertex
// colour, and the fog factor becomes clamp(f + 1 - w): unexplored ground is black, not fogged.
//
// Godot multiplies DIFFUSE_LIGHT by ALBEDO and converts linear -> sRGB on output, so shaders
// using this file set ALBEDO = 1 and write the finished gamma-space colour, converted to
// linear, into DIFFUSE_LIGHT from the directional light pass.
//
// The two renderers' colour spaces (measured with a probe scene, Godot 4.7.2; docs/rules/ADVENTURE_RENDER.md
// "Renderer colour spaces"): DIFFUSE_LIGHT is linear in both. ALBEDO / EMISSION values, source_color texture samples
// and uniforms, and the screen texture are linear in Forward+ but sRGB-encoded (gamma) in the Compatibility renderer
// (OUTPUT_IS_SRGB; drivers/gles3/shaders/scene.glsl: albedo = srgb_to_linear(albedo) ... linear_to_srgb on output),
// whose blending also works on the gamma values of the 8-bit target, as D3D9 does in H5_Game.exe. Forward+ blends in
// linear space. A SubViewport's image is sRGB-encoded in both. Unshaded shaders go through h5_albedo / h5_gamma.

global uniform vec3 h5_sun_dir;       // world space, towards the sun
global uniform vec3 h5_light_color;
global uniform vec3 h5_ambient_color;
global uniform vec3 h5_shade_color;
global uniform vec3 h5_incident_color;
global uniform float h5_light_scale;
global uniform vec4 h5_fog_params;    // MinDist, MaxDist, MinZ, MaxZ (world units; height = world Y)
global uniform vec3 h5_fog_color;
global uniform float h5_fog_enabled;  // 0 = off, 1 = on
global uniform sampler2D h5_warfog_a;  // new grid (R8, one texel per tile corner)
global uniform sampler2D h5_warfog_b;  // previous grid
global uniform vec4 h5_warfog;         // x = t (A weight), y = enabled, z/w = texel index masks (nextPow2 - 1)
// filter_nearest: read with texelFetch; a float texture is not filterable on every WebGL 2 device.
global uniform sampler2D h5_point_lights : filter_nearest, repeat_disable;   // RGBAF, one column per light: row 0 = world position, radius; row 1 = colour cubed
global uniform float h5_point_light_count;
// Water reflection (Adventure/Water/SeaReflection.cs): the height of the reflecting water, -1e9 when there is none.
// The mirrored camera sits below it and must not draw what lies under the water; the main camera never is below it.
global uniform float h5_reflect_clip;
bool h5_reflect_clipped(vec3 view_vertex, mat4 inv_view, vec3 camera_pos) {
	return camera_pos.y < h5_reflect_clip && (inv_view * vec4(view_vertex, 1.0)).y < h5_reflect_clip;
}

vec3 h5_srgb_to_linear(vec3 c) {
	c = clamp(c, 0.0, 1.0);
	return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

vec3 h5_linear_to_srgb(vec3 l) {
	l = clamp(l, 0.0, 1.0);
	return mix(l * 12.92, 1.055 * pow(l, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), l));
}

// The Compatibility renderer turns ALBEDO into linear and back with two approximations that do not cancel
// (Godot 4.7.2 drivers/gles3/shaders/tonemap_inc.glsl: srgb_to_linear(c) = c·(c·(0.305306011·c + 0.682171111) +
// 0.012522878), linear_to_srgb(l) = max(1.055·l^(1/2.4) − 0.055, 0)), so an ALBEDO of g lands darker than g (0.1 as
// 0.089, everything below ~0.035 as 0). The ALBEDO that lands as g: the root x of srgb_to_linear(x) =
// ((g + 0.055) / 1.055)^2.4 (Newton; the cubic is increasing and convex on [0, 1], so it converges from above).
vec3 h5_compat_albedo(vec3 g) {
	g = clamp(g, 0.0, 1.0);
	vec3 l = pow((g + 0.055) / 1.055, vec3(2.4));
	vec3 x = max(g, l / 0.012522878 * step(g, vec3(0.0)));
	for (int i = 0; i < 5; i++) {
		vec3 p = x * (x * (x * 0.305306011 + 0.682171111) + 0.012522878) - l;
		vec3 d = x * (x * 0.915918033 + 1.364342222) + 0.012522878;
		x = max(x - p / d, vec3(0.0));
	}
	return x;
}

// A gamma-space colour as the DIFFUSE_LIGHT (with ALBEDO = 1) that lands as it: Forward+ decodes sRGB exactly; the
// Compatibility renderer's output conversion max(1.055·l^(1/2.4) − 0.055, 0) has the exact inverse below (ALBEDO 1 stays
// 1 through its cubic), where the sRGB decode let everything under ~0.012 land as 0.
vec3 h5_diffuse(vec3 g) {
	if (OUTPUT_IS_SRGB) return pow((clamp(g, 0.0, 1.0) + 0.055) / 1.055, vec3(2.4));
	return h5_srgb_to_linear(g);
}

// A gamma-space colour as the value an ALBEDO / EMISSION write needs in this renderer.
vec3 h5_albedo(vec3 g) {
	return OUTPUT_IS_SRGB ? h5_compat_albedo(g) : h5_srgb_to_linear(g);
}

// An ALBEDO-space value (a source_color texture sample, a screen texel) as the gamma-space colour.
vec3 h5_gamma(vec3 a) {
	return OUTPUT_IS_SRGB ? clamp(a, 0.0, 1.0) : h5_linear_to_srgb(a);
}

// An AM_TRANSPARENT surface (blend_mix) of gamma-space colour src and alpha a: the target must get the exe's
// lerp(dst, src, a) in gamma space (D3D9 SRCALPHA / INVSRCALPHA on the 8-bit target). The Compatibility renderer
// blends gamma values itself. Forward+ blends in linear space, so there the surface reads the opaque scene under it
// (dst_l, the screen texture: H5_SCREEN_BLEND below) and writes the linear value whose linear blend gives the result.
// A dark surface over a bright scene needs a larger alpha than a for that (the gamma blend darkens more than any
// non-negative linear one at alpha a): h5_blend_alpha raises it just enough, h5_blend_solve gives the value for it.
// Exact over every opaque background; in Forward+ overlapping blended surfaces combine in linear space.
vec3 h5_blend_target(vec3 src, float a, vec3 dst_l) {
	return h5_srgb_to_linear(mix(h5_linear_to_srgb(dst_l), clamp(src, 0.0, 1.0), a));
}

float h5_blend_alpha(vec3 target, float a, vec3 dst_l) {
	if (OUTPUT_IS_SRGB) return a;
	vec3 r = mix(vec3(1.0), target / max(dst_l, vec3(1e-6)), step(vec3(1e-6), dst_l));
	return max(a, clamp(1.0 - min(r.x, min(r.y, r.z)), 0.0, 1.0));
}

vec3 h5_blend_solve(vec3 target, float a, vec3 dst_l) {
	return a > 0.001 ? clamp((target - dst_l * (1.0 - a)) / a, 0.0, 1.0) : vec3(0.0);
}

// rgb = the value to write (ALBEDO space), a = the ALPHA to write.
vec4 h5_blend_mix(vec3 src, float a, vec3 dst_l) {
	if (OUTPUT_IS_SRGB) return vec4(h5_compat_albedo(src), a);
	vec3 target = h5_blend_target(src, a, dst_l);
	float a2 = h5_blend_alpha(target, a, dst_l);
	return vec4(h5_blend_solve(target, a2, dst_l), a2);
}

// blend_premul_alpha (the effects' ONE / INVSRCALPHA): dst · (1 − a) + src, src already × alpha, in gamma space; as
// h5_blend_mix (rgb = the value, a = the ALPHA to write).
vec4 h5_blend_premul(vec3 src, float a, vec3 dst_l) {
	if (OUTPUT_IS_SRGB) return vec4(h5_compat_albedo(src), a);
	vec3 target = h5_srgb_to_linear(clamp(h5_linear_to_srgb(dst_l) * (1.0 - a) + src, 0.0, 1.0));
	float a2 = h5_blend_alpha(target, a, dst_l);
	return vec4(clamp(target - dst_l * (1.0 - a2), 0.0, 1.0), a2);
}

// ALBEDO for an additive surface (blend_add, ALPHA = 1) adding the gamma-space colour add: dst + add on the 8-bit
// target (D3D9 ONE / ONE or SRCALPHA / ONE with add = src · alpha), as h5_blend_mix.
vec3 h5_blend_add(vec3 add, vec3 dst_l) {
	if (OUTPUT_IS_SRGB) return h5_compat_albedo(add);
	return max(h5_srgb_to_linear(clamp(h5_linear_to_srgb(dst_l) + add, 0.0, 1.0)) - dst_l, vec3(0.0));
}

// H5_SCREEN_DST: the opaque scene under the fragment (linear) for h5_blend_mix / h5_blend_add. Only Forward+ needs it:
// the Compatibility renderer gets no screen texture (no back-buffer copy in the web build, one sampler fewer).
#ifdef H5_SCREEN_BLEND
#if CURRENT_RENDERER == RENDERER_COMPATIBILITY
#define H5_SCREEN_DST vec3(0.0)
#else
uniform sampler2D h5_screen_tex : hint_screen_texture, filter_nearest;
#define H5_SCREEN_DST textureLod(h5_screen_tex, SCREEN_UV, 0.0).rgb
#endif
#endif

void h5_vertex_colors(vec3 world_normal, out vec3 lit, out vec3 shadowed) {
	float d = dot(normalize(world_normal), normalize(h5_sun_dir));
	float pos = max(d, 0.0), neg = max(-d, 0.0);
	vec3 back = (h5_shade_color - h5_ambient_color) * neg;
	lit = clamp(h5_ambient_color + (h5_light_color - h5_ambient_color) * pos + back, 0.0, 1.0);
	shadowed = clamp(h5_ambient_color + (h5_incident_color - h5_ambient_color) * pos + back, 0.0, 1.0);
}

// Static point lights (map objects' pointLights; H5Lighting.SetPointLights has the exe functions): per vertex and light
// max(N.D, 0) * (1 - q) / (64 q + 0.25) * colour^3 with q = d^2 / R^2, summed with saturation (16-bit fixed point in the
// exe: the factor tops out at 4, each term and the sum at 1), and the vertex colours become cbrt(colour^3 + sum).
void h5_point_lights_add(vec3 world_pos, vec3 world_normal, inout vec3 lit, inout vec3 shadowed) {
	int n = int(h5_point_light_count + 0.5);
	if (n <= 0) return;
	vec3 nn = normalize(world_normal);
	vec3 acc = vec3(0.0);
	for (int i = 0; i < n; i++) {
		vec4 pr = texelFetch(h5_point_lights, ivec2(i, 0), 0);
		vec3 d = pr.xyz - world_pos;
		float d2 = dot(d, d), r2 = pr.w * pr.w;
		if (d2 >= r2 || d2 <= 0.0) continue;
		float q = d2 / r2;
		float s = min(max(dot(nn, d) * inversesqrt(d2), 0.0) * (1.0 - q) / (64.0 * q + 0.25), 4.0);
		acc = min(acc + min(s * texelFetch(h5_point_lights, ivec2(i, 1), 0).rgb, 1.0), 1.0);
	}
	lit = pow(min(lit * lit * lit + acc, 1.0), vec3(1.0 / 3.0));
	shadowed = pow(min(shadowed * shadowed * shadowed + acc, 1.0), vec3(1.0 / 3.0));
}

// A skinned object (H5_Game.exe 00cf9880, the branch for objects drawn through 00c6b0b0): one light vector per light for
// the whole object. With C, r the centre and half diagonal of the object's box (00c6b4a0: 00465750 on the object's
// +0x7c / +0x88 corners), t = |L - C|^2 + 0.25 r^2 and strength = max(0, R^2 - t) / R^2 / (64 t / R^2 + 0.25), each vertex
// gets max(N . normalize(L - C), 0) * strength * colour^3 (kernel 00cf8d80; the vector is stored * 8191 in 16 bits, so the
// strength tops out at 4 as in the per-vertex kernel).
void h5_point_lights_object(vec3 center, float radius, vec3 world_normal, inout vec3 lit, inout vec3 shadowed) {
	int n = int(h5_point_light_count + 0.5);
	if (n <= 0) return;
	vec3 nn = normalize(world_normal);
	vec3 acc = vec3(0.0);
	for (int i = 0; i < n; i++) {
		vec4 pr = texelFetch(h5_point_lights, ivec2(i, 0), 0);
		vec3 d = pr.xyz - center;
		float d2 = dot(d, d), r2 = pr.w * pr.w;
		float t = d2 + 0.25 * radius * radius;
		if (t >= r2 || d2 <= 0.0) continue;
		float q = t / r2;
		float s = min((1.0 - q) / (64.0 * q + 0.25), 4.0) * max(dot(nn, d) * inversesqrt(d2), 0.0);
		acc = min(acc + min(s * texelFetch(h5_point_lights, ivec2(i, 1), 0).rgb, 1.0), 1.0);
	}
	lit = pow(min(lit * lit * lit + acc, 1.0), vec3(1.0 / 3.0));
	shadowed = pow(min(shadowed * shadowed * shadowed + acc, 1.0), vec3(1.0 / 3.0));
}

float h5_fog_factor(float view_depth, float world_height) {
	if (h5_fog_enabled < 0.5) return 1.0;
	float dd = h5_fog_params.y - h5_fog_params.x;
	float dz = h5_fog_params.w - h5_fog_params.z;
	float fd = abs(dd) > 1e-4 ? (h5_fog_params.y - view_depth) / dd : 1.0;
	float fz = abs(dz) > 1e-4 ? (h5_fog_params.w - world_height) / dz : 1.0;
	return clamp(min(fd, fz), 0.0, 1.0);
}

vec3 h5_finish(vec3 tex, vec3 vc, float fog) {
	vec3 c = clamp(h5_light_scale * tex * vc, 0.0, 1.0);
	return mix(h5_fog_color, c, fog);
}

// Bilinear sample of a fog grid at corner coordinates, indices masked like the exe's fixed-point
// sampler (FUN_00cf9420: index & (W - 2), W = nextPow2 + 1), so the neighbour texel always exists.
float h5_warfog_grid(sampler2D g, vec2 c) {
	ivec2 i = ivec2(floor(c));
	vec2 f = c - floor(c);
	ivec2 m = ivec2(h5_warfog.zw);
	ivec2 i0 = i & m;
	float a = texelFetch(g, i0, 0).r, b = texelFetch(g, i0 + ivec2(1, 0), 0).r;
	float d = texelFetch(g, i0 + ivec2(0, 1), 0).r, e = texelFetch(g, i0 + ivec2(1, 1), 0).r;
	return mix(mix(a, b, f.x), mix(d, e, f.x), f.y);
}

// Terrain height at a map position (tile units): heights holds one float per map vertex; inside a tile the height
// is that of the terrain mesh's own two triangles (AdvTerrain.BuildMesh: the quad is split along (1, 0) - (0, 1)), so
// a surface laid on the terrain neither sinks under a quad nor floats over it.
float h5_terrain_height(sampler2D heights, vec2 vertices, vec2 map) {
	vec2 g = clamp(map, vec2(0.0), vertices - 1.0);
	vec2 c = min(floor(g), max(vertices - 2.0, vec2(0.0)));
	vec2 f = g - c;
	ivec2 i = ivec2(c);
	ivec2 m = ivec2(vertices) - 1;
	float h00 = texelFetch(heights, i, 0).r;
	float h10 = texelFetch(heights, min(i + ivec2(1, 0), m), 0).r;
	float h01 = texelFetch(heights, min(i + ivec2(0, 1), m), 0).r;
	float h11 = texelFetch(heights, min(i + ivec2(1, 1), m), 0).r;
	if (f.x + f.y <= 1.0) return h00 + (h10 - h00) * f.x + (h01 - h00) * f.y;
	return h11 + (h01 - h11) * (1.0 - f.x) + (h10 - h11) * (1.0 - f.y);
}

// The adventure terrain's height under a point (009d9bf0 → 009d9df0 / 009d9f40): the record grid (half-tile records,
// the river / lake beds carved) read bilinearly at p in half-tile units, the cell = trunc(p) clamped to the last cell.
float h5_record_height(sampler2D records, vec2 size, vec2 p) {
	vec2 c = clamp(floor(max(p, vec2(0.0))), vec2(0.0), max(size - 2.0, vec2(0.0)));
	vec2 f = p - c;
	ivec2 i = ivec2(c);
	ivec2 m = ivec2(size) - 1;
	float h00 = texelFetch(records, i, 0).r;
	float h10 = texelFetch(records, min(i + ivec2(1, 0), m), 0).r;
	float h01 = texelFetch(records, min(i + ivec2(0, 1), m), 0).r;
	float h11 = texelFetch(records, min(i + ivec2(1, 1), m), 0).r;
	float top = h00 + (h10 - h00) * f.x;
	float bot = h01 + (h11 - h01) * f.x;
	return top + (bot - top) * f.y;
}

// The record grid's slope terms (r2, r3) at p, as h5_record_height (records.gb).
vec2 h5_record_slopes(sampler2D records, vec2 size, vec2 p) {
	vec2 c = clamp(floor(max(p, vec2(0.0))), vec2(0.0), max(size - 2.0, vec2(0.0)));
	vec2 f = p - c;
	ivec2 i = ivec2(c);
	ivec2 m = ivec2(size) - 1;
	vec2 h00 = texelFetch(records, i, 0).gb;
	vec2 h10 = texelFetch(records, min(i + ivec2(1, 0), m), 0).gb;
	vec2 h01 = texelFetch(records, min(i + ivec2(0, 1), m), 0).gb;
	vec2 h11 = texelFetch(records, min(i + ivec2(1, 1), m), 0).gb;
	vec2 top = h00 + (h10 - h00) * f.x;
	vec2 bot = h01 + (h11 - h01) * f.x;
	return top + (bot - top) * f.y;
}

// Fog-of-war brightness at a world position (1 = explored / no fog of war).
float h5_warfog_at(vec3 world_pos) {
	if (h5_warfog.y < 0.5) return 1.0;
	vec2 c = vec2(world_pos.x, -world_pos.z) * 0.5;   // 2 world units per tile; map +y is world -Z
	return h5_warfog_grid(h5_warfog_a, c) * h5_warfog.x + h5_warfog_grid(h5_warfog_b, c) * (1.0 - h5_warfog.x);
}

// An ALBEDO-space colour (a source_color sample) darkened by the fog of war as the exe does it, in gamma space
// (vertex colour × w on the gamma texel): for the unlit materials outside H5Lit (effect models, overlays, selection
// and route marks).
vec3 h5_war_mul(vec3 albedo_rgb, float war) {
	if (war >= 1.0 && !OUTPUT_IS_SRGB) return albedo_rgb;
	return h5_albedo(h5_gamma(albedo_rgb) * war);
}

// Vertex colour times w; fog factor 1 + max(f, 0) - w (clamped by the hardware).
vec3 h5_finish(vec3 tex, vec3 vc, float fog, float war) {
	vec3 c = clamp(h5_light_scale * tex * vc * war, 0.0, 1.0);
	return mix(h5_fog_color, c, clamp(fog + 1.0 - war, 0.0, 1.0));
}

#ifdef H5_LIGHTMAP
// A lightmapped part (H5_Game.exe): CGenericMaterial 00899720 draws a part whose draw info carries a texture at +0x18
// (the part's CLightmapTexture) with pass 102 instead of 105; 00896eb0 case 102 binds it at stage 1 and sets ps_1_1 0x11
// (00f5fcf0): saturate(4 * texture * (v1 + lightmap * c2 + c1)), alpha = texture alpha. v1 = the shadowed vertex colour
// (oD1, with the fog of war); c2 = the draw colour (c29, 1 here); c1 = -(render record +0x10..+0x18), 0 for the scene
// pass (record ctor 00464eb0, filled by 008ec280, which leaves it). Distance fog after, as for every part.
vec3 h5_finish_lightmap(vec3 tex, vec3 shadow_c, float fog, float war, vec3 lm) {
	vec3 c = clamp(h5_light_scale * tex * (shadow_c * war + lm), 0.0, 1.0);
	return mix(h5_fog_color, c, clamp(fog + 1.0 - war, 0.0, 1.0));
}
#endif
