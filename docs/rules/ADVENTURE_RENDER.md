# Adventure map rendering: held props, fog of war, distance fog

This ledger covers two beta reports: props held by heroes and troops glitched while moving, and the
adventure fog "doesn't work very well". Every row is checked against H5_Game.exe (stock 3.1, Ghidra
projects `tools/ghidra-projects/advrender` and `advfog`) or the game data.

## Locomotion and held props

Move clips carry their forward travel inside the skeleton. Weapons, shields, banners, reins and
mounted riders are root-level bones that travel exactly as far as the body. `h5tool gr2-drift --all`
finds 68 of 91 adventure move clips with several such bones; in model space they all travel the same
distance (`h5tool gr2-drift <Character>`). The old build-time extraction removed the drift from the
best-matching body bone only. Every other travelling bone ran ahead during the cycle and snapped back
at the loop: the horse left the rider, the staff, shield and reins behind (`h5tool gr2-drift
<Character> --strip out.png [--old]` renders it).

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| Granny root motion | `GrannySetTrackGroupAccumulation(control, 0, 0)` at 0089313f (FUN_00892fc0); RootMotion null, LoopTranslation 0 in the data | No accumulation or extraction; the clip is sampled as authored (FUN_00893720 → GrannySampleModelAnimations) | Clips are sampled as authored | MATCH |
| Playing the move cycle in place | travel of all bones identical in model space (gr2-drift) | Whole model moves together with its props | `CharacterBuilder.AddInPlaceTrack` shifts the whole `Skeleton3D` back by the clip's linear model-space travel (`GrannyPose.LocomotionTravel`). Every clip carries the track (zero when in place), so cross-fades blend it. Same code for combat. Regression: `H5.Granny.Tests/LocomotionTests` | FIXED |
| How the exe keeps the walker on its path | — | Where the exe compensates the authored travel (object position vs. clip time) was not traced; per-bone overrides FUN_00893da0/FUN_00891cf0 are an external bone-keyframe API, not root motion | Linear removal of the travel (body motion within the cycle kept) | GAP (mechanism not traced; result consistent with the body) |
| Rigid (unskinned) mesh parts | geometry field 12 (`gr2-skin-check`: 3 rigid parts in 494 models) | Attached to a bone | Drawn unskinned | GAP (3 parts, not props of heroes/troops checked) |

## Fog of war (shroud)

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| Kind of effect | vs_1_1 terrain/model shaders (VS table 00f715b0): `r.w = v4.w*c30.y + v5.w*c30.x`, `oD0 = v4.rgb*w*c29`, `oFog = 1 + max(f,0) - w`; c30 set in FUN_00896430 | Per-vertex darkening of every lit mesh: colour × w, fog factor clamp(f + 1 − w), so unexplored ground is pure black with no distance fog. No texture, clouds or overlay; the `WarFogParams` shaders (VS 1/2) are stubs | `H5Lit.gdshaderinc` `h5_warfog_at` / `h5_finish(…, war)` in H5Lit, AdvTerrain, the sea and water and M_CLOUDS_H5 materials. The full-screen depth overlay (`AdvShroud.gdshader`) was removed | FIXED |
| Grid | FUN_005b0f80 | (nextPow2(w)+1) × (nextPow2(h)+1) bytes, one per tile corner (world 2x, 2y). 255 only if all 4 surrounding tiles are explored, row/column 0 and beyond the map are 0. Two 5-tap /5 blur passes, ping-pong FUN_005b0ea0 (dis 005b10ae/005b10bb). Edge profile 10, 71, 183, 244, 255; an isolated explored tile stays black | `H5.Adventure.Map.WarFogGrid` (tests `WarFogGridTests`) | FIXED (was 1 texel per tile centre, bilinear, no blur, too bright and sharp) |
| Sampling | FUN_00cf9420 / FUN_00cf8b40, scale 0.5 texel per world unit (FUN_00cf9220) | Bilinear, 14-bit fixed point, texel index masked with W − 2 | Bilinear in float with the same index mask (`texelFetch`) | MATCH (fixed-point truncation not reproduced) |
| Change animation | FUN_005b1260, t = clamp(elapsed_ms × 0.001, 0, 1) (DAT_00e155ac) | On an explored-array change: old grid → B, new grid → A, w = A·t + B·(1 − t), linear over 1000 ms. Changes during a fade wait for it to end. A floor switch snaps (A = B = new) | `AdvWorld._Process`: polls the human player's explored bits each frame, same crossfade and snap | FIXED (was instant) |
| Objects and transparent geometry | FUN_00cf9a80 from the CTransparentRenderer slot 0087e370 | Same value applied to transparent objects and particles | All H5Lit materials (opaque, alpha, additive, self-illuminated), M_CLOUDS_H5 (sunbeam cards, lava), water, sea and sky dome sampled per vertex | FIXED. Particles (`game/src/Effects`) not darkened: GAP |
| Hiding objects in the fog | per-vertex fog fills FUN_00cfa830 (from FUN_00cf9be0 / FUN_00cf9fe0) and FUN_00cf9a80 (CTransparentRenderer): no test on the explored value, only the fog-off case (context +0x3c < 2) writes a constant 0xff | The renderer draws unexplored scenery (black, with depth) and does not cull it. A game-logic hide of objects or enemy heroes (NWorld CVisibilityPool / CTimedVisibility) was not traced | Unchanged: every object is drawn and darkened | GAP (narrowed: renderer side traced) |
| Sunbeam cards (M_CLOUDS_H5, e.g. Rays_01 on A2M1 next to the starting town) | effect id 4 (FUN_00c76410), FUN_00898e10 case 4 → FUN_0089b9a0 (vtable 00e4ec6c). Constants FUN_00897c30: ps_1_1 00f71e14 = `tex t0; mul r0, t0, c0; mul r0.xyz, r0, v0`, vs_1_1 table 00f719e8 (id 0x30): `oD0 = v4.w*c30.y + v5.w*c30.x` (w), `oFog = max(min(depth*c19.x+c19.y, z*c19.z+c19.w), 0)`. Queue FUN_0089a790: flags (0x80 or 0x140, +cull) \| 0x10. Executor FUN_009b9050: flags & 0x38 = 0x10 → depth mode 4, FUN_009adae0: ZENABLE 1, ZWRITEENABLE 0, ZFUNC LESSEQUAL; flags & 0x1c0 = 0x80 → blend 5 (FUN_009ad560: BLENDOP ADD, SRCALPHA, ONE), 0x140 → blend 4 (SRCALPHA, INVSRCALPHA) | Colour × per-vertex w (rgb only), depth-tested against the scene without writing depth: nearer scenery, explored or not, covers the beams | `ModelBuilder.CloudsMaterial`: ALBEDO × war per vertex, blend_add (AddPlaced) / blend_mix, depth_draw_never with the depth test on. Captures: the card vertices on A2M1 all sample explored corners (w = 1) | MATCH |
| Beta report: outlines of unexplored scenery visible through the beams above the castle | lit-model VS (table 00f715b0): colour × w, `oFog = 1 + max(f,0) − w`; opaque flags 0 / 0x200 → depth mode 1 (ZENABLE, ZWRITE, LESSEQUAL); beams as in the row above | Unexplored trees, towers and cliffs in front of a beam are drawn black and keep their depth, so they cut black shapes out of the beam; the same happens against the sky dome. This is the original behaviour, not a missing cull | Same (reproduced with `--adventure=A2M1 --adventure-look=10,16 --adventure-zoom=70 --adventure-pitch=-30 --adventure-yaw=16`, also at pitch −22° with the extended camera). Without the cards (debug run) the unexplored area is uniformly black | MATCH (no change) |
| Blend space of transparent layers | D3D9 fixed-function blending on the 8-bit target, ps_1_1 00f71e14 output t·c0·v0 (v0 = w) in gamma space, blend states FUN_009ad560 (additive SRCALPHA, ONE / mix SRCALPHA, INVSRCALPHA) | Additive card: dst + t·w·α in gamma space, the same few levels over black and over lit ground (about +25 levels over black from the texels) | M_CLOUDS_H5 transparent cards (`ModelBuilder.CloudsMaterial`) are unshaded, read the opaque scene (screen texture) and write the linear value whose Godot blend equals the gamma-space result (additive: lin(dst_g + t·w·α) − lin(dst); mix: solved for lerp(dst_g, t·w, α)); raw gamma texels. User report 13 (A2M1 `--target=stock --adventure-look=10,16 --adventure-zoom=70 --adventure-pitch=-30 --adventure-yaw=16`): the beam curtain over the unexplored black went from 48–64 to 22–31 sRGB levels, so the black scenery cut out of it is ~2× less visible; over lit ground unchanged in kind | FIXED (exact against opaque backgrounds; overlapping cards still add in linear space; c0 taken as 1, not traced) |
| Distance fog on M_CLOUDS_H5 | VS 0x30 writes oFog (distance and height fog, no fog-of-war term); Rays materials have AffectedByFog true | Traced: the effect (ctor 0089b9a0 from 00898e10 case 4) keeps two bytes of the material description: +0x1c ← desc +0x5f, +0x1d ← desc +0x60. The queue 0089a790 picks flags 0x80 (+0x1d set: additive) or 0x140 (alpha), plus 0x400 / 0x200 when +0x1c is set; the executor 009b9050 maps flags & 0x600 to the fog mode of 009aeb60 → 009ade70: 0 → FOGENABLE 0; 0x400 (additive) → FOGENABLE 1 with FOGCOLOR 0 (the beam fades to nothing); 0x200 (alpha) → FOGENABLE 1 with the scene fog colour (DAT_00ffbec4). Not traced: which xdb field fills desc +0x5f (AffectedByFog is the likely one, UNVERIFIED) | CloudsMaterial applies no distance fog | GAP (the field behind desc +0x5f) |
| Outside the map | grid texels 0 | Black (lit geometry) | Black through the grid; the sky dome is not darkened (see "Beyond the map edge, sky dome") | MATCH |
| Underground | per-floor `CWarFogArray` (FUN_004fb7d0, FUN_004ffd30) | Separate array per floor, same pipeline | Per-floor explored bits; a floor switch snaps | MATCH |
| Config | data.pak / a2p1-data.pak | No xdb parameters; 1000 ms, scale 0.5, 2 blur passes and the 4-corner rule are hard-coded | Constants as in the exe | MATCH |
| Puzzle map | — | Separate view | `PuzzleMapScreen` sets `AdvWorld.SuppressWarFog` | MATCH (kept behaviour) |

## Beyond the map edge, sky dome

Beta report: the map looked like a square floating inside a lit sphere. Our dome was a fixed model at the map centre, so
the camera (especially with Extended map zoom, distance 160) left it and saw its outside. Code: `AdvWorld.BuildSkyDome`,
`FollowCameraWithSkyDome`. Captures: A2M1 corner at zoom 70 and 160 (`--adventure-look=2,2 --adventure-zoom=160`).

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| Creation | scene light setup FUN_00b77910 → CSkyDome ctor FUN_00b24d50 | the light's SkyDome model, identity transform, no scale | same model | MATCH |
| Position | each scene render FUN_00b74540 calls the dome's SetPosition (vtable +0x1c, FUN_00b24720) with the camera eye (FUN_00b790e0) | translation (eye.x, eye.y, 0): centred under the camera on the ground plane | same every frame | FIXED (was fixed at the map centre) |
| Material | M_SIMPLE_SKY / M_VIRTUAL_SKY (FUN_00898e10 cases 7 and 9, FUN_0089ba60): vs_1_1 00f4c3e8 scales clip x/y by FloatParam (c30/c31 from FUN_00896c00; 1 when ≤ 1.19e-7), ps_1_1 00f61940 outputs the texture | unlit, no distance fog, no fog of war, back faces culled (Is2Sided false in all stock sky materials) | `SkyDomeShader` (unshaded, the clip scale, cull back); other effects in a dome keep the model material | FIXED (was a two-sided H5Lit material darkened by the fog of war) |
| Draw order | own render pass FUN_008984d0 (pass 100/3; scene models pass 2), no depth write | behind the whole scene | on the far plane, no depth write | FIXED |
| Geometry past the terrain edge | — | no border or skirt mesh found; off-map ground is black through the fog-of-war grid (row/column 0 and beyond = 0) | same | MATCH / UNVERIFIED (no border object searched for beyond the renderer paths above) |

## Distance fog

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| Formula | FUN_009add40: c19 = (−1/(Max−Min), Max/(Max−Min), −1/(MaxZ−MinZ), MaxZ/(MaxZ−MinZ)); FOGTABLEMODE/FOGVERTEXMODE NONE | Per-vertex `f = max(min(depth·c19.x + c19.y, z·c19.z + c19.w), 0)` from the light's DistanceFog record (e.g. AdvMap: MinDist 70, MaxDist 100) | `H5Lighting.ReadFog` + `h5_fog_factor` | MATCH |
| AmbientLight FogColor / FogStartDistance / FogDistance | +0xc8/+0xd4/+0xd8 referenced only by the serializer FUN_00c78010 (0xc783ea, 0xc78426, 0xc78464) | No renderer consumer found | Removed the Godot `Environment` exponential fog that was built from them. It fired for e.g. Night.xdb, Sand_Bright_day.xdb and A2C1M1 (start 10), on top of the H5Lit fog | FIXED |
| Fog vs camera zoom | FUN_009add40 | Linear in view depth; nothing zoom-specific | Removed `OnCameraDistance` thinning of the Godot fog (it was invented). The extended-zoom shadow range is kept | FIXED |

## Shader globals ownership (fog of war vs overlay scenes)

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| Fog of war under a dialog scene / hero screen stand | Fog darkening is the adventure renderer's own vertex pass (FUN_00896430, see Fog of war); a dialog scene or the hero screen is a separate scene with its own light | Dialog actors and set lit by the scene's light, no fog of war | Was: AdvWorld stays visible under `DialogLayer` and re-published the map-space grid every frame, so H5Lit models in the dialog set (A1SM1 opening, any campaign scene started from the map, stock or 5.5) sampled unexplored texels → black silhouettes; the hero screen stand likewise. Now `H5Lighting.Apply(…, owner)` records the scene that owns the globals; AdvWorld skips the fog while another visible owner exists and re-applies its floor light + fog once that owner is gone (also after the town and battles, which used to leave their light on the map) | FIXED |
| Small hero face (town hero bar, building screens) | FaceTextureSmall (+0x134) is only named by the serializers FUN_00a02450 / FUN_00a0c3b0; no reader with its own fallback found (scan of all 350 functions using disp 0x134) | Faces shown for heroes whose shared xdb has an empty FaceTextureSmall (27/119 stock, e.g. Brand, Shadwyn; MMH 5.5 GodricMP) | `CombatIcons.Hero(small)` falls back to FaceTexture when FaceTextureSmall is empty (as AdvHud already did) | FIXED (exact exe selector not traced) |

## Terrain objects (CragTerrain surfaces)

| Item | Evidence | Original | Ours | Status |
|---|---|---|---|---|
| CragTerrain copy under terrain-object overlays (lava crags, craters, hell pikes, lava cracks, mountains…: 226 AdvMapStatic plus some buildings, mines and tents in 5.5 data) | `/_(Material)/dev/Test/Malkovsky/CragTerrain` is hard-coded in 009d9010 (holder, vtable 00e662e0, material at +0x10), created by the world ctor 00b1bfb0 and passed to the terrain object (ctor 00a43150, +0x18). Traced on: the patch rebuild 00a42d20 reads +0x18 and passes it (stack arg 6) to the 8×8-tile patch builder 00b6df40, which hands it to every terrain-patch render piece it creates (009d9270 → ctor 009db180, vtable 00e66398, stored at +0x4c with its +8 reference count). The generic model-material path (00b83410 → 00b83010 → 00898e10) has no case for it | The material belongs to the terrain patches, so a model surface carrying it shows the terrain under it, not its own SubTerrain texture | Was: drawn as a plain opaque model (stretched brown rectangles with hard edges round every overlay). Now `AdvWorld` moves those surfaces (tagged by `ModelBuilder.CragTerrainMeta`) to their own instances drawn with the floor terrain's material looked up by world position (`AdvTerrain.WorldMapped`: layers, weights, vertex normals, fog of war), without shadows: statics as a second MultiMesh per model and floor, other static objects as a child mesh, animated objects by per-instance surface override (these still cast the surface's shadow). Captures: A2M1 (118,128) MMH55 and (118,122) zoom 40 stock, before / after | FIXED (GAP: the renderer pass that reads the patch pieces' +0x4c holder was not found, so "drawn as the terrain under it" is inferred from that ownership chain and the material's name) |

## Captures

Off-screen captures used for this ledger: A2M1 start at the default zoom and at zoom 60, before and
after (`--adventure=A2M1 --adventure-zoom=60 --adventure-shots=…`). At zoom 60 the map's sunbeam cards
(M_CLOUDS_H5, additive) standing in explored land are now visible above it. The old overlay used to
black out every pixel whose depth fell outside the explored area.

Sunbeam report (fogbeam): A2M1 `--adventure-look=10,16 --adventure-zoom=70 --adventure-pitch=-30 --adventure-yaw=16`
(stock pitch limit), with and without `--adventure-reveal`, and the same with the extended camera at
pitch −22° and yaws 16/106/196/286 (`--adventure-pitch` and `--adventure-close-boxes` are dev flags
added for these captures). A debug build that hid the M_CLOUDS_H5 surfaces showed the unexplored
area uniformly black; one that drew the per-vertex war value showed w = 1 on every card vertex.
