# Replays

What H5_Game.exe (3.1) records and replays, and what this port builds. Ledger rows: docs/rules/AUDIT_FRONTEND.md
"Replays / movie maker" and "Whole-game replay (current.replay)".

## Two systems in the exe

1. **The whole-game stream `current.replay`** (CReplayTransceiver, RTTI `.?AVCReplayTransceiver@NWorld@@`, vtable 00e43bec):
   restarted at every game start, no player-visible screen. This port builds it (below).
2. **Combat replays** (CReplayBattleSaver / CReplayBattleContainer / the CombatReplayScreen with its jog dial): the
   player-visible "replay". Traced and built below.

## Whole-game stream (traced)

- **Start**: 007e10b0, called at the game starts 00820830, 00823910, 00827930 (twice) and from 007e0be8 / 00824642:
  builds `..\Profiles\current.replay` (the profiles folder beside bin), `DeleteFileA`s it, `CoCreateGuid`s a new id,
  opens a writer (007e12a0: file name, stream, the GUID at +0x2c) and appends the GUID as the first record; with its
  third argument set it appends the world snapshot (007c69c0 → 007c6790: the object's type id (serializer vf 0x20),
  then its serialization (vf 0xc)).
- **Record framing** (007c6500): `u32 length` + the bytes. The writer re-reads the file's first record and compares it
  with its GUID (four dwords) before appending; a different or missing GUID starts the file again (truncate, 007c62c0
  deletes the file first when the stream is new). Every append flushes (stream vf 8).
- **Command records** (007c6830, a vtable slot of the transceiver): `u32 count`, `u32 tag`, then each object as in
  the snapshot; nothing is written for an empty list.
- **Playback**: the transceiver's reader (vf 0x10 = 007c7be0 → 007c6b50) ends with " replay is finished" (00e4229c) and
  stops when the game differs: "game and replay are divergenting at this point" (00e422d8). What it compares is not
  traced.
- No menu or button opens it; the console command `replay_save` is a combat command (below), not this stream's.

### This port

`src/H5.Adventure/Replay/GameReplay.cs`:
- `GameReplayRecorder.Start(game, map)`: a new GUID and the snapshot (the saved-game state, `AdvState`), then every
  command the engine accepts (`Adventure.Observer`: the human's, the computer players', the scripts' commands and the
  battle results `ResolveBattleCmd`), each with the state hash after it. When the state changed between two commands
  (outside commands: the computer players' turn planning keeps its own fields in the state; `Adventure.BeforeApply`
  compares the hash), a later snapshot record keeps the whole state (count 0, tag -1, gzip JSON) and the playback
  continues from it.
- File: the exe's framing and record order (GUID record, snapshot record, one command record each: count 1, tag = the
  issuing player). The payloads are this port's JSON (the snapshot `{v, map, hash, state}`, a command `{cmd, hash}` in
  the network command JSON); a file cut short keeps its whole records.
- `GameReplayPlayer`: rebuilds the game from the snapshot and applies the commands in turn (through the map-script
  sink when one is attached); after each it compares the state hash and stops with the exe's divergence message; at the
  end " replay is finished".
- The game (`AdventureSession`, every local game: new, loaded, restarted) records from its start and writes
  `user://profiles/current.replay` at each end of turn (the exe writes each record as it is made). Network clients do
  not record (the host applies their commands). The web build writes through the same storage (IndexedDB).
- Tests: `GameReplayTests` (A2M1, a bot and the original AI for six days with battles: the playback reaches the same
  state hash; a changed hash stops the playback at that command; a cut file), both data sets.

Gaps: the exe's payloads (its object serializer, type ids) are not ported, so the files are not interchangeable; what
the exe's divergence check compares; script effects made outside commands are not in the stream (a scripted map may
diverge on playback; the hash check reports it); network games (whether the host records them: the network start
00823910 / 00827930 call 007e10b0, our host does not record yet); no playback screen (the exe has none either).

## Combat replays (traced, built)

Exe (traces in docs/rules/AUDIT_FRONTEND.md "Replays / movie maker"):
- **Recording**: every combat makes a CReplayBattleSaver (00af6fe0 → 00c585d0, combat +0x188; the no-op
  CFakeReplayBattleSaver 00c57530 when combat vf 0x108 or +0x18c). Its interface (vtable 00e8e1ec) logs a visual event
  log stamped in milliseconds (00c56eb0): actors (Creature / Hero / Tower / Player), appear / disappear, animations,
  moves (path, duration = length / speed), effects, combat-log texts, and action marks (BeginAction 00c57420: a step mark,
  +800 ms when within 300 ms of the last). Start (00c575d0) keeps the arena and the first mark at t = 10000.
- **Saving**: the results screen's ReplaySave (shown when the results carry a replay, 005836a0) opens the Save Combat
  dialog (00581259 → 007b1ce0, UI/SaveCombat/Main: file_name, description, OK sends `enter` / Cancel); OK (007b1750)
  needs a non-empty valid name, asks `saveload_resave` when it is taken, then 00823840 → 00825190 → 00822990 writes the
  header (arena, "<player1> vs <player2>" with the default names when empty, the description) and the container; an empty
  name gets `combat_replay_saveformat` "<name> - <n>" (n ≤ 100), names are cut at 60 characters. The console
  `replay_save <name>` (0053eda0) saves at once; without a name it prints its usage. Folder Replays\, the file is
  the typed name + ".sav" (00822990; `replay_filename_format` replay_<id> (007e9370) is not this writer's).
- **Opening**: main menu → Options (mode 0, CombatReplayBtn 0075d500) → `combat_replay` (0075bfb0) → submenu 10, the
  LoadReplay panel (006924b0): Combat Replay (00692150, list kind 5, replay screen mode 0), Movie Maker (00692200, same list,
  mode 1), Dialog Replay (00691fa0, list kind 7), Back (Options). The list (007fa140, UI/LoadCombatReplay): Replay (load,
  0080b570: the arena must exist, else `save_wrong`; `load_shure` unless the screen's +0x298), Delete, Back.
- **Replay screen** (007b06b0, UI/CombatReplay): opens playing from the start. CReplayBattlePlayer (007a9e60) plays the log
  on a clock (frame step ≤ 150 ms × speed); combat logic does not run. PlayPause (007ada10: Pause / Play icon), RewindForward /
  RewindBackward (007acbf0 / 007acc20, applied by 007ad8c0: one step a press, at most 3 a frame; going back rebuilds the
  state 007a8550; the pause state is kept); at the end it stops and stays (007a85d0), PlayPause and RewindForward off,
  RewindBackward on past the first step (007adab0). Keys (input_a2.cfg `replay_battle_screen`): Esc the system menu,
  Ctrl+Left / Ctrl+Right to the start / end, Up / Down speed ×2 / ×0.5 within [0.125, 8], Tab ATB bar / log. Exit
  (OnJog-Flee, Combat_Retreat 007acfc0) asks T_EXIT_TO_MAIN_MENU_QUESTION and goes to the main menu. Mode 1 (movie maker,
  007afe50) shows the cameras (segments: camera1add / camera2add / remove / left / right / ways), LoadReplay and the
  MovieATBBar, and asks "Your changes are not saved" before leaving with edits.
- **System menu** (0075a9c0 mode 3, relabelled by 00758cb0): Save Replay (007580f0 → the Save Combat dialog), Load Replay
  (00758360 → the list), Return to Replay (00759370), Main Menu (00758460) and Quit (00758280) with their questions.

### Exe details (traced for the port)

- **Clock** (saver ctor 00c59390: +0xd4 = +0xd8 = 10000, factor +0xdc = 1.0, +0xe4 = 0): a time is 00c56eb0 =
  0 → 0, up to 10000 → 10000, else mark + (t − begin) × factor. BeginAction (00c57420) takes the last action's end
  (+0xe4) as its mark, 800 ms later when that is within 300 ms of the last mark; EndAction (00c56fc0) sets the end.
  So a replay plays the actions back to back: the time between actions (thinking) is not kept.
- **Player** (007a9e60, paused at first; the screen plays it): 007ab040 moves the clock by a frame of at most 150 ms ×
  speed unless paused; finished (007a85d0) once the clock is past the last mark.
- **File** (00822990 → 00823370): u32 0x00030005 (format 3, kind 5 = replay), u32 header length, the header
  (SCombatReplayHeaderInfo, 007f0770: thumbnail, short name, description, arena name, arena-size text, a flag), u32 body
  length, the body. The file is `Replays\<typed name>.sav` (60 characters). The list (007e5580, "*.sav") skips a
  file of another version or kind silently (007e65a0); Replay on an unreadable one shows `save_wrong` (0080b570).
- **List**: newest file time first (007ea660 / 007e4b70); an item shows the short name and the time (007fbba0); the
  panel (007f7540, ID_COMBAT_DEFINITION_ITEM): arena type (the DuelArenasTable name of the arena, else
  `default_arena_name` "Game Arena"), arena size (`arena_size_%d`, 007f8340), the description; the name row
  `combat_name_type` + the short name (007f6750). `load_shure` is asked only when the list's +0x298 is 0, and every
  opener passes 1 (00691f74, 00692004, 007f9964): never asked.
- **Short name** `replay_shortname_format`: player1 = side 1's name, player2 = side 0's (007f88e0), empty →
  `default_player1_name` / `default_player2_name`.
- **Save Combat dialog** (007b1d10): file_name empty; description = the recording's (00c56f30; OK stores it, 00c59510).
- **System menu mode 3** (00759d90): Save (on when the replay can be saved, 007f6a80), Load (on), Options shown off,
  Restart hidden, Surrender (Restart's place) shown off, Main Menu, Quit, Return to Replay; the xdb places stay.
- **Movie Maker** (00692200 → replay screen mode 1, 007afe50): camera segments edited on the replay (camera1add /
  camera2add / remove / left / right / ways → player vf 8c..b0), MovieATBBar; no video export: the output is the replay
  saved again. Traced (replay3): the screen's messages (007ae030) camera1add → 007accf0 (player vf 0x8c), camera2add
  → 007ad170 (player vf 0x90 with vf 0x80(0), or -1 when the screen's list +0x1f8 is empty), camera1remove / camera2remove
  → 007ad1d0 / 007ad230, camera_left / camera_right → 007acdb0 (vf 0xa4) / 007acd80, camera_ways; each acts once a frame
  (screen +0x1e2); OnJog-Camera1 / Camera2 / CameraLeft / CameraRight / CameraWays / LoadReplay and MovieATBBar
  (AtbMovieBack* textures, 007ad620) are bound by 007afe50 / 007af660. The player (007aae40 → 007a9e60) is one class for
  both modes and its vtable 00e41e24 as read holds only `purecall` entries, so where the segments are kept and how
  they drive the camera and reach the saved file is not traced: Movie Maker stays a GAP (button disabled).
- **Dialog Replay** (00691fa0 → 007f9480 kind 7 → screen 007f9990, UI/LoadDialogScene; ledger row "Dialog Replay"):
  UIGameRoot AllDialogScenes items (Name, Scene, Map, CutScene) in data order, listed when the Map is a completed
  mission's map tag of the standard campaigns or of the User Campaign menu's nine (0076e7d0 over 0076f380 /
  0076f3f0(9)), or a map whose Hall of Fame entry's first result is the profile's (0076f780 → 0068d560). Name: the
  item's Name, else `dialog_scene_name_format` "<map name> - Dialog <n>" (n counts the listed items of that map,
  007e62a0); panel: the load-game panel with the tag's name, description, size and Σ teams players (007f7380); the
  thumbnail ID_DIALOG_SCENE_THUMBNAIL. Load (00803fa0 → 007f8c80): the list closes and the Scene plays on the
  dialog-scene screen (007648c0(scene, 0, 1, 0)), a CutScene-only item on the cutscene screen (006a2140).
- **Saver clock, traced further** (replay3): +0xdc (the factor) is written only by the ctor 00c59390 (1.0): no setter.
  +0xe4 is written only by the ctor (0) and EndAction, so the first BeginAction marks 0, +800 (within 300 ms of
  Start's 10000) = 800. Player names (00c57660): side 1 → +0x80, side 0 → +0x8c from the side's player object's name
  (combat vf 0x84(side) → vf 4 → vf 0x38); empty → 00c57060: side vf 0x10 → vf 4, the first entry's definition name
  (004bcbc0 → 004c7430), i.e. the side's hero.

### This port

`src/H5.Combat/Replay/CombatReplay.cs` — the event stream, as the exe:
- `CombatReplayRecorder`: the combat screen (`CombatScreen._Process` → `CombatReplays.Shown` / `Idle`) reports every
  batch of events it starts playing, with the state it shows (`Session.Battle.State`, read each time: a network battle
  whose battle object is replaced keeps being recorded), and when the batch is over. Each batch is a step: its events,
  the state (omitted when unchanged), the mark and the end on the replay clock with the exe's rules above (the screen's
  clock: 10000 + real ms since the combat screen opened).
- `CombatReplayPlayer`: no rules run. `Advance` moves the clock (150 ms × speed frames, paused stops it); a step is due
  at its mark; `Next` shows its state and gives its events; `Seek(n)` shows step n's state, the clock at the next mark.
  A replay recorded by any build plays to its end on any later build.
- File (format 2): "H5CR", i32 version, i32 header length, the header (gzip JSON: name, description, players, arena,
  arena name, step count, ...), the body (gzip JSON: start state, opening events, steps). The list reads only the header.
  Version-1 files (bee62b06, commands) are listed; opening one gives `save_wrong`. A newer version is left out.

Game (`game/src/Combat/CombatReplays.cs`, `ReplayCombatSession.cs`, `SaveCombatDialog.cs`, `CombatHud.Replay.cs`):
ReplaySave on the results and `replay_save <name>` save `user://Replays/<name>.sav` (web: IndexedDB like the saves);
Options → Combat Replay → LoadReplay → Combat Replay → the list (`SaveLoadScreen` mode LoadCombatReplay) → the replay
screen: the combat screen with the UI/CombatReplay HUD; each frame moves the clock, the screen plays a due step when
idle (an action still playing when its successor's mark comes delays it); step back / forward / start / end show that
step's state (the combat screen is rebuilt); speed = the clock's factor and the engine time scale; no results screen.

Tests: `CombatReplayTests` (both data sets): a battle of the original AI recorded as the screen would, saved, loaded and
played on 16 ms frames to the recorded end state and events; the BeginAction marks; a replay whose start the current rules
would reject still plays to its end; seeking; version-1 files listed but not played.
Game runs (seed-42 duel 0 vs 3, autoplay; `replay_save console test` from the console and ReplaySave → "First duel";
played from the main menu list): the replay ended at the battle's own end hash on the replay clock, MMH 57b1c8f51277b289
(127 steps, clock 354535), stock f3ac1e13cb72c233 (52 steps, clock 170637) (main 2ebbdff7).

Player names: the side's hero's name (the 00c57060 fallback); our combat sessions have no player objects, so the
player name the exe tries first is not taken. Dialog Replay: `game/src/Cinematics/DialogReplays.cs` (SaveLoadScreen mode
LoadDialogScene), enabled in the LoadReplay menu; the scene plays over the menu with DialogScenePlayer.
Game runs (replay3, profile with A2C1 missions 1-2 done (stock) / C1 missions 1-2 done (MMH 5.5, whose
MMH55-Cam-Maps.h5u replaces the list: 191 items over the C* / A1C* maps) and a Hall of Fame win on The Cup of Thunder):
stock lists Last Soul Standing - Dialog 1, 2, The Grim Crusade - Dialog 1, The Cup of Thunder - Dialog 1, 2; MMH The
Queen - Dialog 1..3, Rebellion - Dialog 1..3; Load played The Queen - Dialog 1 and its end showed the menu again.

Gaps: the exe's file contents (serializer, thumbnail) are not ported, so the files are not interchangeable; the arena
size row (Start's arena-size argument: the combat's call of saver vf 4 was not traced; hidden); the player object's
name (above); the first action's mark (800 in the exe, see above; how the player's clock starts against marks below
Start's 10000 is not traced, so the port keeps the Start mark); pausing stops the clock but an action already playing
finishes (the exe freezes the scene; how the paused player stops the scene's animations was not traced); a step press
rebuilds the combat screen (the exe's 007a8550 rebuild of the state was not traced in enough detail to apply a step in
place); Movie Maker (above); Dialog Replay: the Hall of Fame maps are matched by our entry label, the 007648c0 flags,
the cutscene branch (no data item uses it).
