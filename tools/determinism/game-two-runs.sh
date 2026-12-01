#!/bin/sh
# Opt-in regression check: plays the same adventure autoplay twice in the real game (Godot, on the hidden desktop,
# both runs side by side) and compares the per-command state hashes. Identical arguments must give identical runs.
#   tools/determinism/game-two-runs.sh [GAME_DIR] [MAP] [DAYS] [SEED]
# GAME_DIR defaults to $H5_GAME_DIR (else the game's own lookup), MAP A2M1, DAYS 7, SEED 1.
# Env: GODOT (the Godot .NET console exe; default tools/godot/...), OUT (log dir; default a temp dir),
# EXTRA (more game args).
# The map scripts get one segment per command (--adventure-script-clock=1): in the exe (and in a normal game) they
# run on real time, 200 ms per segment, so where a script's change falls between two commands depends on the frame
# timing (docs/mmh55/SCRIPTS.md §3). Exit 0 = the runs match.
set -u
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
GAME_DIR=${1:-${H5_GAME_DIR:-}}
MAP=${2:-A2M1}; DAYS=${3:-7}; SEED=${4:-1}
GODOT=${GODOT:-$ROOT/tools/godot/Godot_v4.7.2-stable_mono_win64/Godot_v4.7.2-stable_mono_win64_console.exe}
OUT=${OUT:-$(mktemp -d)}
mkdir -p "$OUT"
[ -f "$GODOT" ] || { echo "game-two-runs: no Godot at $GODOT (set GODOT)"; exit 2; }
[ -n "$GAME_DIR" ] && export H5_GAME_DIR="$GAME_DIR"
ARGS="--adventure=$MAP --adventure-seed=$SEED --adventure-autoplay --adventure-days=$DAYS --adventure-quit-when-done --adventure-trace-hash --adventure-script-clock=1 ${EXTRA:-}"
run() {
  "$ROOT/tools/hidden-desktop/run.sh" --timeout 1800 "$GODOT" --path "$ROOT/game" --position -32000,-32000 --window-size=1920x1080 \
    --audio-driver Dummy -- $ARGS > "$OUT/run$1.log" 2>&1
}
run 1 & P1=$!
run 2 & P2=$!
wait $P1; wait $P2
for i in 1 2; do grep -a "\[H5\] adv step \|\[H5\] adventure autoplay finished" "$OUT/run$i.log" | tr -d '\r' > "$OUT/run$i.steps"; done
N=$(grep -c "adv step" "$OUT/run1.steps")
if ! grep -q "autoplay finished" "$OUT/run1.steps" || ! grep -q "autoplay finished" "$OUT/run2.steps"; then
  echo "game-two-runs: a run did not finish (logs in $OUT)"; exit 2
fi
if cmp -s "$OUT/run1.steps" "$OUT/run2.steps"; then
  echo "game-two-runs: match ($N commands, $(grep -h "autoplay finished" "$OUT/run1.steps"))"; exit 0
fi
echo "game-two-runs: MISMATCH (logs in $OUT); first difference:"
diff "$OUT/run1.steps" "$OUT/run2.steps" | head -6
exit 1
