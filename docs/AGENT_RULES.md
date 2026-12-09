# Rules for helper agents (coordinator-maintained)

Project: H5Reborn, a faithful Godot 4.7 .NET (C#) rewrite of Heroes of Might and Magic V: Tribes of the East.
Target: the stock 3.1 engine (G:\HoMM 5 - Tribes of the East, read-only) + the user's MMH 5.5 install
(G:\HoMM 5 - Tribes of the East (5.5): MMH55 data + Lua scripts + the 16-byte PEST patch; the MMH55 DLL
patches and Quantomas AI are out of scope). Exactness comes from the decompiled exe (Ghidra 12.1.4 headless
under tools/; copy an existing project from tools/ghidra-projects/ as your own) and the original data.
Never invent behaviour: anything not traced is a GAP row in the relevant ledger (docs/rules/AUDIT_*.md).

## Git
- Commit small and often, via a private index built from the CURRENT HEAD at commit time:
  `GIT_INDEX_FILE=<scratch>/idx git read-tree HEAD; GIT_INDEX_FILE=<scratch>/idx git add <paths>; GIT_INDEX_FILE=<scratch>/idx git commit`.
- Move main ONLY with a compare-and-swap, never with plain `git commit` on a tree read earlier:
  `OLD=$(git rev-parse main)`; build the tree from `$OLD` + your files (`GIT_INDEX_FILE=… git read-tree $OLD; … git add <paths>; T=$(… git write-tree)`);
  `NEW=$(git commit-tree $T -p $OLD -F msg)`; `git update-ref refs/heads/main $NEW $OLD`. If update-ref fails (main moved),
  redo from the new main. Then `git diff --stat $OLD $NEW` must list only your files — anything else means you reverted someone.
- Shared files (src/H5.Adventure/DeterminismSuite.cs goldens, ledger summary counts, docs/USER_REPORTS.md): never copy your
  whole older file over main's. Re-apply only your own lines on top of main's current file (e.g. `git show main:<path>` then edit),
  and check `git diff $OLD $NEW -- <path>` shows only your lines. Goldens: run the determinism suite on BOTH data sets
  (stock via `-s tests/stock.runsettings`, MMH55 via `H5_GAME_DIR="G:/HoMM 5 - Tribes of the East (5.5)"`).
- Explicit paths only; never `git add -A`; never stage in the main index; never rewrite or reset other commits.
- If HEAD moved since your test run, re-apply your patch on the new HEAD (3-way) and re-check. Verify with
  `git show --stat` that the commit only touches your files. Other helpers' WIP may be in the tree — never commit it.
- Before each code commit: `tools/dev/quick.sh --both` passes in your worktree (see "Build & test loop"); a change to
  shared engine code also needs the full suite on both data sets.
- Do not push (the coordinator pushes) unless your task says so.
- Commit messages end with the attribution lines your own system reminder gives (do not edit this rule file).

- Known, harmless: `git fsck`/auto-gc report tree 575ae451 / object 16faaf32 ("scripts" blob vs tree). That object is only in
  old pre-repair commits kept by the local reflog; main and origin are clean. Don't report it; use `git -c gc.auto=0` if gc is in the way.

- Keep ALL your scratch files (Ghidra project copy, outputs) under your own named subfolder of the scratchpad; never read from or write to another helper's folder.
  Your code worktree is the warm one below (`G:/H5Reborn-wt/<name>`), the only place outside the scratchpad you write to.

## Build & test loop
- Worktree: `cd "$(tools/dev/wt.sh <your-name>)"` creates, or resets to main, `G:/H5Reborn-wt/<your-name>` and KEEPS bin/obj, so
  builds are incremental (~10 s; a fresh worktree is a cold build + restore, minutes on a busy PC). One name per helper, reused
  across tasks, never deleted. It refuses to reset over uncommitted work (`--discard` drops it).
- Iterate with `tools/dev/quick.sh` (`--mmh` default, `--stock`, `--both`; `--filter "FullyQualifiedName~MyTests"`,
  `--only Adventure,Combat`, `--slow 20`): one incremental build of the affected projects (+ game/H5Reborn.csproj when src/ or
  game/ changed), then only the test assemblies your changed files (committed + uncommitted vs main) reach through the
  ProjectReference graph, in parallel; one line per assembly and data set. docs/tools-only changes run nothing.
  Do not wrap it in heavy.sh: a big run takes a slot by itself.
- Before a commit: `tools/dev/quick.sh --both`. A change to shared engine code (src/H5.Core, H5.Combat, H5.Adventure: DetMath,
  state, rules) also needs the full suite on both data sets: `tools/remote/test.sh` when it exists, else
  `tools/dev/quick.sh --both --all`. After the commit, `tools/dev/wt.sh <your-name>` again: it lists what you forgot to
  commit, and main must still build there (`dotnet build H5Reborn.sln`).
- Tests: the classes of the `adv` / `game` / `save` collections run in PARALLEL, one fixture instance per class
  (`[ClassesRunInParallel]`, tests/Shared/ParallelFixtureCollections.cs). `adv` / `save` classes own their databases and maps;
  `game` (H5.Combat.Tests) classes share ONE read-only GameDatabase and must not change it. A test that changes an engine
  static goes in a `DisableParallelization` collection (`game-exclusive`); a long one of those also in tests/shards.txt.
  No `Thread.Sleep` / long `Task.Delay` waits in tests.
- Debug builds are JIT-optimized like the exported game (Directory.Build.props); `-p:H5Unoptimized=true` to step through code.

## Machine
- The user uses this PC. Every Godot run (game, editor, import, tests that open a window) goes through the hidden-desktop launcher
  (tools/hidden-desktop/README.md: a separate invisible desktop; no flashing, no taskbar entry, no focus theft; GPU works) and stays
  off-screen AND silent (never play sound), from any checkout:
  `tools/hidden-desktop/run.sh "$GODOT" --path game --position -32000,-32000 --window-size=1920x1080 --audio-driver Dummy -- <game args>`
  (`$GODOT` = G:/H5Reborn/tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe; add `--timeout <s>` before
  `"$GODOT"` to kill a hung run). Headless browsers: the web harness passes `--mute-audio` (no window; the launcher is optional).
- run.sh gives every Godot command a fresh scratch profile (user:// under %LOCALAPPDATA%/H5Reborn/test-userdata/run-*, path printed
  on stderr; shader/pipeline caches shared), never the user's real %APPDATA%/Godot/app_userdata/H5Reborn. Launch Godot only through
  run.sh (not hidden-desktop.exe or Godot directly). `H5_USERDATA=<dir>` reuses one profile across runs (e.g. save, then load).
  `H5_REAL_PROFILE=1` is for the user's own requests only.
- Never launch H5_Game.exe or any mod exe; never capture the user's screen.
- Kill only processes you started (no `taskkill /IM`).
- Portable code (Linux too): use the InstallPath helper for game-folder files, no backslash paths.

## Remote Ghidra
- Prefer `tools/remote/ghidra.sh` for Ghidra post-script runs. It runs on the home server (`ssh server`), needs no heavy.sh slot
  and no project copy, and takes about 10 s per run (a local run is 20 s+ plus the slot queue):
  `tools/remote/ghidra.sh -s <your scripts dir> Decompile.java <your out file> <addr>...` — same script and arguments as the local
  wrappers. Output files come back to the same local paths (`-` instead of a file = stdout; `-l <file>` keeps the Ghidra log).
  Java scripts only; two runs at a time on the server, more wait their turn. `--help` has the details.
- The Ghidra project contains the game exe: it stays on the PC and in `~/h5ci/ghidra` on the server, nowhere else.
  Use the local analyzeHeadless (through heavy.sh) only when the server is unreachable.

## Budget
Be economical with context. Commit each verified step promptly. If told to stop, commit the current step and stop.
Final report: commits, ledger counts, remaining gaps — concise.

## Saved state and test profiles
- Renaming, reshaping or removing a saved state field (AdvState and friends) needs a carry-over step or a `Retired` entry in
  src/H5.Adventure/State/AdvStateCompat.cs; the old-save fixtures in tests/H5.Save.Tests/Fixtures/OldSaves must keep loading.
- Game runs for tests must not write into the user's real profile (%APPDATA%/Godot/app_userdata/H5Reborn): no saves, Hall of Fame
  entries or net settings left behind there.
