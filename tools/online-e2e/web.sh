#!/usr/bin/env bash
# Online end-to-end check, browser side (docs/MULTIPLAYER.md "Online end-to-end checks"): a desktop instance runs
# scripts/CASE.A.txt (creates the room), the web build in headless Chromium (tools/web/harness/smoke.mjs online-e2e)
# runs scripts/CASE.B.txt (joins it); both must finish and print the same last `hash` line.
# Usage: tools/online-e2e/web.sh [--server URL] [--timeout S] DIST INSTALL CASE OUT
#   DIST: a web build (tools/web/build.sh --out DIST); INSTALL: the game folder the page is given.
set -u
HERE=$(cd "$(dirname "$0")" && pwd)
SERVER=https://h5reborn.int.rowansserver.com; TIMEOUT=3600; TARGET=mmh55
while [ $# -gt 0 ]; do
  case "$1" in
    --server) SERVER="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    --target) TARGET="$2"; shift 2 ;;
    *) break ;;
  esac
done
[ $# -ge 4 ] || { sed -n '2,7p' "$0"; exit 2; }
DIST=$1; INSTALL=$2; CASE=$3; OUT=$4
mkdir -p "$OUT"
A=e2eA$$; B=e2eWeb$$
OUTW=$(cd "$OUT" && (pwd -W 2>/dev/null || pwd))
for s in A B; do sed -e "s/@A@/$A/g" -e "s/@B@/$B/g" -e "s|@OUT@|$OUTW|g" "$HERE/scripts/$CASE.$s.txt" > "$OUT/$CASE.$s.txt"; done
# the browser cannot write screenshots to the host's folders: its `shot` lines are dropped
sed -i '/^shot /d' "$OUT/$CASE.B.txt"
# a battle with the software-rendered page (SwiftShader) runs at the page's pace: far longer than between two desktops
sed -i 's/^ended [0-9]*/ended 3000/' "$OUT/$CASE.A.txt" "$OUT/$CASE.B.txt"
# a fresh browser profile starts with the "Enter profile name" box: its OK first
sed -i '1i screen MainMenu 300\nclick okedit= 120\nsleep 2' "$OUT/$CASE.B.txt"
"$HERE/run.sh" --timeout "$TIMEOUT" --target "$TARGET" "$OUT" "$A" "$OUT/$CASE.A.txt" "--online-server=$SERVER" & PA=$!
sleep 5
node "$HERE/../web/harness/smoke.mjs" "$DIST" --install "$INSTALL" --out "$OUT/web" --only online-e2e --timeout "$TIMEOUT" \
  --e2e-script "$OUT/$CASE.B.txt" --e2e-name "$B" --online-server "$SERVER" > "$OUT/web.log" 2>&1; RB=$?
# a failed browser side stops the desktop one (it would wait for its partner until the timeout)
if [ $RB -ne 0 ] && kill -0 $PA 2>/dev/null; then
  echo "[e2e-web] browser failed ($RB): stopping $A"
  powershell -NoProfile -Command "Get-CimInstance Win32_Process | Where-Object { \$_.CommandLine -match '--name=$A([^0-9]|\$)' } | ForEach-Object { Stop-Process -Id \$_.ProcessId -Force -ErrorAction SilentlyContinue }" >/dev/null 2>&1
fi
wait $PA; RA=$?
HA=$(grep -o "\[UISCRIPT\] hash .*" "$OUT/$A.log" | tail -1)
HB=$(grep -ho "\[UISCRIPT\] hash .*" "$OUT/web.log" "$OUT"/web/*.log 2>/dev/null | tail -1)
echo "[e2e-web] $CASE: desktop exit $RA, browser exit $RB"
echo "[e2e-web] A $HA"; echo "[e2e-web] B $HB"
if [ $RA -eq 0 ] && [ $RB -eq 0 ] && [ -n "$HA" ] && [ "$HA" = "$HB" ]; then echo "[e2e-web] $CASE PASS"; exit 0; fi
echo "[e2e-web] $CASE FAIL"; exit 1
