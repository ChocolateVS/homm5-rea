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
  `replay_save <name>` (0053eda0) saves at once; without a name it prints its usage. Folder Replays\, files
  `replay_<first free id>.sav` (007e9370).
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

### This port

The battle is deterministic and command-based, so a replay keeps the battle, not the pictures:
`src/H5.Combat/Replay/CombatReplay.cs`
- `CombatReplayRecorder` (`Battle.Recorder`, called by `Battle.Apply`): the BattleState when the combat screen opens (after
  `Begin`), the opening events, then every accepted command (script casts flagged) with the state hash after it; a state
  change made outside commands (combat scripts) becomes a whole-state step. File: "H5CR" + gzip JSON (name, description,
  players, view side, presets, seed, steps).
- `CombatReplayPlayer`: rebuilds the battle from the start and applies the steps; a hash that differs stops it
  (`Divergence`); `Seek(n)` rebuilds any step (from the last whole-state step before it).
- Choice: playing the commands on the combat screen reproduces the battle's own events and so what the battle showed
  (moves, attacks, spells, deaths, the log), which is the exe's visible playback; a step is one command (the exe's
  steps are its action marks, which in the exe also open per action). The files are not the exe's.

Game (`game/src/Combat/CombatReplays.cs`, `ReplayCombatSession.cs`, `SaveCombatDialog.cs`, `CombatHud.Replay.cs`):
every combat screen records (not a replay being watched); ReplaySave on the results and `replay_save <name>` save into
`user://Replays` (web: IndexedDB like the saves); Options → Combat Replay → LoadReplay → Combat Replay → the list
(`SaveLoadScreen` mode LoadCombatReplay, newest first) → the replay screen: the combat screen with the UI/CombatReplay HUD
playing the commands; rewind / forward / start / end seek and rebuild the screen at that step; speed is the engine time
scale; no results screen at the end; Exit and the system menu as above.

Tests: `CombatReplayTests` (a battle of the original AI recorded, saved, loaded and played to the same end hash and
events; every step rebuilt by `Seek`; a changed step stops; file names), both data sets. Game runs (seed-42 duel, saved through
the results' ReplaySave and played from the main menu): the replay ended at the battle's own end hash, MMH data
57b1c8f51277b289, stock 92ef5460222a3857 (before main 2d9024cc).

Gaps: the exe's file format and event log; steps are commands, not timed action marks; a rewind rebuilds the whole combat
screen (a short load) instead of the scene in place; player names (the defaults); the Save dialog's default name (the
short name is offered); the list's order and its info rows (arena type / size); `load_shure`; the system menu's mode-3
button set (Restart / Surrender / Options hidden here); the movie maker (mode 1, cameras, MovieATBBar) and Dialog Replay
are not built (buttons disabled); a replay recorded by an older build of the combat rules can differ
from the current rules and then stops at that step (the exe plays pictures, so its replays never diverge); a network battle whose replica replaces its Battle object stops recording there.
