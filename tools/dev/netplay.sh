#!/usr/bin/env bash
# Netplay soak (docs/MULTIPLAYER.md "Netplay soak"): real game clients on the hidden desktop against this checkout's own
# dedicated server (src/H5.Server on 127.0.0.1), playing network adventure games for many days through the client's own
# paths, on one or both data sets. Each case is a tools/online-e2e/e2e.sh case (scripts/CASE.{A,B,C}.txt):
#   soak2  two players: soak bot on both sides (moves, neutral battles, builds, hires, level-ups incl. ones gained in the
#          other player's turn, End Turn) for DAYS days; chat both ways; B's connection dropped mid-turn and resumed;
#          a save ordered on day 4; both leave; the save resumed (B takes its seat) and played two more days
#   soak3  three players: the same bot on all three; C leaves the running game on day 3; A and B play on to DAYS
#   pvp    the two players' heroes start side by side (DevStartAdjacent): the battle between them, then save + resume
#   ally   (MMH 5.5 only) two allied humans: A's hero meets B's (the trade screen), both play on
# Per case it asserts: every script ran to its end (no stall: a day that lasts longer than the soak's bound, or a turn
# that does not end, fails it), the `hash` lines agree across the clients, no client desynced (each client's view is
# checked against the server's on every update), and no exception in any client's or the server's log.
#
# Usage: tools/dev/netplay.sh [--target stock|mmh55|both] [--cases LIST] [--days N] [--timeout S] OUT
#   defaults: --target both, --cases soak2,soak3,pvp,ally, --days 8 (H5_E2E_DAYS), --timeout 10800 per case.
#   Maps: H5_NETPLAY_MAP2 (default '^Duel'), H5_NETPLAY_MAP3 (a map with 3+ player slots, default '^Trefoil'),
#   H5_NETPLAY_MAPALLY (default '^The Suspicion').
# Runs under /g/H5Reborn-locks/heavy.sh (one slot per case) unless H5_NETPLAY_NO_SLOT=1. Exit 0 when every case passed.
set -u
HERE=$(cd "$(dirname "$0")" && pwd); REPO=$(cd "$HERE/../.." && pwd)
TARGETS=both; CASES=soak2,soak3,pvp,ally; DAYS=${H5_E2E_DAYS:-8}; TIMEOUT=10800
while [ $# -gt 0 ]; do
  case "$1" in
    --target) TARGETS="$2"; shift 2 ;;
    --cases) CASES="$2"; shift 2 ;;
    --days) DAYS="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    -*) echo "netplay.sh: unknown option $1" >&2; exit 2 ;;
    *) break ;;
  esac
done
[ $# -eq 1 ] || { sed -n '2,22p' "$0"; exit 2; }
OUT=$1; mkdir -p "$OUT"
[ "$TARGETS" = both ] && TARGETS="mmh55 stock"
WRAP=/g/H5Reborn-locks/heavy.sh; [ "${H5_NETPLAY_NO_SLOT:-0}" = 1 ] || [ ! -x "$WRAP" ] && WRAP=
# exceptions and engine errors in a log (Godot prints C# exceptions as "ERROR: ..."; the server's own lines too)
scan() { grep -HnE "Unhandled exception|[A-Za-z.]+Exception( |:|$)|^ERROR: |USER ERROR|\[advnet\] desync" "$@" 2>/dev/null | grep -vE "OperationCanceledException|TaskCanceledException" | head -20; }
RESULT=0; SUMMARY=()
port=27760
for target in $TARGETS; do
  for case in ${CASES//,/ }; do
    map=${H5_NETPLAY_MAP2:-^Duel}
    case "$case" in
      soak3) map=${H5_NETPLAY_MAP3:-^Trefoil} ;;
      ally) [ "$target" = stock ] && continue; map=${H5_NETPLAY_MAPALLY:-^The Suspicion} ;;
    esac
    out="$OUT/$target-$case"; rm -rf "$out"; mkdir -p "$out"
    port=$((port + 1))
    echo "[netplay] $target $case on '$map' ($DAYS days) -> $out"
    start=$(date +%s)
    H5_E2E_DAYS=$DAYS $WRAP "$REPO/tools/online-e2e/e2e.sh" --target "$target" --server "local:$port" --timeout "$TIMEOUT" \
      --map "$map" "$case" "$out" > "$out/e2e.out" 2>&1; rc=$?
    tail -n 30 "$out/e2e.out" | grep -E "^\[e2e\] .*(PASS|FAIL|exit|differ|failed)" | sed 's/^/  /'
    errs=$(scan "$out"/*.log)
    if [ -n "$errs" ]; then echo "  exceptions / errors in the logs:"; echo "$errs" | sed 's/^/    /'; rc=1; fi
    days=$(grep -ho "hash adventure day=[0-9]*" "$out"/e2e*.log 2>/dev/null | sort -t= -k2 -n | tail -1)
    took=$(( $(date +%s) - start ))
    if [ $rc -eq 0 ]; then st=PASS; else st=FAIL; RESULT=1; fi
    SUMMARY+=("$st $target $case (${took}s, last ${days:-no day line})")
  done
done
echo "[netplay] summary:"; printf '  %s\n' "${SUMMARY[@]}"
exit $RESULT
