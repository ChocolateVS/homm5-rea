#!/usr/bin/env bash
# The full suite of one exact commit on THIS PC: the local twin of tools/remote/test.sh (which calls it by itself when
# the PC is free before the server; docs/AGENT_RULES.md "Remote verification").
#   tools/dev/full.sh [REV|--dirty] [--stock|--mmh|--both] [--filter X] [--results DIR] [--no-game] [--env K=V] [--try] [--wait S]
#     REV / --dirty / --stock / --mmh / --both / --filter / --results / --no-game / --env   as tools/remote/test.sh
#     --try      give up at once (exit 76) when the PC has no room now, instead of waiting for it
#     --wait S   wait at most S seconds for room (default 14400), then exit 75
#     --status   only say whether a run could start now
# What runs: REV is checked out clean into a pool worktree (G:/H5Reborn-wt/_full<N>: nothing of your worktree's
# uncommitted files unless --dirty, bin/obj kept from the run before, so the build is incremental), then
# tools/remote/server/in-test.sh, the file the server's containers run: `dotnet build H5Reborn.sln` + game/H5Reborn.csproj
# once, every test project of the solution per data set (5 test processes at a time over both sets), a failed test
# once more alone, the same RESULT lines. Windows binaries and the PC's full installs instead of the Linux container.
# Room: one run at a time on the PC (H5_FULL_SLOTS), H5_FULL_MIN_FREE_GB (7) of free RAM, one heavy.sh slot (taken
# here: do not wrap this in heavy.sh). (Below-normal priority was tried for the run: its git checkout then crawled.)
# Exit code: 0 all passed, 1 failures, 75 no room within --wait, 76 no room now (--try).
set -uo pipefail
# Many helpers build at once on this PC: reused MSBuild nodes stay ~100 MB each and pile up (66 = 7 GB on 2026-12-15).
export MSBUILDDISABLENODEREUSE=1
main() {   # one function: bash has parsed all of it before running, so editing this file mid-run is harmless
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
. "$HERE/../remote/lib.sh"
LOCKS=${H5_LOCKS:-/g/H5Reborn-locks}; HEAVY=${H5_HEAVY:-$LOCKS/heavy.sh}
SLOTS=${H5_FULL_SLOTS:-1}; MIN_FREE_GB=${H5_FULL_MIN_FREE_GB:-7}
MMH_DIR=${H5_MMH_DIR:-"G:/HoMM 5 - Tribes of the East (5.5)"}
freegb() { powershell.exe -NoProfile -Command '[int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1MB)' 2>/dev/null </dev/null | tr -d '\r'; }

# ---- the run itself (second pass, under the full slot and a heavy.sh slot): H5_FULL_INNER = "N SHA" ----
inner() {
  local n=${H5_FULL_INNER%% *} sha=${H5_FULL_INNER#* } wt out s rc fail=0 t0
  if [ -n "${H5_FULL_ON_START:-}" ]; then on_start() { eval "$H5_FULL_ON_START"; }; on_start || return $?; fi
  t0=$(date +%s)
  # No fsmonitor daemon for the pool worktree: started from a background shell, the checkout waited on it for good.
  export GIT_CONFIG_COUNT=1 GIT_CONFIG_KEY_0=core.fsmonitor GIT_CONFIG_VALUE_0=false
  wt=$("$HERE/wt.sh" "_full$n" "$sha" --discard) || { echo "local test: could not check out $sha into the pool worktree _full$n" >&2; return 1; }
  [ "$(git -C "$wt" rev-parse HEAD)" = "$sha" ] && [ -z "$(git -C "$wt" status --porcelain)" ] || { echo "local test: $wt is not a clean checkout of $sha" >&2; return 1; }
  out="$wt/obj/h5ci-full"; rm -rf "$out"; mkdir -p "$out"
  ( export H5CI_LOCAL=1 H5CI_WORK="$wt" H5CI_OUT="$out" H5CI_SETS="$SETS" H5CI_FILTER="$FILTER" H5CI_TEST_JOBS="${H5_FULL_JOBS:-5}" H5CI_POOL=all
    export H5CI_DIR_stock="${H5_STOCK_DIR:-}" H5CI_DIR_mmh="$MMH_DIR"
    for e in "${ENVS[@]}"; do export "$e"; done
    bash "$HERE/../remote/server/in-test.sh" 2>&1 ) || fail=1
  if [ -n "$RESULTS" ]; then
    for s in $SETS; do mkdir -p "$RESULTS/$s"; for f in results.txt summary.json build.log test.log; do cp "$out/$s/$f" "$RESULTS/$s/" 2>/dev/null; done; done
  fi
  echo "local test: $([ $fail = 0 ] && echo PASS || echo FAIL) ($SETS; $(( $(date +%s) - t0 )) s)"
  return $fail
}

# ---- room: a full slot (one run a slot, its own pool worktree), enough free RAM, a free heavy.sh slot ----
GOT=""
trap '[ -n "$GOT" ] && rm -rf "$GOT"' EXIT
trap 'exit 130' INT TERM HUP
heavy_free() { # a heavy.sh slot is free and nobody else waits for one
  local i d op n=${H5_HEAVY_SLOTS:-4} w
  for w in "$LOCKS"/wait/*; do [ -e "$w" ] && kill -0 "${w##*-}" 2>/dev/null && return 1; done
  for i in $(seq 1 "$n"); do
    d="$LOCKS/slot$i"; [ -d "$d" ] || return 0
    op=$(cut -d" " -f1 "$d/owner" 2>/dev/null); [ -n "$op" ] && ! kill -0 "$op" 2>/dev/null && return 0
  done
  return 1
}
WHY=""
room() { # -> 0 with GOT = our slot folder, N = its number; 1 with WHY
  local i d op f
  if [ -x "$HEAVY" ] && ! heavy_free; then WHY="every heavy.sh slot is taken"; return 1; fi
  for i in $(seq 1 "$SLOTS"); do
    d="$LOCKS/full$i"
    if [ -d "$d" ]; then op=$(cut -d" " -f1 "$d/owner" 2>/dev/null); [ -n "$op" ] && ! kill -0 "$op" 2>/dev/null && rm -rf "$d"; fi
    if mkdir "$d" 2>/dev/null; then GOT=$d; N=$i; echo "$$ $(date) $H5R_SHA" > "$d/owner"; break; fi
  done
  [ -n "$GOT" ] || { WHY="a full run is going ($(cut -d' ' -f8- "$LOCKS"/full*/owner 2>/dev/null | paste -sd' '))"; return 1; }
  f=$(freegb)
  if [ -n "$f" ] && [ "$f" -lt "$MIN_FREE_GB" ]; then rm -rf "$GOT"; GOT=""; WHY="$f GB of RAM free, $MIN_FREE_GB wanted"; return 1; fi
  return 0
}

REV=HEAD SETS="stock mmh" FILTER="" RESULTS="" ENVS=() TRY=0 WAIT_S=14400 STATUS=0 ORIG=("$@")
while [ $# -gt 0 ]; do
  case "$1" in
    --stock) SETS=stock; shift ;; --mmh|--mmh55) SETS=mmh; shift ;; --both) SETS="stock mmh"; shift ;;
    --filter) FILTER=$2; shift 2 ;; --results) RESULTS=$2; shift 2 ;; --no-game) export H5CI_BUILD_GAME=0; shift ;;
    --dirty) REV=--dirty; shift ;; --env) ENVS+=("$2"); shift 2 ;; --try) TRY=1; shift ;; --wait) WAIT_S=$2; shift 2 ;;
    --status) STATUS=1; shift ;; --mem) shift 2 ;; --parallel) shift ;;
    -h|--help) sed -n '2,17p' "$0"; exit 0 ;;
    -*) echo "unknown argument: $1" >&2; exit 2 ;;
    *) REV=$1; shift ;;
  esac
done
if [ -n "${H5_FULL_INNER:-}" ]; then RESULTS=${H5_FULL_RESULTS:-}; inner; exit $?; fi

if [ $STATUS = 1 ]; then H5R_SHA=""; mkdir -p "$LOCKS"; if room; then echo "local: free"; exit 0; else echo "local: busy ($WHY)"; exit 76; fi; fi
cd "$(git rev-parse --show-toplevel)" || exit 2
[ -n "$RESULTS" ] && { mkdir -p "$RESULTS" && RESULTS="$(cd "$RESULTS" && pwd)"; }
h5r_resolve "$REV" || exit 2
SHA=$H5R_REV
# --dirty: the snapshot tree as a commit of its own (no ref points at it), so the pool worktree can check it out.
[ "$REV" = --dirty ] && SHA=$(git commit-tree "$H5R_REV" -p HEAD -m "full.sh --dirty snapshot of $(git rev-parse --short HEAD)")

mkdir -p "$LOCKS"
T0=$(date +%s); SAID=""
until room; do
  [ $TRY = 1 ] && { echo "local test: no room now ($WHY)"; exit 76; }
  [ $(( $(date +%s) - T0 )) -ge "$WAIT_S" ] && { echo "local test: no room on this PC within $WAIT_S s ($WHY)"; exit 75; }
  [ "$WHY" != "$SAID" ] && { echo "local test: waiting for room on this PC: $WHY"; SAID=$WHY; }
  sleep 15
done
echo "local test of ${H5_FULL_LABEL:-$H5R_SHA} on this PC ($SETS${FILTER:+; filter $FILTER}; pool worktree _full$N)"
export H5_FULL_INNER="$N $SHA" H5_FULL_RESULTS="$RESULTS"
RC=0
if [ -x "$HEAVY" ]; then "$HEAVY" bash "$HERE/full.sh" "${ORIG[@]}" || RC=$?; else bash "$HERE/full.sh" "${ORIG[@]}" || RC=$?; fi
exit $RC
}
main "$@"; exit $?
