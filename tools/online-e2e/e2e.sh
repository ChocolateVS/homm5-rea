#!/usr/bin/env bash
# Online end-to-end check with two real game instances (docs/MULTIPLAYER.md "Online end-to-end checks"): instance A
# and instance B each run their UI script (tools/online-e2e/scripts/<case>.A.txt / .B.txt) through the screens against
# the online server, side by side; then the `hash` lines both printed at the end must be equal and no script may fail.
#
# Usage: tools/online-e2e/e2e.sh [--target stock|mmh55] [--server URL] [--timeout S] [--map REGEX] CASE OUT [extra game switches...]
#   CASE: duel | triple | adventure | adventure-rmg | adventure-user | load | pvp | ally  (scripts/CASE.A.txt, scripts/CASE.B.txt)
#   --map: the adventure cases' map row on the set-up screen (a regex on the row's cells, @MAP@ in the scripts).
#   --server: the online server (default the hosted LAN one; the instance matching the target's data is used);
#     `local[:PORT]` starts this checkout's dedicated server (src/H5.Server, built if needed; default port 27745) on
#     127.0.0.1 with the target's install (H5_E2E_GAME_DIR overrides) and saves under OUT/server-saves, stopped at the end.
#   CASE pvp: the instances also get --dev-start-adjacent (the room places B's hero next to A's: a battle between the players).
# Each instance has its own user folder and name (A = "e2eA<pid>", B = "e2eB<pid>": unique room names on a shared server).
# Env: as run.sh (H5_E2E_WRAP=/g/H5Reborn-locks/heavy.sh on the shared PC).
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
TARGET=mmh55; SERVER=https://h5reborn.int.rowansserver.com; TIMEOUT=3600; MAP='^Duel'
while [ $# -gt 0 ]; do
  case "$1" in
    --target) TARGET="$2"; shift 2 ;;
    --server) SERVER="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    --map) MAP="$2"; shift 2 ;;
    *) break ;;
  esac
done
[ $# -ge 2 ] || { sed -n '2,12p' "$0"; exit 2; }
CASE=$1; OUT=$2; shift 2
mkdir -p "$OUT"
REPO=$(cd "$HERE/../.." && pwd)
SERVER_PID=
if [[ "$SERVER" == local* ]]; then
  PORT=${SERVER#local}; PORT=${PORT#:}; PORT=${PORT:-27745}
  if [ "$TARGET" = stock ]; then GD=${H5_E2E_GAME_DIR:-G:/HoMM 5 - Tribes of the East}; else GD=${H5_E2E_GAME_DIR:-G:/HoMM 5 - Tribes of the East (5.5)}; fi
  DLL="$REPO/src/H5.Server/bin/Debug/net8.0/h5server.dll"
  dotnet build "$REPO/src/H5.Server" -v q -nologo > "$OUT/server-build.log" 2>&1 || { echo "[e2e] server build failed ($OUT/server-build.log)"; exit 1; }
  mkdir -p "$OUT/server-saves"
  dotnet "$DLL" --port "$PORT" --bind 127.0.0.1 --no-lan --name e2e-local --game-dir "$GD" --save-dir "$(cd "$OUT/server-saves" && (pwd -W 2>/dev/null || pwd))" > "$OUT/server.log" 2>&1 & SERVER_PID=$!
  trap '[ -n "$SERVER_PID" ] && kill $SERVER_PID 2>/dev/null' EXIT
  for i in $(seq 1 60); do grep -q "listening on tcp" "$OUT/server.log" 2>/dev/null && break; sleep 1; done
  grep -q "listening on tcp" "$OUT/server.log" || { echo "[e2e] local server did not start ($OUT/server.log)"; exit 1; }
  SERVER="ws://127.0.0.1:$PORT/"
  echo "[e2e] local server $SERVER (pid $SERVER_PID, log $OUT/server.log)"
fi
TAG=$$
A=e2eA$TAG; B=e2eB$TAG
# The scripts name the other player through @A@ / @B@: substituted here.
OUTW=$(cd "$OUT" && (pwd -W 2>/dev/null || pwd))
for s in A B; do
  [ -f "$HERE/scripts/$CASE.$s.txt" ] && sed -e "s/@A@/$A/g" -e "s/@B@/$B/g" -e "s|@OUT@|$OUTW|g" -e "s|@MAP@|$MAP|g" "$HERE/scripts/$CASE.$s.txt" > "$OUT/$CASE.$s.txt"
done
COMMON=("--online-server=$SERVER" "$@")
case "$CASE" in pvp*) COMMON+=("--dev-start-adjacent") ;; esac
if [ ! -f "$OUT/$CASE.B.txt" ]; then
  # a one-instance case (e.g. login401)
  "$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "$A" "$OUT/$CASE.A.txt" "${COMMON[@]}"; RA=$?
  [ $RA -eq 0 ] && { echo "[e2e] $CASE PASS"; exit 0; }; echo "[e2e] $CASE FAIL"; exit 1
fi
"$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "$A" "$OUT/$CASE.A.txt" "${COMMON[@]}" & PA=$!
sleep 5
"$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "$B" "$OUT/$CASE.B.txt" "${COMMON[@]}" & PB=$!
# one side failing stops the other (it would only wait for the failed side until its own timeouts)
stop() { powershell.exe -NoProfile -Command "Get-CimInstance Win32_Process | Where-Object { \$_.CommandLine -match '--name=$1([^0-9]|\$)' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }" >/dev/null 2>&1; }
RA=; RB=
while [ -z "$RA" ] || [ -z "$RB" ]; do
  if [ -z "$RA" ] && ! kill -0 $PA 2>/dev/null; then wait $PA; RA=$?; [ $RA -ne 0 ] && [ -z "$RB" ] && { echo "[e2e] $A failed: stopping $B"; stop "$B"; }; fi
  if [ -z "$RB" ] && ! kill -0 $PB 2>/dev/null; then wait $PB; RB=$?; [ $RB -ne 0 ] && [ -z "$RA" ] && { echo "[e2e] $B failed: stopping $A"; stop "$A"; }; fi
  sleep 2
done
# every `hash` line, in order: the shared state at each check point (a duel's end; an adventure's start, battle and end)
HA=$(grep -o "\[UISCRIPT\] hash .*" "$OUT/$A.log" | tr -d '\r'); HB=$(grep -o "\[UISCRIPT\] hash .*" "$OUT/$B.log" | tr -d '\r')
echo "[e2e] $CASE: A exit $RA, B exit $RB"
echo "[e2e] A:"; echo "$HA"; echo "[e2e] B:"; echo "$HB"
# The state part of the hash lines (side-specific words such as "desync=False" are the same on both when it works).
if [ $RA -eq 0 ] && [ $RB -eq 0 ] && [ -n "$HA" ] && [ "$HA" = "$HB" ]; then echo "[e2e] $CASE PASS"; exit 0; fi
echo "[e2e] $CASE FAIL"; exit 1
