# Rules for helper agents (coordinator-maintained)

Project: H5Reborn, a faithful Godot 4.7 .NET (C#) rewrite of Heroes of Might and Magic V: Tribes of the East.
Target: the stock 3.1 engine (G:\HoMM 5 - Tribes of the East, read-only) + the user's MMH 5.5 install
(G:\HoMM 5 - Tribes of the East (5.5): MMH55 data + Lua scripts + the 16-byte PEST patch; the MMH55 DLL
patches and Quantomas AI are out of scope). Exactness comes from the decompiled exe (Ghidra 12.1.4 headless
under tools/; copy an existing project from tools/ghidra-projects/ as your own) and the original data.
Never invent behaviour: anything not traced is a GAP row in the relevant ledger (docs/rules/AUDIT_*.md).

## Git
- Commit small and often, ONLY with `tools/dev/cas.sh` (required; no hand-made `commit-tree`/`update-ref`, never `git commit` on main):
  `tools/dev/cas.sh --base <your base> -m "<msg>" -- <your paths>` (or `-F msgfile`; `--all` = every changed/untracked file;
  `--dry-run` to try). It takes only YOUR diff (base -> your files), applies it 3-way onto the current main in a private index,
  refuses on conflicts, checks that main -> new commit removes/adds exactly your lines (the clobber check: copying a whole older
  file over main's dropped other helpers' lines three times), adds the attribution trailer, then moves main by compare-and-swap.
  Exit 1 = refused: merge main's current file into yours by hand, re-test, rerun. Exit 3 = lost the race: rerun (re-test with
  `tools/dev/quick.sh --base <new main>` first if the new commits touch your files). Audit any commit: `tools/dev/cas-check.sh <commit> <its base>`.
- Protocol bumps: if main bumped `Protocol.Version` (A -> M) while you bumped it (A -> P), cas.sh renumbers yours to M+(P-A) (your `/// n:` doc lines after main's, "protocol n"/"Version n" in the message; it prints what it changed); other numbers you wrote (ledger lines, tests) are yours to fix. Self-test: `tools/dev/cas-selftest.sh`.
- Shared files (src/H5.Adventure/DeterminismSuite.cs goldens, ledger summary counts, docs/USER_REPORTS.md): edit them on top of
  main's current file. Goldens: run the determinism suite on BOTH data sets
  (stock via `-s tests/stock.runsettings`, MMH55 via `H5_GAME_DIR="G:/HoMM 5 - Tribes of the East (5.5)"`).
- Explicit paths only; never `git add -A`; never stage in the main index; never rewrite or reset other commits.
- If main moved since your test run, cas.sh re-applies your patch on the new main by itself. The full suite does NOT need to
  run again when the new main commits touch none of your files: run `tools/dev/quick.sh --both --base <new main>` and rerun
  cas.sh at once (repeat if it moves again). Only re-run the full suite when a new main commit touches a file you also changed. Other helpers' WIP may be in the tree — never commit it.
- Before each code commit: `tools/dev/quick.sh --both` passes in your worktree (see "Build & test loop"); a change to
  shared engine code also needs the full suite on both data sets.
- Do not push (the coordinator pushes) unless your task says so.
- Any `dotnet build`/`test` you run yourself: `export MSBUILDDISABLENODEREUSE=1` first (quick.sh/full.sh do it), or idle
  MSBuild nodes pile up and eat the PC's RAM.
- Commit messages end with the attribution lines your own system reminder gives (do not edit this rule file).

- Known, harmless: `git fsck`/auto-gc report tree 575ae451 / object 16faaf32 ("scripts" blob vs tree). That object is only in
  old pre-repair commits kept by the local reflog; main and origin are clean. Don't report it; use `git -c gc.auto=0` if gc is in the way.

- Keep ALL your scratch files (Ghidra project copy, outputs) under your own named subfolder of the scratchpad; never read from or write to another helper's folder.
  Your code worktree is the warm one below (`G:/H5Reborn-wt/<name>`), the only place outside the scratchpad you write to.

## Build & test loop
- Worktree: `cd "$(git -C /g/H5Reborn show main:tools/dev/wt.sh | bash -s <your-name>)"` (the main checkout's files lag
  the main ref; inside a worktree it is `tools/dev/wt.sh <your-name>`) creates, or resets to main, `G:/H5Reborn-wt/<your-name>` and KEEPS bin/obj, so
  builds are incremental (~10 s; a fresh worktree is a cold build + restore, minutes on a busy PC). One name per helper, reused
  across tasks, never deleted. It refuses to reset over uncommitted work (`--discard` drops it).
- Iterate with `tools/dev/quick.sh` (`--mmh` default, `--stock`, `--both`; `--filter "FullyQualifiedName~MyTests"`,
  `--only Adventure,Combat`, `--slow 20`): one incremental build of the affected projects (+ game/H5Reborn.csproj when src/ or
  game/ changed), then only the test assemblies your changed files (committed + uncommitted vs main) reach through the
  ProjectReference graph, in parallel; one line per assembly and data set. docs/tools-only changes run nothing.
  Do not wrap it in heavy.sh: a big run takes a slot by itself.
- Before a commit: `tools/dev/quick.sh --both`. A change to shared engine code (src/H5.Core, H5.Combat, H5.Adventure: DetMath,
  state, rules) also needs the full suite on both data sets: `tools/remote/test.sh` (server or this PC, see
  "Remote verification"). After the commit, `tools/dev/wt.sh <your-name>` again: it lists what you forgot to
  commit, and main must still build there (`dotnet build H5Reborn.sln`).
- Tests: the classes of the `adv` / `game` / `save` collections run in PARALLEL, one fixture instance per class
  (`[ClassesRunInParallel]`, tests/Shared/ParallelFixtureCollections.cs). `adv` / `save` classes own their databases and maps;
  `game` (H5.Combat.Tests) classes share ONE read-only GameDatabase and must not change it. A test that changes an engine
  static goes in a `DisableParallelization` collection (`game-exclusive`); a long one of those also in tests/shards.txt.
  No `Thread.Sleep` / long `Task.Delay` waits in tests.
- A test never returns early or swallows an exception on missing data: use `Require.*` with `[SkippableFact]` /
  `[SkippableTheory]` (tests/Shared/Require.cs) so the skip is visible; TestHygieneTests enforces it.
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
- Godot runs at the same time are fine: each launcher takes its own hidden desktop (`H5Test`, `H5Test-2`, ...) and
  waits (up to `H5_DESKTOP_WAIT` s, default 300) when none can be had; no retry by hand. Old test profiles are removed
  in the background (at most once an hour), never inside your run.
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

## Remote verification (build server)
The user's PC is short on resources; the home server (`ssh server`: 12 cores, capped containers) does the heavy runs.
- **Full suite of an exact commit**: `tools/remote/test.sh [REV|--dirty] [--stock|--mmh|--both] [--filter X]`
  (default: `HEAD` of your worktree, both data sets). It need not be pushed; `--dirty` = HEAD + your uncommitted tracked
  changes (new files after `git add -N`). The run goes to the server or to this PC, **whichever has room first**
  (`--where auto`, the default: it joins the server's line and asks the PC every 20 s; the server wins a tie;
  `--where server` / `--where local` or `H5_TEST_WHERE` pin it). Same steps on both (`tools/remote/server/in-test.sh`):
  `dotnet build H5Reborn.sln` + `game/H5Reborn.csproj` once, then every test project of the solution on each data set
  from that one build (the long assemblies first; server: 3 test processes at a time, one set after the other; PC: 5 over both sets), build errors, each
  assembly's totals, the failed tests, a `[set] RESULT` line per data set; exit 0 / 1, 75 = no machine had room in time.
  This is the full suite on both data sets that "Build & test loop" asks for after a change to shared engine code,
  determinism goldens included (DetMath is managed code: the Linux container and the Windows PCs give the same goldens).
  `--results DIR` fetches the per-test outcomes and logs.
  - **Server**: `git archive` of the commit (without `beta/`) in a container with the Windows PCs' toolchain (.NET SDK
    8.0.415, runtime 8.0.21). **One run on the server at a time** (the CI's, yours, every other helper's: short runs
    first, else first come first served; yours prints "waiting for the build slot" and starts by itself); `--mem MB` lowers the container's cap
    (6000; a filtered run fits 2500). Two at once do not fit its memory (9 - 11 GB to spare, 6 GB a run, 3 GB kept
    free). The stock run finds the MMH 5.5 install too (`H5_MMH_DIR`), so it skips what a PC skips (32 / 132).
  - **Server result cache** (`h5ci.sh`, `tools/remote/server/tree-key.py`; unfiltered runs without `--env`; passes
    only; 3 days): sources that already passed there per data set (same files, build image, game data) are answered
    at once ("the result cache has these sources"), also while yours waits in line behind an identical run. Sources
    that differ from a passed full run only in `docs/ game/ web/ tools/ beta/ README.md` (nothing the solution builds;
    the few test classes that read the checkout, found by their `H5Reborn.sln` / `"../../../../.."` lookup, are
    kept) get a **short run**: the build (solution + game project) and those classes, 1 - 2 min. Short and `--filter`
    runs go before full runs in the line. A test that reads checkout files must find the root that way, in a test
    class file (else the short run falls back to the full one). `--no-cache` forces a full run.
  - A HEAD / `--dirty` run **supersedes** the same checkout's older run with the same sets and filter while that one
    still waits (it ends with exit 76, "superseded"); runs of an explicit REV and the CI's are never dropped.
  - **This PC**: `tools/dev/full.sh` (same arguments; `--status` says whether it has room): a clean checkout of the
    commit in the pool worktree `G:/H5Reborn-wt/_full1` (bin/obj kept between runs: incremental build), one full run
    at a time, only with 7 GB of RAM free and a free heavy.sh slot (it takes one itself: do not wrap it).
  - Do not start a second run to "get ahead", and prefer a `--filter` run while iterating. Runs in the server's line
    whose commit yours contains (or the other way round) are named when yours joins. Full, unfiltered runs of an
    exact commit are coalesced (32797333): only the newest waiting commit that contains the others runs, and on PASS
    each covered run returns PASS "covered by <rev>" (exit 0); on FAIL the covered runs run themselves, at the front.
    `--filter`, `--env`, `--no-cache` and real `--dirty` runs are never coalesced.
  - Measured 2026-12-15 (main 2b1c8486: stock 2061 passed, MMH 5.5 1987 passed on the server; 2100 / 1982 on the PC,
    whose installs are complete): before, 12 - 14 min a run, server only (per data set 63 s build + 250 s tests, 17 s
    upload). Now 7 - 8.5 min on the server (50 - 60 s build + 360 - 450 s tests for both sets, the more Ghidra works
    the longer: the suite is CPU-bound there) or 5 - 6 min on the PC (warm: 22 s build + 210 - 260 s tests; the pool
    worktree's first build ever 4 min), the two machines working at the same time.
    Measured 2026-12-16 (12 - 17 runs in the server's line, a third of them repeats of a commit already in it): a full
    run keeps its 6 - 9 CPUs busy (CPU-bound; 10 - 14 min; peak 5.7 GB with ~10 GB to spare), so two at once would
    neither fit nor finish sooner; a full run waited 35 - 120 min (7430 s for one stock run). With the result cache:
    identical sources 27 s with 11 runs in line; a docs-only change a short run of 80 s (build 63 s + 40 tests) after
    the running full run (553 s in all, against ~2 h); a filtered run likewise went ahead of 15 full runs.
- **Local runs** are `tools/dev/quick.sh` (the affected tests) and Godot / screenshot work (the hidden-desktop launcher);
  whole suites go through `tools/remote/test.sh`.
- A test that fails in the full run is run once more alone; "passed only when rerun alone" is reported and does not fail
  the run. Today that is two lobby tests of H5.AdvNet.Tests (`NetworkedGameAndReconnectReplay`,
  `RequestsGoThroughTheHostAndReachTheStartedGame`: a client never gets connected while the whole assembly starts on
  8 CPUs; they pass alone). A golden or rules failure fails both times.
- **Web build**: `tools/remote/web.sh [REV|--dirty] [--interp] [--out DIR] [--deploy]` runs `tools/web/build.sh` on the
  server, `--interp` only: the AOT build is off there for good (its last step, wasm-opt over the 90 MB module, needs
  more than 9 GB; with swap it stalled the whole server), so the AOT build for the site comes from a PC
  (`tools/web/build.sh`). The interpreter build does not fit either today (2026-12-10, c85ea07e: wasm-opt killed at the
  6 GB cap after 134 s), so web builds stay on a PC and the CI builds none.
- **CI**: the server tests every new `main` head by itself (GitHub's main, polled each minute; `tools/remote/ci-push.sh`
  hands a commit over at once): both data sets (no web build: `{"web": "interp"}` in the settings adds the interpreter build as a build check). Deploying is off by
  default (not yet run end to end): with `{"deployServers": true}` in `~/h5ci/ci/config.json` a green run redeploys both
  game servers when `src/` / `deploy/server/` changed and the protocol version did not (a protocol change needs the
  site's AOT build deployed with them: by hand). A red run is bisected back to the last green commit
  (failed tests only) and names the first bad commit. `tools/remote/ci-status.sh` prints the last results
  (`--log [SHA]`, `--wait SHA`); also `https://<site>/ci/status.json` and `/ci/<sha>.log`. One run at a time.
  `tools/remote/ci-install.sh` (`--stop` / `--start` / `--retest`) manages the service.
- **On the server** everything of ours lives in `~/h5ci` and in `h5ci-*` containers / images / volumes; the game data of
  the h5reborn-web app is mounted read-only (plus `~/h5ci/testdata`: the music and video folders two tests read,
  `tools/remote/sync-testdata.sh`). Do not touch other containers or `/opt/containers/config`; keep the caps
  (9 CPUs for a test container while the Ghidra container is idle, 6 while it works, at low CPU priority; 6 GB a test container; 6 CPUs / 6 GB the web build; no swap; one build at a time; a run starts only while 3 GB of the host's memory stay free, waits otherwise, and is
  stopped if the host gets low all the same). Never print the app's `.env` / basic-auth secrets; never copy game data
  anywhere else.
