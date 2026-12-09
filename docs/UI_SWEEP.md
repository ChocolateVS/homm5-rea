# UI sweep ("click every control")

A reusable check for dead or broken UI the way a player meets it: the game is started on a screen (main menu, an
adventure map, a town, a battle) and every button the mouse can reach is clicked in turn, exploring whatever each
click opens. Code: `game/src/Dev/UiSweep.cs`; driver: `tools/ui-sweep/sweep.sh`.

```sh
# from a checkout whose game/ is built; runs off-screen and silent through tools/hidden-desktop (agent rules)
tools/ui-sweep/sweep.sh --target mmh55 out/menu --skip-intro
tools/ui-sweep/sweep.sh --target mmh55 out/adv  --adventure=A2M1 --adventure-close-boxes --ui-sweep-after=60 --ui-sweep-skip='HeroScreen'
tools/ui-sweep/sweep.sh --target mmh55 out/town --adventure=A2M1 --adventure-close-boxes --town-open --ui-sweep-after=60
tools/ui-sweep/sweep.sh --target mmh55 out/battle --combat-vs-ai=1,2 --ui-sweep-after=40 --ui-sweep-wait=1.5
# one path only: the targets must match, any close / back button may be used to back out
tools/ui-sweep/sweep.sh --target mmh55 out/hof --skip-intro --ui-sweep-only='SingleGameBtn$|HallOfFameBtn$|Bookmark0'
```

On a shared PC wrap it as `/g/H5Reborn-locks/heavy.sh tools/ui-sweep/sweep.sh …`. `GODOT` overrides the Godot
exe (default `tools/godot/…_console.exe` of the checkout), `H5_SWEEP_PROJECT` the project folder.
Each run is capped: `--timeout` (default 300 s), `--runs` (default 4) and a memory guard that kills the run's Godot
once it passes `H5_SWEEP_MAX_MB` (default 3000) and stops the sweep (`[sweep] memory guard: killed …` in `run.log`);
a run that hits it is worth a look as a leak (the first one found this way: closing all overlays looped forever).

## What one click checks

For each reachable button — a UI-data button (`WindowMSButton`, `UiNode.IsButton`, enabled) or a Godot `BaseButton`
whose centre the mouse actually hits (so nothing covered by a modal window) — the sweep hovers it, takes two
screenshots of the 2D UI 0.3 s apart (every viewport's 3D switched off for those frames, so animated backdrops, the
map and units do not count; what still moves between the two, animated UI, is masked out), clicks, waits
(`--ui-sweep-wait`, 1 s), takes the normal screenshot it keeps and another UI-only one to compare, and writes a row
to `OUT/sweep.tsv`. (A click whose only effect is in the 3D scene, e.g. the underground toggle, reads NOCHANGE.)

| Column | Meaning |
|---|---|
| index | click number; `OUT/NNN.jpg` is the half-size screenshot after it |
| verdict | `ERROR` (an error / exception was logged during the click), `CHANGED` (visible UI nodes / button states or more than 0.05 % of the unmasked pixels changed), `UNHANDLED` (nothing changed and a command of the button reached no bus handler: `[UI] unhandled …`; many buttons act through their `Clicked` event, so an unhandled command alone is no bug), `NOCHANGE` (nothing visible happened) |
| share | changed share of the unmasked pixels (capped at 0.5) |
| delta | `+added/-removed` visible UI nodes and button states |
| unhandled, errors | what was logged |
| key, label | the button's tree path (generated node names as `Class#index`, stable across runs) and window name / text |

`NOCHANGE` is not always a bug (a radio tab already selected, a slider thumb, a button whose effect is a sound or a
tooltip); read the screenshot and compare with the exe. Buttons named like Close / Cancel / Back / OK / Exit / Quit /
End turn are clicked last, so a window's other controls are tried before it is closed. When nothing unvisited is
reachable it first looks again a few times (the computer's turn, an animation), then presses Escape (once per state:
Escape may only toggle a menu); when that changes nothing it clicks one of the window's close / back buttons (each once
per state, Back / Close / Cancel first, even if already tried), and stops when none is left. A confirmation box is
answered with Cancel, so e.g. the battle's "start combat" question needs `--ui-sweep-skip=ButtonCancel` to go on.
The sweep explores depth first and does not navigate back into a window it left, so a big screen is best covered
by several runs with `--ui-sweep-only` / `--ui-sweep-skip` (e.g. skip the hero screen when sweeping the map).

Each run appends the keys it is about to click to `OUT/visited.txt`, so a run that ends early (a Quit button, a
crash, the timeout) is followed by another one on the same `OUT` that goes on with the rest; `sweep.sh` repeats
until `OUT/done.txt` appears (written when a run ran out of controls, not when it stopped at `--ui-sweep-max`) or a
run makes no progress (`--runs`, default 4). Delete `OUT` to start over. Each click is logged as `[SWEEP] NNN click …`
in `OUT/run.log`, with the stack trace of any error after it.

The game runs with its own user folder `OUT/appdata` (APPDATA / XDG_DATA_HOME), seeded once from the real one's
profiles and settings: options, profiles and saves the sweep changes never touch the player's.

## Switches (game, after `--`)

`--ui-sweep=OUT` (enables it), `--ui-sweep-after=S` (start delay after start-up, default 10; give the map / town
time to load), `--ui-sweep-wait=S` (per click, default 1), `--ui-sweep-max=N` (clicks per run, default 150),
`--ui-sweep-skip=REGEX` (keys or labels never clicked), `--ui-sweep-only=REGEX` (only keys matching are targets),
`--ui-sweep-verbose` (logs the visible-node changes of each click and the buttons a modal window covers). Any other
start-up switch (`--adventure=`, `--town-open`, `--town-goto=`, `--combat-vs-ai=`, `--adventure-open=`, timed
`--click=` …) sets up the screen first.

The sweep only single-clicks; double clicks and drags are checked with the timed `--dblclick=` / `--press=` /
`--move=` switches (`game/src/Ui/DevArgs.cs`).
