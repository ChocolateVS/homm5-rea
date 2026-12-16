# Replays

What H5_Game.exe (3.1) records and replays, and what this port builds. Ledger rows: docs/rules/AUDIT_FRONTEND.md
"Replays / movie maker" and "Whole-game replay (current.replay)".

## Two systems in the exe

1. **The whole-game stream `current.replay`** (CReplayTransceiver, RTTI `.?AVCReplayTransceiver@NWorld@@`, vtable 00e43bec):
   restarted at every game start, no player-visible screen. This port builds it (below).
2. **Combat replays** (CReplayBattleSaver / CReplayBattleContainer / the CombatReplayScreen with its jog dial): the
   player-visible "replay". Traced below; not built (GAP).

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

## Combat replays (traced, not built)

- **Recording**: every combat makes a CReplayBattleSaver (combat init 00af6fe0 → 00c585d0, combat +0x188); the
  combat's saver getter 00af2a60 returns it unless the combat's vf 0x108 or byte +0x18c is set (then the no-op
  CFakeReplayBattleSaver, 00c57530). It logs the battle's actors (CReplayBattleCreature / Hero / Tower / Player) into a
  CReplayBattleContainer: a visual event log, not the battle's commands.
- **Saving**: the combat results screen's ReplaySave button (00581a70 → +0x248) is shown, when the results carry a
  replay, with the Replay button's visibility (005836a0 at 0058370f); the combat console command `replay_save`
  (0053eda0, registered by 0054ba40 / 0054c2f0 with combat_flyby / kill_enemy; no argument: "save replay
  immediately" / "usage: replay_save replay_name") opens a save screen (world vf 0x164 → 00823840 → 00825140). File
  names: `replay_filename_format` = `replay_<value=id>.sav` (the first free id, 007e9370) and
  `replay_shortname_format` = `<value=player1> vs <value=player2>` (UIGameRoot texts), the list's line
  `replayformat` = `<value=name> - <value=id>`, folder `Replays\`.
- **Opening**: the main menu's Options (submenu state 3, 00693d90 → 0075c780 with mode 0) enables CombatReplayBtn
  (0075d500: enabled when the screen's mode +0x1bc is 0; the in-game menus open Options in modes 1 / 2 (00759520 /
  00759820) and 3 (00593520), where it is disabled). `combat_replay` (0075bfb0) closes Options with code 10: the main
  menu shows submenu 10 = the `LoadReplay` panel (00695290 case 10, +0x70): Back (`load_replay_back` → state 3,
  Options again), Combat Replay (`replay_combat` → the combat replay load list, 007f9480 type 1), Dialog Replay,
  Movie Maker.
- **Playback screen** (UI/CombatReplayScreen, ID_COMBATREPLAYSCREEN 007b06b0): jog dial OnJog-PlayPause /
  RewindBackward / RewindForward / LoadReplay / Exit, the movie maker's cameras (OnJog-Camera1 / Camera2 / CameraLeft /
  CameraRight / CameraWays), MovieATBBar; its system menu (00758cb0) relabels Save / Load / Return / Main menu / Quit
  as T_SAVE_REPLAY, T_LOAD_REPLAY, T_RETURN_TO_REPLAY, TT_FROM_REPLAY_TO_MAINMANU, TT_QUIT_FROM_REPLAY.

This port: Options keeps CombatReplayBtn disabled in every mode (there is no combat replay to open); the results
screen keeps ReplaySave hidden. Building it needs the battle event log (CReplayBattleSaver's events) or, in this
port's terms, a battle's start state and commands replayed on the combat screen, plus the replay screen above.
