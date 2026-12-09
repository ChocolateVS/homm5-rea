#!/usr/bin/env bash
# One game instance driven by a UI script (game/src/Dev/UiScript.cs, `--ui-script=`), off-screen and silent through the
# hidden-desktop launcher, with its own user data folder (OUT/NAME.appdata as H5_USERDATA; seeded, read-only, from the real one's profiles and video
# settings, never its net_settings.json), its own player name (`--name=NAME`) and log OUT/NAME.log.
#
# Usage: tools/online-e2e/run.sh [--target stock|mmh55] [--timeout S] OUT NAME SCRIPT [game switches...]
# Exit code: the script's (0 done, 3 a failed step, 124 timeout). Used by tools/online-e2e/e2e.sh.
# Env: GODOT (default the main checkout's 4.7.2 console exe), H5_E2E_PROJECT (default <repo>/game),
#      H5_E2E_WRAP (a command put in front, e.g. /g/H5Reborn-locks/heavy.sh on a shared PC).
set -u
REPO=$(cd "$(dirname "$0")/../.." && pwd)
TARGET=mmh55; TIMEOUT=900
while [ $# -gt 0 ]; do
  case "$1" in
    --target) TARGET="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    *) break ;;
  esac
done
[ $# -ge 3 ] || { sed -n '2,9p' "$0"; exit 2; }
OUT=$(mkdir -p "$1" && cd "$1" && (pwd -W 2>/dev/null || pwd)); NAME=$2; SCRIPT=$3; shift 3
GODOT=${GODOT:-G:/H5Reborn/tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe}
PROJECT=${H5_E2E_PROJECT:-$REPO/game}
APPD="$OUT/$NAME.appdata"
if [ ! -d "$APPD" ]; then
  mkdir -p "$APPD/Godot/app_userdata/H5Reborn"
  REAL="${APPDATA:-}/Godot/app_userdata/H5Reborn"
  for f in profiles video.cfg launcher.cfg; do
    [ -e "$REAL/$f" ] && cp -r "$REAL/$f" "$APPD/Godot/app_userdata/H5Reborn/"
  done
fi
H5_USERDATA="$APPD" ${H5_E2E_WRAP:-} "$REPO/tools/hidden-desktop/run.sh" --timeout "$TIMEOUT" "$GODOT" --path "$PROJECT" \
  --position -32000,-32000 --window-size=1920x1080 --audio-driver Dummy -- "--target=$TARGET" --skip-intro "--name=$NAME" \
  "--ui-script=$SCRIPT" "--ui-script-fail-shot=$OUT/$NAME.fail.png" "$@" > "$OUT/$NAME.log" 2>&1
rc=$?
echo "[e2e] $NAME exit $rc ($(grep -c 'UISCRIPT' "$OUT/$NAME.log") script lines; log $OUT/$NAME.log)"
grep -E "\[UISCRIPT\] (FAIL|hash|done)" "$OUT/$NAME.log"
exit $rc
