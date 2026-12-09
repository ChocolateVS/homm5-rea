#!/usr/bin/env bash
# "Click every control" UI sweep (docs/UI_SWEEP.md). Runs the game off-screen and silent through the hidden-desktop
# launcher with `--ui-sweep=OUTDIR` plus the given game switches (which set up the screen to sweep), again and again
# until every reachable control was clicked (a Quit button or a crash ends a run; the next run goes on with the
# controls not yet visited), then prints the rows that need a look.
#
# Usage: tools/ui-sweep/sweep.sh [--target stock|mmh55] [--runs N] [--timeout S] OUTDIR [game switches...]
#   e.g. tools/ui-sweep/sweep.sh --target mmh55 out/menu --skip-intro
#        tools/ui-sweep/sweep.sh out/adv --adventure=Maps/SingleMissions/... --ui-sweep-skip='EndTurn|Quit'
# The game runs with its own user data folder (OUTDIR/appdata, seeded from the real one's profiles), so options,
# profiles and saves the sweep touches never change the player's.
# Env: GODOT (default the repo's 4.7.2 console exe), H5_SWEEP_PROJECT (default <repo>/game), H5_SWEEP_MAX_MB (a run
# whose Godot grows past it is killed, default 3000: the PC is shared; a run that hits it is worth a look as a leak).
set -u
REPO=$(cd "$(dirname "$0")/../.." && pwd)
TARGET=""; RUNS=4; TIMEOUT=300; MAXMB=${H5_SWEEP_MAX_MB:-3000}
while [ $# -gt 0 ]; do
  case "$1" in
    --target) TARGET="$2"; shift 2 ;;
    --runs) RUNS="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    *) break ;;
  esac
done
[ $# -ge 1 ] || { sed -n '2,12p' "$0"; exit 2; }
OUT=$(mkdir -p "$1" && cd "$1" && pwd -W 2>/dev/null || (cd "$1" && pwd)); shift
GODOT=${GODOT:-$REPO/tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe}
PROJECT=${H5_SWEEP_PROJECT:-$REPO/game}
TARGS=(); [ -n "$TARGET" ] && TARGS=("--target=$TARGET")

# Own user data: Godot's user:// is under %APPDATA% on Windows ($XDG_DATA_HOME elsewhere).
APPD="$OUT/appdata"
if [ ! -d "$APPD" ]; then
  mkdir -p "$APPD/Godot/app_userdata/H5Reborn"
  REAL="${APPDATA:-}/Godot/app_userdata/H5Reborn"
  for f in profiles net_settings.json player_name.txt video.cfg launcher.cfg; do
    [ -e "$REAL/$f" ] && cp -r "$REAL/$f" "$APPD/Godot/app_userdata/H5Reborn/"
  done
fi

for run in $(seq 1 "$RUNS"); do
  [ -f "$OUT/done.txt" ] && break
  before=$(cat "$OUT/visited.txt" 2>/dev/null | wc -l)
  echo "[sweep] run $run ($before visited)"
  # Memory guard (Windows): kills this run's Godot once its working set passes MAXMB.
  guard=""
  if command -v powershell.exe >/dev/null 2>&1; then
    powershell.exe -NoProfile -Command "while (\$true) { Get-CimInstance Win32_Process -Filter \"Name like 'Godot%'\" | Where-Object { \$_.CommandLine -like '*--ui-sweep=$OUT*' } | ForEach-Object { \$g = Get-Process -Id \$_.ProcessId -ErrorAction SilentlyContinue; if (\$g -and \$g.WorkingSet64 -gt ${MAXMB}MB) { Write-Output \"[sweep] memory guard: killed pid \$(\$_.ProcessId) at \$([int](\$g.WorkingSet64/1MB)) MB\"; Stop-Process -Id \$_.ProcessId -Force } }; Start-Sleep 3 }" \
      >> "$OUT/run.log" 2>&1 &
    guard=$!
  fi
  APPDATA="$APPD" XDG_DATA_HOME="$APPD" "$REPO/tools/hidden-desktop/run.sh" --timeout "$TIMEOUT" "$GODOT" --path "$PROJECT" \
    --position -32000,-32000 --window-size=1920x1080 --audio-driver Dummy -- "${TARGS[@]}" "--ui-sweep=$OUT" "$@" \
    >> "$OUT/run.log" 2>&1
  [ -n "$guard" ] && kill "$guard" 2>/dev/null
  grep -q "memory guard: killed" "$OUT/run.log" && { echo "[sweep] stopped: a run passed ${MAXMB} MB (see run.log)"; break; }
  after=$(cat "$OUT/visited.txt" 2>/dev/null | wc -l)
  # A run that clicked nothing new (the screen never came up, or the same click ends every run) ends the sweep.
  [ "$after" -le "$before" ] && { echo "[sweep] no progress in run $run"; break; }
done

echo "[sweep] verdicts:"; cut -f2 "$OUT/sweep.tsv" 2>/dev/null | sort | uniq -c
echo "[sweep] rows to look at (screenshots $OUT/NNN.jpg):"
awk -F'\t' '$2 != "CHANGED"' "$OUT/sweep.tsv" 2>/dev/null
grep -E "Unhandled exception|System\.[A-Za-z]*Exception" "$OUT/run.log" | sort | uniq -c | sort -rn | head -20
