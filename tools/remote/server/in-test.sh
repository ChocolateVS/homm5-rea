#!/usr/bin/env bash
# Runs INSIDE an h5ci-sdk container (started by h5ci.sh): /work = the sources, /gamedata = one install (read-only),
# /out = logs + results, /ctl = this folder. Builds the solution and the game project, runs `dotnet test H5Reborn.sln`.
# H5_GAME_DIR=/gamedata picks the data set outright (tests/stock.runsettings' H5_TARGET only matters without it).
set -uo pipefail
cd /work
export H5_GAME_DIR=/gamedata
# The thread pool starts with one worker per CPU the container may use (8, or 4) and grows slowly. The AdvNet tests
# keep that many workers busy, and the lobby tests running next to them then wait past their 60 s limits for a
# connect (measured: 2 of 110 fail with the default, none with this). The Windows PCs have 20 logical processors.
export DOTNET_ThreadPool_ForceMinWorkerThreads="${DOTNET_ThreadPool_ForceMinWorkerThreads:-0x40}"
# The solution builds with the .NET 8 SDK, as on the Windows PCs (the image also holds the web build's .NET 10 SDK).
[ -f global.json ] || printf '{ "sdk": { "version": "8.0.415", "rollForward": "latestPatch" } }\n' > global.json
t0=$(date +%s)
build() { dotnet build "$1" -nologo -v q -clp:NoSummary -p:UseSharedCompilation=false 2>&1 | tee -a /out/build.log | grep -E --line-buffered ' error |^MSBUILD : error|Build FAILED' | sort -u; return "${PIPESTATUS[0]}"; }
build H5Reborn.sln || { echo "BUILD FAILED (H5Reborn.sln)"; exit 3; }
if [ "${H5CI_BUILD_GAME:-1}" = 1 ] && [ -f game/H5Reborn.csproj ]; then
  # game/nuget.config lists the Godot editor's own package folder (tools/godot, not in the repository) before
  # nuget.org: an empty folder there lets the restore take Godot.NET.Sdk / GodotSharp from nuget.org.
  for d in $(sed -n 's/.*<add key="[^"]*" value="\(\.\.[^"]*\)".*/\1/p' game/nuget.config 2>/dev/null); do mkdir -p "game/$d"; done
  build game/H5Reborn.csproj || { echo "BUILD FAILED (game/H5Reborn.csproj)"; exit 3; }
fi
t1=$(date +%s); echo "build ok ($((t1 - t0)) s)"
# Three test assemblies at a time: the 14 of them at once only fight for the CPUs (measured: 287 s against 370 s).
run_tests() { # RESULTS_DIR LOG FILTER
  local args=(H5Reborn.sln --no-build --nologo --logger trx --results-directory "$1" "-m:${H5CI_TEST_JOBS:-3}")
  [ -n "$3" ] && args+=(--filter "$3")
  dotnet test "${args[@]}" 2>&1 | tee "$2" \
    | grep -E --line-buffered '^(Passed!|Failed!|Skipped!)|\[FAIL\]|^Test Run Aborted|The active test run was aborted|Test host process crashed'
  return "${PIPESTATUS[0]}"
}
run_tests /out/trx /out/test.log "${H5CI_FILTER:-}"; rc=$?
t2=$(date +%s); echo "tests done ($((t2 - t1)) s, dotnet test exit $rc)"
# The lobby tests have wall-clock limits (60 s waits; the server drops a connection whose first bytes take 10 s)
# that a loaded container can miss while the
# whole assembly starts up. Up to 10 failed tests are run once more, alone: a real failure fails again; one that
# passes alone is reported as such (summary.json "rerun") and does not fail the run.
python3 /ctl/trx-summary.py --failed /out/trx > /out/failed.txt 2>/dev/null
n=$(grep -c . /out/failed.txt)
if [ "$rc" = 1 ] && [ "$n" -gt 0 ] && [ "$n" -le 10 ] && [ "${H5CI_RERUN:-1}" = 1 ]; then
  echo "rerunning $n failed test(s) alone"
  run_tests /out/trx-rerun /out/rerun.log "$(sed 's/^/FullyQualifiedName=/' /out/failed.txt | paste -sd'|')"
fi
echo "peak memory $(( $(cat /sys/fs/cgroup/memory.peak 2>/dev/null || echo 0) / 1048576 )) MB"
python3 /ctl/trx-summary.py /out/trx /out "$rc" /out/trx-rerun
