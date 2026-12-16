# Effects (`Effects/**`, `bin/effects/<uid>`, `bin/Lights/<uid>`, shots, spell visuals)

Decoder: `src/H5.Assets/Effects/` (`ParticleBake`, `ParticleSampler`, `ParticleSystem`, `EffectLoader`).
Runtime: `game/src/Effects/` (`EffectPlayer`, `ProjectilePlayer`, `SpellVisualPlayer`, dev viewer `--view-effect=`).
Exe addresses refer to `H5_Game.exe` (TotE 3.1, GOG); found with Ghidra 12.1 headless (`tools/fxre/`).

## XDB objects

| type | role |
|---|---|
| `Effect` | `Instances` (ParticleInstance), `Models` (ModelInstance), `Lights` (LightInstance), `Duration`, `WindAffected/WindPower` |
| `ParticleInstance` | `Particle` href, `Position`, `Rotation` (quat), `Scale`, `Speed`, `Offset`, `EndCycle`, `CycleCount`, `Pivot`, `Textures` (16 slots, empty slots kept), `Light` (L_NORMAL/L_LIT), `IsCrown`, `Static`, `DoesCastShadow`, `GlueToBone`, `GlueToNamedBone`, `LeaveParticlesWhereStarted`, `Priority` (reader 0x00c79330) |
| `Particle` | `SrcName`, `WrapSize` (vec2), `Bound`, `PerParticleFog`, `uid` → `bin/effects/<uid>` (reader 0x00c78ed0) |
| `ModelInstance` | `Model`, `SkelAnim` (BasicSkelAnim), transform, `Scale`, `Offset`, `CycleLength`, `CycleCount`, `GlueToBone` (0x00c797e0) |
| `LightInstance` | `Light` → `AnimLight` (`SelectNode`, `uid` → `bin/Lights/<uid>`), transform, `Scale`, `Speed`, `Offset`, `EndCycle`, `CycleCount` (0x00c790b0) |
| `Shot` | `StartEffect`, `RotateStartEffectToTarget`, `MissileShot` {Model, Effect, Speed, Height, ForwardOffset, StartZOffset, RightOffset}, `LineShot` {Effects, SkipSegmentsNumber, SegmentLength, StepDelay, EffectLifeTime}, `StrikeDelay` (ms, clamped ≥ 0), `DelayBetweenChains`, `StrikeVisualEffect` (readers 0x00932bd0, 0x00931630) |
| `SpellVisual` | `Effect`, `SoundEffect`, `Decal`, `HitDelay` (s), `ParticleDuration` |

Spells list their visuals in `<visuals>` (e.g. Armageddon has the cast visual and a hit visual).
Relative hrefs inside a separately stored ParticleInstance/ModelInstance resolve against *that* file.
Of 4262 particle instances in stock effects, 4247 resolve to a bake; 4 are empty in the data
(`<Particle/>`) and 11 reference bakes that were never shipped — both invisible in the original too.

## `bin/effects/<uid>` — baked particle tracks (1924 files, 100 % decoded)

A memory image fixed up in place by `CParticlesLoader` (0x00b67f60). Little-endian.

```
+0  u32  imageSize       file length − 4 (0 in the single all-zero stock file → empty)
+4  f32  length          seconds
+8  f32  fps             30 in 1889 files (also 24, 25, 15)
+12 u32  particleCount
+16 particle records, 34 bytes each:
      +0  i16 birthFrame   particle visible while birth ≤ frame < death
      +2  i16 deathFrame
      +4  5 × { u16 keyCount; u32 offset }   offsets relative to file+4 (the image start)
          track 0 position  key = { i16 frame; f32 x, y, z }  (14 B)
          track 1 rotation  key = { i16 frame; f32 angle }    (6 B, radians)
          track 2 size      key = { i16 frame; f32 w, h }     (10 B)
          track 3 colour    key = { i16 frame; u32 D3DCOLOR } (6 B, 0xAARRGGBB)
          track 4 texture   key = { i16 frame; i16 slot }     (4 B, index into the 16 slots)
key data follows the records contiguously, in track order per particle.
```

### Sampling (0x00bf5fc0 / 60e0 / 61d0 / 5e30 / 5f30)
* One key → constant. Otherwise binary search over keys `[0, count−1]` for the last key with
  `frame ≤ (short)round_even(t − 0.5)`; `hi` is the search's upper bound. The search never selects
  the last key as `lo` (with two keys `lo` is always 0) — the texture track therefore never shows its
  final key; kept on purpose.
* Blend factor `(t − k_lo) / (k_hi − k_lo)` clamped to [0, 1]; position/rotation/size lerp.
* Texture index: stepped (`key[lo]`).
* Colour (MMX, 0x00b67db0): channels expand as `(c·0x101) >> 2`, multiply (`pmulhw`) by
  `round(w·16384)` where the two weights are `intensity·(1−f)` and `intensity·f`, sum, `>> 4`
  (unsigned), clamp to 255. `intensity` = lighting × fade.

### Cycle scheduling (CParticleAnimator, 0x00b10030)
`t = (elapsed − Offset)·Speed` (0x00b0fea0). `t < 0` → nothing, not finished.
* `EndCycle = 0`: `CycleCount = 0` → frame 0 forever; else one cycle of age `t` while `t < length`.
* `EndCycle > 0`: `n = round_even(t / EndCycle) + 1`, capped by CycleCount (0 = no cap; a runtime
  override exists, default −1); ages start at `t − (n−1)·EndCycle` and step by `EndCycle` while
  `age < length`; the first (smallest age) is the newest cycle. Finished once
  `(cap−1)·EndCycle + length ≤ t`.
* Each cycle shows bake frame `age·fps`. Data: (EndCycle, CycleCount) is (0,1) 410×, (3,0) 299×, …

### Quad generation (CStandardParticleEffect, 0x00bf4e80)
For every cycle and particle: skip unless `birth ≤ frame < death`; older cycles skip particles born
at or after `EndCycle·fps`; a stopped effect's newest cycle skips particles born after the stop frame.
Position is sampled, optionally wrapped by `WrapSize` around the camera, transformed by the
instance matrix. Colour sampled with intensity; quads with `(colour & 0xF8F8F8F8) == 0` are skipped;
texture slot must be < slot count. Then, with `sw, sh = size · Scale · 0.5` and rotation `r`:

```
(s, c) = lerp in a 512-entry table sin(i·2π/512): idx = round_even(r·512/2π − 0.5),
         sin = T[idx & 511], cos = T[(idx & 511) + 128]       (table built at 0x00bf4780)
pivot  = (−sw·Pivot.x, −sh·Pivot.y) rotated by r
U = (c, s)·sw,  V = (−s, c)·sh          in camera right/up
corners: 0 = P−U−V, 1 = P+U−V, 2 = P+U+V, 3 = P−U+V   (P = rotated pivot)
depth jitter per corner along the view axis: (|sw|+|sh|)·J[u], J = {0.02,−0.05,0.07,−0.12,0,0.03,0.08,−0.04}
  (0x00f78bd4), u = (i² + cycleIndex) & 7, stepping by (i|1) & 7 per corner
sort key = 0.01·Priority + view depth
```
Output (0x00881b40 shader path / 0x00881d70 fixed-function): corner k gets slot UV corner k
(atlas rect of the slot, UVs as i16 / 2048); colour is the vertex colour.

### Textures and blending
All of an instance's slot textures are packed into one atlas (`CParticleTexture`) and drawn in one
depth-sorted batch. Exported texture data decides the look under a single premultiplied blend
(`dst = src + dst·(1 − src.a)`): the particle pass 0x0087e7e0 selects blend mode 8 (0x009ae9c0), which the state
switch 0x009ad560 (jump table 0x009ad79c, case 8 → 0x009ad698) sets as ALPHABLENDENABLE, SRCBLEND = ONE (2),
DESTBLEND = INVSRCALPHA (6); its pass type 2 uses mode 6 (SRCBLEND = ZERO, DESTBLEND = ONE).
The source is premultiplied by the vertex colour's own alpha, so the colour keys are straight-alpha:
* Shader path (draw set-up 0x009b1190 via `PTR 0x00e4d518`, vertices by 0x00881b40, 32 B: pos, packed
  normal, i16 uv (×c6.x = 1/2048), i16 light-texel uv, D3DCOLOR colour, 0): vs 0x29 (bytecode 0x00f56840)
  `oD0.xyz = colour.xyz · colour.w`, `oD0.w = colour.w`, `oD1 = fog`; ps 0x2a (0x00f63210)
  `r0 = t0 · v0` (rgb and a), `r0.rgb = 4 · r0.rgb · t1` (stage 1: a per-particle light texel), then
  `lerp(v1.a, r0, v1.rgb · r0.a)` (fog towards v1 in premultiplied form). With global 0x00f47b84 set,
  ps 0x2b (0x00f633f8): `r0 = t0 · v0 · v1.a`.
* Fixed-function path (0x009b1130 via `PTR 0x00e4d510`: ps 0x29 0x00f63080 `rgb = 4 · t0 · v0`,
  `a = t0.a · v0.a`, no vertex shader; vertices by 0x00881d70): the CPU does the same premultiply in MMX —
  per channel `((c·256+255)>>1 · (k·256+255)>>1) >> 16`, × `((a>>1)·256+255) >> 16` on r, g, b
  (alpha lane × 0x7fff), `>> 5`, saturate — c = the colour key, k = the instance colour +0xa0.
* Which path draws: the pass struct's byte +0 (0x0087e220: set = fixed-function). The scene frame CGScene vf 0x54
  (0x00a91900, vtable 0x00e72044) switches on its render mode (jump table 0x00a925c0): mode 1 = the full scene
  0x00c465c0 (lights, shadows, reflections 0x00c45680), whose pass byte is its static pass struct's +0xbc
  (0x010d8800 / 0x010d8738, constructed 0 by 0x00c46900 and cleared before every frame; nothing sets it) → the
  shader path; mode 0 = 0x00cad6f0, which builds its pass struct with byte 1 (0x00cad660(1, …)) → fixed-function
  (which screens use mode 0 not traced); mode 2 (the combat frame per docs/rules/audit/combat_sweep_19.md) calls
  0087ed90 itself with a pass struct whose byte +0 is the low byte of the frame's 4th argument's first dword
  (also kept at CGScene +0x120, a 16-bit field cleared by the ctor; its value per caller is not traced). On the shader path 0x00f47b84 is a constant 1 (static data, only read:
  0x009b11b5, 0x00c45343, 0x00c455a0), so ps 0x2b always runs there; ps 0x2a and its stage-1 texel are unused,
  and 0x009b1190 sets D3DRS_ALPHAREF (0x18) = 0x00ffcb08 instead.
* Checked again from the bytecode (its embedded D3DX assembly listing agrees): vs 0x29 reads the colour as
  `dcl_tangent0 v4`, the vertex declaration 0x00f47a90 gives tangent0 = offset 0x18, type D3DCOLOR (so 0..1 RGBA, no
  ×2 / ×4); `mul oD0.xyz, v4.xyz, v4.w`, `mov oD0.w, v4`; fog `r0 = max(min(clip.w · c19.x + c19.y, v0.z · c19.z +
  c19.w), c0.x)`, `oD1.w = r0`, `oFog = c1.x + r0 − v4.w`, `oD1.xyz = (c1.x + r0 − v4.w) · c20`. c0 = 0, c1 = 1
  (FUN_009b01f0, set once with c2 = (0.5, 1, 2, 4), c6 = (1/2048, …)); c19 / c20 = the distance / height fog terms
  and the fog colour (FUN_009add40, from the scene's fog block whenever it changes). oFog and oD1.rgb are unused on
  this path: 0087e220 sets fog mode 0 (FUN_009aeb60(0) → 009ade70: D3DRS_FOGENABLE = 0) before the shader path's
  set-up, and ps 0x2b reads only v1.a. The CPU colour is the colour key × instance intensity (0x00b67db0, no scale).
* Render mode (the 5th argument of vf 0x54, from its only caller FUN_00b73ec0, whose callers 0x00b7468f / 0x00b74a90
  pick it): 0 when FUN_009acfc0 (byte 0x0100296f) is set — FUN_00a40ff0 sets it when `gfx_tnl_mode` is 1 or the device
  reports no vertex / pixel shader version (0x010025c4 / 0x010025cc; also the device-failure path 0x00a410c0); the
  profiles have no `gfx_tnl_mode`, so it is 0 on shader hardware. Otherwise by the view's type [+0x8c] (jump tables
  0x00b7471c / 0x00b74b8c): 0 → mode 2, 1 → 3, 2 → 1, 3 → 4, other → 1. Modes 3 / 4 draw no particles. In mode 2 the
  pass struct's +0 dword is the first dword of FUN_00b73ec0's 4th argument (0x00a91bde), which is 0 or the
  `[+0x14]` resource pointer of `[[[view+0x14]+0x24]+0x18]` (0x00b73f97). The view type: the two callers are vf 0x50
  (0x00b74540) and vf 0xd0 (0x00b74730) of the scene-view class (vtable 0x00e809bc, ctor 0x00b789c0), whose ctor sets
  [+0x8c] from the static dword 0x00f75ce4 = 2 (only read there, 0x00b78b3b); the only other writers are the setter vf
  0xb4 (0x00b73400), called only by 0x00b72760 (type + 1 mod 4) behind the debug console command `toggle_rp` (handler
  0x00669ef0, registered at 0x0066eacc), and the copy 0x00b803d0 (from another view). So every screen (town, main
  menu, adventure map, combat) draws with view type 2 → render mode 1, the full-scene shader path; mode 2 and its flag
  dword, and so the fixed-function form with the instance colour k, are reached only through `toggle_rp` or mode 0.
* So the main scene draws `src.rgb = t.rgb · c.rgb · c.a · f`, `src.a = t.a · c.a · f` (f = vs 0x29 fog
  visibility, oD1.w, clamped to [0, 1]), blended ONE / INVSRCALPHA in gamma space on the 8-bit target. No light
  term. The fixed-function path (mode 0) gives `min(1, 4 · t.rgb · c.rgb · k.rgb · c.a)`, `t.a · c.a · k.a`,
  k = the instance colour (sink +0xa0 = renderer +0xe0 = arg 5 of renderer vf 0x34 (0x008822d0 → 0x00882020),
  passed by 0x0087f070 from pass +0x118 = +0x144 (lit, 0x0087f120 arg 2) / +0x148, set by the ctor 0x0087fad0
  from the scene light object `[[CGScene+0x78]+0x2c]` / `+0x28` (call sites 0x00a8de80, 0x00a91af9,
  0x00a91b3b; 0x00a8cc94 passes 0, 0)).
  H5Reborn draws the main-scene form, with f: `EffectAssets.ParticleShader` in the Compatibility renderer (which blends
  gamma values on its 8-bit target), `ParticleGammaPass` in Forward+ (after the transparent pass, into an 8-bit gamma
  copy of the frame; docs/rules/ADVENTURE_RENDER.md "Renderer colour spaces").
* `CONVERT_TRANSPARENT` — RGB premultiplied by alpha (RGB ≤ A in every pixel).
* `CONVERT_TRANSPARENT_ADD` — alpha = 0 everywhere, so the colour adds.
* `CONVERT_ORDINARY` — straight alpha (colour where A = 0). The conversion is done at export (the
  CONVERT_TRANSPARENT DDS files are already premultiplied); the runtime reads `ConversionType` into the Texture
  description +0x50 (reader 0x00c7a680) and no consumer of it was found, so the particle pass samples the DDS as
  stored and straight-alpha texels add their colour where A is low. The particle atlas keeps the texels as
  stored; H5Reborn still premultiplies them on load for the effect models (`LoadPremultipliedTexture`).

## `bin/Lights/<uid>` — animated lights (98 files, 100 % decoded)
Nival chunk stream; chunk 1 = { 1: f32 fps, 2: i32 type (0), 3: f32 length (s),
4: vector{ i16 frame; vec3 } (14 B) position, 5: vector{ i16 frame; vec3 } RGB colour,
6: vector{ i16 frame; f32 } }. Interpretation of 4 and 6 is inferred, not traced in the exe:
track 6 ranges 5…300 (median peak 43) and behaves like intensity in percent; positions look like
Maya Y-up (Armageddon's light descends from 15 to 4 in the middle component).

## Shots (projectiles) — partly inferred
`Speed` ranges 0.01–0.1 and `Height` 0–0.3 (arrows 0.03/0.03, axes 0.03/0.1, catapult 0.03/0.2,
Scatter Shot 0.015/0.3, beams 0). H5Reborn flies missiles for `distance / (Speed·1000)` seconds on a
parabola with apex `Height·distance`, starting at the shooter + ForwardOffset/StartZOffset/RightOffset.
The runtime routine wasn't located (`CCombatEventMissileMove` only carries event data; functions
reading the MissileShot fields were not identified). Line shots place their effects every
`SegmentLength` along the path after `SkipSegmentsNumber` segments, `StepDelay` ms apart, each living
`EffectLifeTime` ms. The exe also has `CCombatEventFlyingText/FlyingNumber`: floating combat text
exists in the original.

## Open items
* `AM_TRANSPARENT` effect-model blend not traced in the exe (render states are set through engine
  wrappers; no shader files); premultiplied/straight-alpha as above is assumed.
* `CONVERT_ORDINARY` premultiply on load for the effect models is H5Reborn's (see above; the model blend
  itself is not traced).
* Particles: the fog visibility f is ported with the scene fog's h5_fog_factor (per vertex, as oD1.w); for a light
  record without DistanceFog / HeightFog the exe's c19 values are not traced (H5Reborn uses f = 1). The fixed-function
  form (render mode 0, and mode 2 when its argument's flag byte is set; × 4 · instance colour k) is not ported: no
  screen uses it on shader hardware (view type 2 everywhere, see above; mode 0 needs `gfx_tnl_mode` 1 or a device
  without shaders, mode 2 the debug command `toggle_rp`).
* `L_LIT` particle lighting, `IsCrown`, `GlueToBone`, wind, decals (`SpellVisual.Decal`) not implemented.
* Whether instance `Scale` affects bake positions: the exe passes Scale as the size factor; the data
  (creature hit bakes ~2.7 units authored at Scale 0.5–0.7) indicates positions scale too, which
  H5Reborn does.
* Armageddon's late phase (≈7 s) shows a large white faceted model; likely a missing fade on that
  effect model.
