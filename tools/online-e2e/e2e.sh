#!/usr/bin/env bash
# Online end-to-end check with two real game instances (docs/MULTIPLAYER.md "Online end-to-end checks"): instance A
# and instance B each run their UI script (tools/online-e2e/scripts/<case>.A.txt / .B.txt) through the screens against
# the online server, side by side; then the `hash` lines both printed at the end must be equal and no script may fail.
#
# Usage: tools/online-e2e/e2e.sh [--target stock|mmh55] [--server URL] [--timeout S] [--map REGEX] CASE OUT [extra game switches...]
#   CASE: duel | triple | adventure | adventure-rmg | adventure-user | load | pvp | ally | soak2 | soak3  (scripts/CASE.A.txt,
#     CASE.B.txt, and CASE.C.txt / CASE.D.txt for a third / fourth player; @DAYS@ in a script = $H5_E2E_DAYS, default 8)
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
A=e2eA$TAG; B=e2eB$TAG; C=e2eC$TAG; D=e2eD$TAG
# The scripts name the other players through @A@ / @B@ / @C@ / @D@: substituted here.
OUTW=$(cd "$OUT" && (pwd -W 2>/dev/null || pwd))
SIDES=()
for s in A B C D; do
  [ -f "$HERE/scripts/$CASE.$s.txt" ] || continue
  SIDES+=("$s")
  sed -e "s/@A@/$A/g" -e "s/@B@/$B/g" -e "s/@C@/$C/g" -e "s/@D@/$D/g" -e "s|@OUT@|$OUTW|g" -e "s|@MAP@|$MAP|g" \
      -e "s|@DAYS@|${H5_E2E_DAYS:-8}|g" "$HERE/scripts/$CASE.$s.txt" > "$OUT/$CASE.$s.txt"
done
COMMON=("--online-server=$SERVER" "$@")
case "$CASE" in pvp*) COMMON+=("--dev-start-adjacent") ;; esac
if [ ${#SIDES[@]} -eq 1 ]; then
  # a one-instance case (e.g. login401)
  "$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "$A" "$OUT/$CASE.A.txt" "${COMMON[@]}"; RA=$?
  [ $RA -eq 0 ] && { echo "[e2e] $CASE PASS"; exit 0; }; echo "[e2e] $CASE FAIL"; exit 1
fi
# Instance A first (it creates the room), the others after it, side by side (C, D: three- and four-player cases).
declare -A PID RC NAME
for s in "${SIDES[@]}"; do
  NAME[$s]=e2e$s$TAG
  "$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "${NAME[$s]}" "$OUT/$CASE.$s.txt" "${COMMON[@]}" & PID[$s]=$!
  sleep 5
done
# one side failing stops the others (they would only wait for the failed side until their own timeouts)
stop() { powershell.exe -NoProfile -Command "Get-CimInstance Win32_Process | Where-Object { \$_.CommandLine -match '--name=$1([^0-9]|\$)' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }" >/dev/null 2>&1; }
left=${#SIDES[@]}
while [ $left -gt 0 ]; do
  for s in "${SIDES[@]}"; do
    [ -n "${RC[$s]:-}" ] && continue
    kill -0 ${PID[$s]} 2>/dev/null && continue
    wait ${PID[$s]}; RC[$s]=$?; left=$((left - 1))
    if [ ${RC[$s]} -ne 0 ]; then
      for o in "${SIDES[@]}"; do [ -z "${RC[$o]:-}" ] && { echo "[e2e] ${NAME[$s]} failed: stopping ${NAME[$o]}"; stop "${NAME[$o]}"; }; done
    fi
  done
  sleep 2
done
# every `hash` line, in order: the shared state at each check point (a duel's end; an adventure's start, battle and end).
# A side that left the game early (its script says so) is compared on the lines it has: a prefix of the others'.
FIRST=${SIDES[0]}; H1=$(grep -o "\[UISCRIPT\] hash .*" "$OUT/${NAME[$FIRST]}.log" | tr -d '\r')
OK=1
for s in "${SIDES[@]}"; do
  echo "[e2e] $CASE: $s (${NAME[$s]}) exit ${RC[$s]}"
  [ ${RC[$s]} -eq 0 ] || OK=0
  H=$(grep -o "\[UISCRIPT\] hash .*" "$OUT/${NAME[$s]}.log" | tr -d '\r')
  [ -n "$H" ] || { OK=0; echo "[e2e] $s printed no hash lines"; continue; }
  case "$H1" in "$H"*) ;; *) case "$H" in "$H1"*) ;; *) OK=0; echo "[e2e] $s's hash lines differ from $FIRST's:"; diff <(echo "$H1") <(echo "$H") | head -10 ;; esac ;; esac
done
[ $OK -eq 1 ] && { echo "[e2e] $CASE PASS"; exit 0; }
echo "[e2e] $CASE FAIL"; exit 1
