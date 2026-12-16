# Dialog scenes — `DialogScenes/**/DialogScene.xdb`

Map scripts call `StartDialogScene("/DialogScenes/A2C1/M1/S1/DialogScene.xdb#xpointer(/DialogScene)", callback, saveName)`.
The exe (`005de0d0`) looks the scene up and reports `Dialog "%s" is not exists` when it is missing
(the stock scripts reference one such scene, `DialogScenes/A2C3/M2/S2`, which was never shipped);
the callback still runs. UIGameRoot binds `N_DIALOG_SCENE_SCREEN_ID` to `UI/DialogueScreen` (speaker name
`HeroName`, line `HeroText`, `SkipScene` button sending `skip_scene`). 35 stock scenes are used by the
shipped scripts (A2C0–A2C3, A2Single); `Presentation`, `For_KRI`, `FX_Test`, `Res` and the `A2PWL` stub
point at unshipped test maps.

Loader: `src/H5.Assets/Scenes/DialogSceneData.cs` (`DialogSceneLoader`). Player: `game/src/Cinematics/DialogScenePlayer.cs`.

## Scene file

| Field | Meaning |
|---|---|
| `Map` | An `AdvMapDesc` (`Maps/SmallSpecialArenas/…/map.xdb` + `GroundTerrain.bin`) used as the 3D set. |
| `SoundSet`, `Music`, `MusicVolume` | Ambient set; `Sounds/_(Music)` descriptor (Ogg file relative to `bin/`). |
| `CustomSceneAmbientLight` | `Lights/_(AmbientLight)` replacing the map's light. |
| `sentences/Item` | The lines, in order (below). |
| `objects/Item` | Actors present from the start: `#xpointer(id(item_…)/AdvMapHero|AdvMapMonster)` references to actors declared inline anywhere in the file, or inline `AdvMapMonster`s. |
| `CameraShiftZ` | Subtracted from every dialog camera anchor's height (0.1 in all stock scenes; `0076c879`, the player's init flag +0xb4 is always 0: `0076a0a0` ← `007655a8`). |
| `Anim3DSoundVolume` | Volume of animation sounds. |

Actors: `AdvMapHero` (`Shared` → `AdvMapHeroShared`; dialog scenes use its `HeroCharacterArena`, which has
the speech gestures `spneutral`, `sporator`, `speech_knee`…; the hero's name is the shared descriptor's
`Editable/NameFileRef`) and `AdvMapMonster` (`Shared` → `AdvMapMonsterShared`, `Creature` → creature
character with its arena anim set). `Pos` is in tiles (heroes may be fractional), `Rot` radians about +Z;
like other map objects the origin is the centre of tile `floor(Pos)`.

### MMH 5.5: the Heroes V and Hammers of Fate scenes

MMH 5.5 (`UserMODs/MMH55-Cam-*.h5u`) adds the scenes of the C1–C6 and A1C1–A1C3 campaigns and of `Single`
/ `A1Single`, all listed in `AllDialogScenes` and started by their maps' scripts (C1M1 → `C1/M1/D1`). They
are written differently from the A2 scenes:

- The C1–C6 and `Single` scenes keep each actor in a file of its own next to the scene and link it by file:
  `heroLink href="Isabell.3.xdb#xpointer(/AdvMapHero)"`, `objects/Item href="Paladin.1.xdb#xpointer(/AdvMapMonster)"`.
  The file names are the editor's (`Isabell.3.xdb` holds Brem = Rutger, `Isabell.4.xdb` Sarge = Klaus,
  `Agrael.xdb` Jazaz = Nebiros); the speaker is whoever the file's `Shared` names. Loader key: the file path.
- Their map is a bare `SmallSpecialArena_*` and the scene's `objects` brings the whole set: every tree, bush,
  mountain and building (`AdvMapStatic`, `AdvMapBuilding`, `AdvMapDwelling`, `AdvMapTreasure`, … — C1/M1/D1 has
  659 objects), by file or inline (the A1 scenes inline thousands of statics). The player places every
  non-actor object like a map object (the `Shared` descriptor's `Model`, `Pos` in tiles, `Rot`, `TerrainAligned`,
  objects on the map's floor only) as `SceneProp`s. Town exteriors use the shared descriptor's plain `Model`
  (no upgrade state in a scene).
- Many of their lines are wordless establishing shots (`text href=""`, no `sound`, `duration` 1–7 s: 42 of
  73 in C1/M1/D1, whose first spoken line is #13); the panel stays empty on those.
- Gestures are written as `ActorAnimationIndex` / `AnimationIndex` only (`AnimName` empty). Where both are
  written (C1–C6, `Single`, index > 0) the index is the kind's position in the hero's arena anim set
  (`animations/Item` order) in 539 of 622 lines; the misses are heroes whose anim sets changed later
  (`MapObjects/DialogScenes/Freyda.xdb`, `Godrik_ds`). The exe (sentence player 00768ef0, below) plays the
  `Kind` of that item of the speaker's anim set when `AnimName` is empty.

## Sentence

| Field | Meaning |
|---|---|
| `text` | Subtitle (UTF-16 text file). |
| `sound` | Voice (`Sounds/_(Sound)` → `bin/SoundsLoc/<uid>`, Ogg). 400 of 567 shipped lines are voiced. |
| `heroLink` / `monsterLink` | The speaker (inline actor or id reference). |
| `MonsterCustomName` | Text shown instead of the speaker's name. |
| `NewCameraSet` (`cameraSet` in old files) | `DSceneCameraSet` (below). |
| `DynamicCamera` | true (all stock sentences): the camera moves from the set's start to finish camera. |
| `duration` | Seconds added to the voice (below). 346 of 400 voiced lines have 0. |
| `soundDuration` | Always 0 in the stock data. |
| `StopAmbient`, `StopMusic` | Stop the ambient set / music at this line. |
| `CustomAmbientLight` | Light override for the line (13 lines). |
| `ActorAnimationIndex`, `AnimName`, `AnimationDelay` | The speaker's gesture and its delay. |
| `CustomSounds/Item` | `Delay`, `sound`, `Duration`. |
| `CustomEffects/Item` | `Delay`, `Effect`, `Pos` (world units, Z-up), `Rot`, `MovementSpeed`, `MovePoints`, `ConstantPitch`. |
| `CustomAnimations/Item` | Actor link, `AnimationDelay`, `AnimName` (`move`, `death`, `happy`, `attack00`, `idle00`, …), `MovePoints` (tiles, walked in order), `FinalAngle` (degrees, the facing after the walk), `MovementSpeed` (0 = the anim set's). |

## Cameras

`DSceneCameraSet`: `StartCamera`/`FinishCamera` (`DSceneCamera` files), `StartCameraDiff`/`FinishCameraDiff`
(the editor's speaker position), `StartCorrectionRot`/`FinishCorrectionRot` (its facing), `UniformCameraMovement`
(0 in 885 sets, 1 in 318), `IgnoreYawDiff` (2 sets), `Direction` (0/1), `Circles` (22 sets with 1).

`DSceneCamera`: `Pos` (the camera record below), `Absolute` (false in 39 cameras; never read by the
player), `Rot`.

### Camera record (also map dialogs and `MoveCamera`)

Serializer `009fedd0` writes `Rod, Pitch, Yaw, Roll, FOV, ClipDistanceMin, ClipDistanceMax, Anchor` (offsets
0x00…0x1C). Orientation, from `007cd120`: half-angle quaternions about the world axes — Pitch about X
(axis constant at `00f3fc28`), Roll about Y (`00f3fc34`), Yaw about Z (`00f3fc40`), angles in radians
(×0.5 at `00e0ab70`); the routine returns the quaternion applied to (0,0,1) (the up vector). So the
camera's forward axis is +Y:

```
forward = (−sin Yaw·cos Pitch, cos Yaw·cos Pitch, sin Pitch)      // negative pitch looks down
eye     = Anchor − forward·Rod                                     // Anchor = look-at point
```

Anchors are in world units (2 per map tile). Checks: A2C1M1's first map dialog (Pitch −0.71, Rod 53) puts
the eye 37 units above the map looking down at the anchor; dialog anchors coincide with the speakers'
positions ×2 at head height (e.g. Giovanni after walking to tile (29,13) → anchor (59,27,3.7)); the
over-the-shoulder shot of Ornella's line looks from behind Giovanni towards Ornella. Implemented in
`src/H5.Assets/Scenes/CameraPos.cs` (tested).

## Sentence player (exe)

The dialog screen (`007648c0` → ctor `00767700`) runs a sentence player (vtable `00e3de94`: init `00768af0`,
tick `00769450`, next line `0076a6b0`, gesture `00768ef0`) and a camera mover (vtable `00e3df24`, `0076c5a0`).
Field offsets of the sentence (serializer `00b31280`, 0xbc bytes): sound +0x10, DynamicCamera +0x46,
duration +0x48, soundDuration +0x4c, ActorAnimationIndex +0x58, AnimName +0x5c, AnimationDelay +0x68.

- **Clock**: the screen clock advances by min(frame time, 150 ms) (`007647a0`).
- **Line length** (`0076a6b0`, `0076a0f0`): `_ftol(duration·1000 + voice ms)`; `soundDuration` is not read. The
  tick moves to the next line when (clock − line start) ≥ length, and the next line starts at the current clock;
  a line with no voice and duration 0 ends on the next tick. No pause or fade between lines. Implemented.
- **Gesture** (`00768ef0`): `AnimName`, else, when `ActorAnimationIndex` ≥ 0, `animations[index].Kind` of the
  speaker's anim set (character +0x4c = `ArenaAnimSet`; a model-only monster's own `AnimSet`); out of range: none.
  Started `AnimationDelay`·1000 ms into the line (`00769350`, played at `00766418` via `008b8e40`). The play mode
  (`00767080`): names containing `move` → `moveStart` 2, `moveEnd` 3, else 4; `idle00/01/02`, `spidle00`,
  `spneutral`, `spsad`, `spbellicose`, `sphaughtiness`, `sporator`, `spmockery` or containing `idle`/`speech` → 1
  (becomes the looping base anim, `008b8710`, random start phase `rand % min(len, 10 s)` — phase not reproduced);
  `death` → 2 (once, held); else 3 (once, then the model's default anim loops). Mode 4 (`008b9fc0`) is not
  traced (played like 3). Implemented (`DialogScenePlayer.AnimMode`).
- **AdditionalCameras** (+0xac; entries `NewCameraSet` +0x4, `StartDelay` +0xc; `0076cab0` / `0076cba0` /
  `0076ca40`): the line's `NewCameraSet` (never the old `cameraSet` +0x34) runs for entry 0's `StartDelay` s
  (the whole line without entries), then entry k's set for entry k+1's `StartDelay`, the last to the line end;
  each segment eases over its own span. Implemented. Our loader still falls back to `cameraSet` when a line has
  no `NewCameraSet` (what the exe does then is not traced).
- **Camera** (`0076c6d0`): per start / finish camera, d = CorrectionRot − camera `Rot`;
  anchor.xy = rotate(Anchor.xy, d) + Diff.xy, anchor.z = Anchor.z + Diff.z − `CameraShiftZ`;
  yaw = Yaw + d. The speaker actor's position is not used (the Diff carries it). Yaw path (`0076c8a3`):
  `IgnoreYawDiff` → finish yaw = start yaw; `Direction` 0 → if start < finish, start += 2π, then start += Circles·2π
  (yaw decreases); otherwise if start > finish, finish += 2π, then finish += Circles·2π. Each frame (`0076c4f0`)
  t = (clock − start) / line length, eased when `UniformCameraMovement` is 0 by (atan((t − 0.5)·10) / atan 5 + 1)/2,
  then every field moves linearly; the moving camera always clips at 1 … 1000 (`0076cd40`). FOV through
  `00cf6490` (screen H/W, as the hero screen). `DynamicCamera` false: a static camera from `00b33bb0`+0x44's
  first entry. Implemented: `CameraPos.DialogResolve` / `DialogEase` / `DialogLerp`.
- **Sky**: the set's light `SkyDome` is drawn as on the adventure map (camera-centred CSkyDome, behind
  everything; `AdvWorld.BuildSkyDome`). UNVERIFIED for the dialog path: that the dialog screen renders through the
  same scene renderer (`00b77910` / `00b74540`) is assumed, not traced; the arena builder's fixed dome left
  large black areas. Clear colour / fog: not traced.
- **GAP**: `DynamicCamera` false uses the first camera of `00b33bb0`+0x44 as a static camera (not decoded; ours
  holds the set's start camera); the camera class's eye from the record (`007cd3c0` copies it; the update is
  not traced; ours uses `CameraPos.Eye`).

## Map dialogs (`StartAdvMapDialog(index)`)

`map.xdb dialogs/Item`: `Sentences/Item` (`Text`, `Sound`, `Pause` seconds after the voice), `Camera` (the
record above, over the adventure map), `Floor`, background/speech volumes. Shown on
`UI/MiniDialogScreen/MiniDialogScreen` (`HeroText`, Skip → `skip`). 156 calls in the shipped scripts.
