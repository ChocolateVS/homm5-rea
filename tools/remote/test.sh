#!/usr/bin/env bash
# Full build + test run on the build server instead of this PC (docs/AGENT_RULES.md "Remote verification").
#   tools/remote/test.sh [REV|--dirty] [--stock|--mmh|--both] [--filter X] [--results DIR] [--no-game]
#     REV       the commit to test (default HEAD of this checkout; it need not be pushed);
#     --dirty   HEAD plus the uncommitted changes of tracked files (new files: `git add -N` them first)
#     --stock / --mmh / --both (default)   stock 3.1 data, the MMH 5.5 data, or both (one after the other)
#     --parallel      both data sets at once, half the CPUs (3) each (no faster; only for filtered runs)
#     --filter X      `dotnet test --filter X`, e.g. FullyQualifiedName~DeterminismSuite
#     --results DIR   also fetch per data set: results.txt (outcome, assembly, test), summary.json, build.log, test.log
#     --mem MB        memory cap of a test container (default 4500; a filtered run fits in 2500 when the server is short)
#     --env K=V       an environment variable for the test run (repeatable), e.g. H5_SOAK=…
#     --no-game       skip building game/H5Reborn.csproj (the solution is always built)
# Sends `git archive REV` to a fresh folder on the server, runs `dotnet build` + `dotnet test H5Reborn.sln` in a capped
# container per data set (.NET SDK 8.0.415 + runtime 8.0.21, as on the Windows PCs; NuGet packages are cached in the
# volume h5ci-nuget), prints build errors, each test assembly's totals, the failed tests and a RESULT line per data set,
# then removes the folder. A failed test is run once more alone; one that passes then is reported, not failed.
# One build runs on the server at a time (the CI's and everyone's): a second run waits its turn, first come first served.
# Exit code: 0 all passed, 1 failures, 75 the server had no memory to spare within an hour (or ran low during the run).
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
REV=HEAD SETS="stock mmh" FILTER="" RESULTS="" PARALLEL="" ENVS=() MEM=""
while [ $# -gt 0 ]; do
  case "$1" in
    --stock) SETS=stock; shift ;; --mmh|--mmh55) SETS=mmh; shift ;; --both) SETS="stock mmh"; shift ;;
    --filter) FILTER=$2; shift 2 ;; --results) RESULTS=$2; shift 2 ;; --no-game) export H5CI_BUILD_GAME=0; shift ;;
    --dirty) REV=--dirty; shift ;; --parallel) PARALLEL=1; shift ;; --env) ENVS+=(--env "$2"); shift 2 ;; --mem) MEM=$2; shift 2 ;;
    -h|--help) sed -n '2,17p' "$0"; exit 0 ;;
    -*) echo "unknown argument: $1" >&2; exit 2 ;;
    *) REV=$1; shift ;;
  esac
done
cd "$(git rev-parse --show-toplevel)"
h5r_resolve "$REV"
echo "remote test of $H5R_SHA on $H5R_HOST ($SETS${FILTER:+; filter $FILTER})"
h5r_begin
ARGS=(test "$H5R_RUN" --sets "$SETS")
[ -n "$FILTER" ] && ARGS+=(--filter "$FILTER")
[ -n "$PARALLEL" ] && ARGS+=(--parallel)
[ -n "$MEM" ] && ARGS+=(--mem "$MEM")
ARGS+=("${ENVS[@]}")
RC=0; h5r_run "${ARGS[@]}" || RC=$?
if [ -n "$RESULTS" ]; then
  mkdir -p "$RESULTS"
  "${H5R_SSH[@]}" "cd $H5R_RUN && tar -c \$(ls -d */out/results.txt */out/summary.json */out/build.log */out/test.log 2>/dev/null)" \
    | tar -x -C "$RESULTS" --transform 's,/out/,/,' 2>/dev/null || echo "warning: could not fetch the results" >&2
fi
exit $RC
