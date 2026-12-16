#!/usr/bin/env bash
# The full build + test run of one exact commit, on the build server or on this PC, whichever has room first
# (docs/AGENT_RULES.md "Remote verification").
#   tools/remote/test.sh [REV|--dirty] [--stock|--mmh|--both] [--filter X] [--results DIR] [--no-game] [--where W]
#     REV       the commit to test (default HEAD of this checkout; it need not be pushed);
#     --dirty   HEAD plus the uncommitted changes of tracked files (new files: `git add -N` them first)
#     --stock / --mmh / --both (default)   stock 3.1 data, the MMH 5.5 data, or both (one after the other, one build)
#     --where auto|server|local   (default auto, or $H5_TEST_WHERE) auto: the run joins the server's line and watches
#                     this PC; the first of the two with room runs it (the server when both have). server / local: only there
#     --parallel      (server) both data sets at once, half the CPUs each, a build each (no faster; only for filtered runs)
#     --filter X      `dotnet test --filter X`, e.g. FullyQualifiedName~DeterminismSuite
#     --results DIR   also fetch per data set: results.txt (outcome, assembly, test), summary.json, build.log, test.log
#     --mem MB        (server) memory cap of a test container (default 6000; a filtered run fits in 2500 when the server is short)
#     --env K=V       an environment variable for the test run (repeatable), e.g. H5_SOAK=…
#     --no-game       skip building game/H5Reborn.csproj (the solution is always built)
#     --no-cache      (server) run it even when the server's result cache has these sources (see below)
# Server: sends `git archive REV` (without beta/) to a fresh folder there, builds once in a capped container (.NET SDK
# 8.0.415 + runtime 8.0.21, as on the Windows PCs; NuGet packages are cached in the volume h5ci-nuget) and runs every
# test project of the solution per data set, prints build errors, each test assembly's totals, the failed tests and a
# RESULT line per data set, then removes the folder. One build runs on the server at a time (the CI's and everyone's):
# a second run waits its turn, first come first served. This PC: tools/dev/full.sh, the same steps on a clean checkout
# of REV in a pool worktree, one run at a time. A failed test is run once more alone; one that passes then is
# reported, not failed. Full runs in line are coalesced: a waiting full run whose commit another waiting full run
# contains passes as "covered by <rev>" when that newer one passes (which takes the older one's place in the line); if
# it fails, the covered runs run themselves, first in line. Filtered, --env, --no-cache and --dirty runs never are.
# Server result cache: sources that already passed there (same files, image and game data) are answered at once, also
# while waiting in line; sources that differ from a passed run only in docs/ game/ web/ tools/ beta/ get a short run
# (the build + the test classes that read the checkout), which goes before the full runs in the line. A newer HEAD /
# --dirty run of the same checkout drops this checkout's older one while it still waits (exit 76 there).
# Exit code: 0 all passed, 1 failures, 75 no machine had room in time (or the server ran low on memory during the run),
# 76 superseded by a newer run of the same checkout (server).
set -euo pipefail
HERE="$(dirname "${BASH_SOURCE[0]}")"
. "$HERE/lib.sh"
REV=HEAD NOCACHE="" SETS="stock mmh" FILTER="" RESULTS="" PARALLEL="" ENVS=() MEM="" WHERE="${H5_TEST_WHERE:-auto}" LOCAL=()
while [ $# -gt 0 ]; do
  case "$1" in
    --stock) SETS=stock; LOCAL+=("$1"); shift ;; --mmh|--mmh55) SETS=mmh; LOCAL+=("$1"); shift ;; --both) SETS="stock mmh"; LOCAL+=("$1"); shift ;;
    --filter) FILTER=$2; LOCAL+=("$1" "$2"); shift 2 ;; --results) RESULTS=$2; LOCAL+=("$1" "$2"); shift 2 ;;
    --no-game) export H5CI_BUILD_GAME=0; LOCAL+=("$1"); shift ;;
    --dirty) REV=--dirty; shift ;; --env) ENVS+=(--env "$2"); LOCAL+=("$1" "$2"); shift 2 ;;
    --parallel) PARALLEL=1; shift ;; --mem) MEM=$2; shift 2 ;; --no-cache) NOCACHE=1; shift ;;
    --where) WHERE=$2; shift 2 ;; --server) WHERE=server; shift ;; --local) WHERE=local; shift ;;
    -h|--help) sed -n '2,25p' "$0"; exit 0 ;;
    -*) echo "unknown argument: $1" >&2; exit 2 ;;
    *) REV=$1; shift ;;
  esac
done
case "$WHERE" in auto|server|local) ;; *) echo "--where: auto, server or local" >&2; exit 2 ;; esac
cd "$(git rev-parse --show-toplevel)"
h5r_resolve "$REV"
FULL="$H5R_HERE/../dev/full.sh"
# Options that only mean something on the server keep the run there; so does a machine without the PC's slots.
if [ "$WHERE" = auto ]; then
  { [ -n "$PARALLEL" ] || [ -n "$MEM" ] || [ ! -f "$FULL" ] || [ ! -d "${H5_LOCKS:-/g/H5Reborn-locks}" ]; } && WHERE=server
fi
if [ "$WHERE" != server ]; then
  # The exact tree as a commit for the pool worktree (--dirty: the snapshot, taken once, the one the server gets too).
  LREV=$H5R_REV
  [ "$H5R_DIRTY" = true ] && LREV=$(git commit-tree "$H5R_REV" -p HEAD -m "test.sh --dirty snapshot of $(git rev-parse --short HEAD)")
  export H5_FULL_LABEL="$H5R_SHA"
fi
[ "$WHERE" = local ] && exec bash "$FULL" "$LREV" "${LOCAL[@]}"

H5R_EXCLUDE=beta
if ! h5r_begin; then
  [ "$WHERE" = auto ] || exit 1
  echo "the server cannot take the run: running it on this PC"
  trap - EXIT; exec bash "$FULL" "$LREV" "${LOCAL[@]}"
fi
echo "remote test of $H5R_SHA on $H5R_HOST ($SETS${FILTER:+; filter $FILTER})"
# The commits this one contains, for the server's coalescing of full runs (h5ci.sh coal_step): a waiting full run of one
# of them passes as "covered by" this one when this one passes.
[ "$H5R_DIRTY" = true ] || git rev-list --max-count=3000 "$H5R_REV" | "${H5R_SSH[@]}" "cat > $H5R_RUN/ancestors" || true
h5r_queue_note || true
ARGS=(test "$H5R_RUN" --sets "$SETS")
[ -n "$FILTER" ] && ARGS+=(--filter "$FILTER")
[ -n "$PARALLEL" ] && ARGS+=(--parallel)
[ -n "$MEM" ] && ARGS+=(--mem "$MEM")
[ -n "$NOCACHE" ] && ARGS+=(--no-cache)
# A HEAD / --dirty run names its checkout: the server then drops this checkout's older such run still in line.
case "$REV" in HEAD|--dirty) ARGS+=(--origin "$(printf '%s:%s' "$(hostname)" "$(pwd)" | git hash-object --stdin | cut -c1-12)") ;; esac
ARGS+=("${ENVS[@]}")
fetch_results() {
  [ -n "$RESULTS" ] || return 0
  mkdir -p "$RESULTS"
  "${H5R_SSH[@]}" "cd $H5R_RUN && tar -c \$(ls -d */out/results.txt */out/summary.json */out/build.log */out/test.log 2>/dev/null)" \
    | tar -x -C "$RESULTS" --transform 's,/out/,/,' 2>/dev/null || echo "warning: could not fetch the results" >&2
}
if [ "$WHERE" = server ]; then
  RC=0; h5r_run "${ARGS[@]}" || RC=$?
  fetch_results
  exit $RC
fi

# auto: the server run waits in its line in the background; this PC is asked every 20 s. The first container on the
# server settles it for the server; room on the PC first cancels the server run (ticket, folder) and runs it here.
LOG="$(mktemp)"; : > "$LOG"
( rc=0; h5r_run "${ARGS[@]}" || rc=$?; echo $rc > "$LOG.rc" ) > "$LOG" 2>&1 & SRV=$!
tail -n +1 -f "$LOG" 2>/dev/null & TAILP=$!
trap 'kill $TAILP 2>/dev/null || true; h5r_end || true; rm -f "$LOG" "$LOG.rc" || true' EXIT
# Run by full.sh once it holds the PC's slots: not if the server started meanwhile; else the server run is withdrawn.
export H5_FULL_ON_START="grep -q 'container started' '$LOG' && return 77; kill $TAILP 2>/dev/null; echo 'this PC has room first: leaving the server line'; ${H5R_SSH[*]} 'bash $H5R_RUN/ctl/h5ci.sh cancel $H5R_RUN' </dev/null >/dev/null 2>&1; true"
RC=""; n=0
while [ ! -e "$LOG.rc" ] && ! grep -q 'container started' "$LOG"; do
  sleep 5; n=$((n + 1)); [ $((n % 4)) = 1 ] || continue
  bash "$FULL" --status >/dev/null 2>&1 || continue
  L=0; bash "$FULL" "$LREV" "${LOCAL[@]}" --try || L=$?
  case $L in 76|77) ;; *) RC=$L; break ;; esac
done
if [ -z "$RC" ]; then
  wait $SRV || true
  RC=$(cat "$LOG.rc" 2>/dev/null || echo 1)
  sleep 1; kill $TAILP 2>/dev/null || true
  fetch_results
fi
exit "$RC"
