# hidden-desktop

Runs a command on a separate, never-shown Win32 desktop (`WinSta0\H5Test`) of the current session, so test
windows cannot flash, cover the screen, take focus or appear in the taskbar while someone uses the PC.
The GPU works there: Godot's Vulkan renderer and headless Chromium's ANGLE/WebGL 2 run normally, and a Godot
screenshot is byte-identical to the same run on the visible desktop.

```sh
tools/hidden-desktop/run.sh [--desktop NAME] [--timeout SECONDS] [--] COMMAND [ARGS...]
```

`run.sh` builds the launcher (net8.0, Windows only) on first use into
`%LOCALAPPDATA%/H5Reborn/hidden-desktop/<source hash>/` (outside the repo, shared by every checkout) and then runs
`hidden-desktop.exe` with the same arguments; from PowerShell call that exe directly.

- The desktop is opened if it exists, otherwise created; it is never switched to and lives while a run holds it.
  A desktop held by another run cannot be shared, so runs at the same time each take the first free one of `H5Test`,
  `H5Test-2` ... `H5Test-32` by themselves (no "CreateDesktop failed", no retry by hand); when none can be had the
  launcher waits up to `H5_DESKTOP_WAIT` seconds (default 300), then exits 125.
- stdin/stdout/stderr are passed through; the exit code is the command's (124 on `--timeout`, 130 on Ctrl+C,
  125 on launcher errors such as a command that cannot be started).
- The command and everything it starts run in a kill-on-close job: Ctrl+C, the timeout, the command exiting, or
  the launcher being killed terminates the whole tree.
- `hidden-desktop.exe --list-windows [NAME]` lists the visible top-level windows of a desktop (`Default` is the
  user's) plus the foreground window, to check that nothing leaks.

Godot run (agent rules, Machine):

```sh
tools/hidden-desktop/run.sh "$GODOT" --path game --position -32000,-32000 --audio-driver Dummy \
  -- --window-size=1920x1080 --combat-vs-ai=0,3 --screenshot=out.png --screenshot-after=10
```

`--window-size=WxH` is the game's own user argument (game/src/Settings/VideoSettings.cs reads it from
`OS.GetCmdlineUserArgs()`), so it goes after `--`; before `--` Godot does not know it and the window keeps its default size.

Headless Chromium (tools/web/harness) shows no window on its own; it can run through the launcher too
(`run.sh node smoke.mjs …`), GPU mode included.

Git Bash converts arguments that look like POSIX paths (`/c` becomes `C:/`) before they reach any Windows exe,
this one included; write `//c` or set `MSYS_NO_PATHCONV=1` as you would without the launcher.

## Test profile

When the command is Godot (its file name contains `godot`), `run.sh` gives the run its own user data folder, so test
runs never write saves, Hall of Fame entries, `net_settings.json`, options or logs into the user's real profile
(`%APPDATA%/Godot/app_userdata/H5Reborn`). Godot takes `user://` from `APPDATA` on Windows
(`%APPDATA%/Godot/app_userdata/H5Reborn`) and from `XDG_DATA_HOME` on Linux (`$XDG_DATA_HOME/godot/app_userdata/H5Reborn`);
it has no command-line switch for it. `run.sh` sets that variable for the Godot process only:

- default: a fresh folder per run, `%LOCALAPPDATA%/H5Reborn/test-userdata/run-<date>-<time>-<pid>/`
  (Linux: `~/.cache/h5reborn/test-userdata/`); the `user://` path is printed on stderr
  (`hidden-desktop: user:// = …`). Run folders older than a day are deleted by later runs (in the background, at most once an hour).
- `user://shader_cache` and `user://vulkan` (Godot's shader and pipeline caches) are junctions (Linux: symlinks) to
  `test-userdata/cache/`, shared by all runs, so start-up stays fast.
- `H5_USERDATA=DIR`: use DIR instead (kept; for a save in one run and a load in the next).
- `H5_REAL_PROFILE=1`: no override, the real profile (only when the user asks for it).
- Other commands (node, dotnet, …) keep the normal environment; the web build keeps its data in the browser (IndexedDB).
- Calling `hidden-desktop.exe` directly skips this; Godot runs go through `run.sh`.

Off Windows there is no hidden desktop: `run.sh` sets the profile and runs the command directly (with `--timeout`).
