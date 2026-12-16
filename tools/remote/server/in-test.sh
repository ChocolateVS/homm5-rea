#!/usr/bin/env bash
# The build + test run of one checkout, the same file on both machines (docs/AGENT_RULES.md "Remote verification"):
#  - INSIDE an h5ci-sdk container (started by h5ci.sh): /work = the sources, /gamedata/<set> = the installs
#    (read-only), /out/<set> = logs + results, /ctl = this folder;
#  - on a PC (tools/dev/full.sh, H5CI_LOCAL=1): H5CI_WORK = the checkout, H5CI_OUT = the results folder.
# H5CI_SETS = the data sets ("stock mmh"); the install of set S is $H5CI_DIR_S (set but empty = the stock install the
# run settings name), else /gamedata/S: H5_GAME_DIR picks the data set outright (tests/stock.runsettings' H5_TARGET
# only matters without it). Builds the solution and the game project once, then runs every test project of the
# solution on every data set from that one build. Exit code: 0 all passed, 1 failures, 3 the build failed.
set -uo pipefail
WORK="${H5CI_WORK:-/work}"; OUT="${H5CI_OUT:-/out}"; CTL="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SETS="${H5CI_SETS:-stock mmh}"; FIRST=${SETS%% *}
PY=$(command -v python3 2>/dev/null || command -v python); [ -n "${H5CI_LOCAL:-}" ] && { PY=python; export PYTHONIOENCODING=utf-8; }
cd "$WORK" || exit 3
for s in $SETS; do mkdir -p "$OUT/$s"; rm -f "$OUT/$s/oom-rerun.txt"; done
# Tests of MMH 5.5 features that also run on stock data (Mmh55Install) find the 5.5 install here; without it the stock
# run skipped 44 tests on the server that the PCs run.
if [ -z "${H5_MMH_DIR:-}" ]; then d="${H5CI_DIR_mmh:-/gamedata/mmh}"; [ -d "$d" ] && export H5_MMH_DIR="$d"; fi
# The thread pool starts with one worker per CPU the container may use (8, or 4) and grows slowly. The AdvNet tests
# keep that many workers busy, and the lobby tests running next to them then wait past their 60 s limits for a
# connect (measured: 2 of 110 fail with the default, none with this). The Windows PCs have 20 logical processors.
export DOTNET_ThreadPool_ForceMinWorkerThreads="${DOTNET_ThreadPool_ForceMinWorkerThreads:-0x40}"
# The solution builds with the .NET 8 SDK, as on the Windows PCs (the image also holds the web build's .NET 10 SDK).
[ -n "${H5CI_LOCAL:-}" ] || [ -f global.json ] || printf '{ "sdk": { "version": "8.0.415", "rollForward": "latestPatch" } }\n' > global.json
t0=$(date +%s)
BFLAGS=(-p:UseSharedCompilation=false); [ -n "${H5CI_LOCAL:-}" ] && BFLAGS=()
build() { dotnet build "$1" -nologo -v q -clp:NoSummary "${BFLAGS[@]}" 2>&1 | tee -a "$OUT/$FIRST/build.log" | grep -E --line-buffered ' error |^MSBUILD : error|Build FAILED' | sort -u; return "${PIPESTATUS[0]}"; }
build_all() {
  build H5Reborn.sln || { echo "BUILD FAILED (H5Reborn.sln)"; return 3; }
  if [ "${H5CI_BUILD_GAME:-1}" = 1 ] && [ -f game/H5Reborn.csproj ]; then
    # game/nuget.config lists the Godot editor's own package folder (tools/godot, not in the repository) before
    # nuget.org: an empty folder there lets the restore take Godot.NET.Sdk / GodotSharp from nuget.org.
    for d in $(sed -n 's/.*<add key="[^"]*" value="\(\.\.[^"]*\)".*/\1/p' game/nuget.config 2>/dev/null); do mkdir -p "game/$d"; done
    build game/H5Reborn.csproj || { echo "BUILD FAILED (game/H5Reborn.csproj)"; return 3; }
  fi
}
build_all; brc=$?
for s in $SETS; do [ "$s" = "$FIRST" ] || cp "$OUT/$FIRST/build.log" "$OUT/$s/build.log" 2>/dev/null; done   # a build log without a test log = the build broke (ci.py)
[ $brc = 0 ] || exit 3
t1=$(date +%s); echo "build ok ($((t1 - t0)) s)"
MW=""; [ -n "${H5CI_LOCAL:-}" ] || { "$PY" "$CTL/memwatch.py" "$OUT" "$FIRST" & MW=$!; }

# Every test project of the solution on every data set: one `dotnet test <dll>` each (what `dotnet test H5Reborn.sln`
# starts, with the same run settings), H5CI_TEST_JOBS at a time and within the memory budget (test-mem.txt, below),
# the long assemblies first. Measured on the server:
# `dotnet test H5Reborn.sln -m:3` = 250 s a data set (the longest assembly, H5.AdvNet.Tests, started a minute late
# and ran on alone); the long ones first = 185 s. All the assemblies at once only fight for the CPUs.
SHOW='^(Passed!|Failed!|Skipped!)|\[FAIL\]|^Test Run Aborted|The active test run was aborted|Test host process crashed'
NAMES=()
for n in AdvNet Adventure Rmg Save Combat Scripting; do grep -q "tests[\\/]H5.$n.Tests[\\/]H5.$n.Tests.csproj" H5Reborn.sln && NAMES+=("H5.$n.Tests"); done
while IFS= read -r p; do n=$(basename "${p//\\//}" .csproj); case " ${NAMES[*]} " in *" $n "*) ;; *) NAMES+=("$n") ;; esac
done < <(grep -o 'tests[\\/][^"]*\.csproj' H5Reborn.sln)
one() { # SET NAME SUB FILTER: OUT/SET/SUB/NAME.trx; its log goes to OUT/SET/SUB.log and the screen in one piece when it ends
  local s=$1 n=$2 res="$OUT/$1/$3" filter=$4 l="$OUT/$1/$3/logs/$2.log" dll="tests/$2/bin/Debug/net8.0/$2.dll" rc args v="H5CI_DIR_$1"
  args=("$dll" --nologo --logger "trx;LogFileName=$n.trx" --results-directory "$res")
  [ -f tests/stock.runsettings ] && args+=(--settings tests/stock.runsettings)
  [ -n "$filter" ] && args+=(--filter "$filter")
  if [ -n "${!v+x}" ] && [ -z "${!v}" ]; then unset H5_GAME_DIR; else export H5_GAME_DIR="${!v:-/gamedata/$s}"; fi
  local oom0; oom0=$(oom_kills)
  local -a extra=(); [ -n "${H5CI_LOCAL:-}" ] || read -r -a extra <<< "${MEMENV[$s/$n]:-${MEMENV[$n]:-}}"   # the server only
  if [ -f "$dll" ]; then env "${extra[@]}" H5CI_ASM="$s/$n" dotnet test "${args[@]}" > "$l" 2>&1; rc=$?; else echo "Test Run Aborted: $dll was not built" > "$l"; rc=3; fi
  # 1 is "tests failed" only with the totals line that says so; without one the test process died.
  [ $rc != 0 ] && ! grep -q '^Failed!' "$l" && { echo "Test Run Aborted: $n gave no result (dotnet test exit $rc)" >> "$l"; rc=3; }
  # Died while the container's memory cap killed a process: run_tests runs it again, alone.
  [ $rc = 3 ] && [ "$(oom_kills)" -gt "$oom0" ] && { echo "Test Run Aborted: the memory cap killed a process meanwhile (memory.events oom_kill)" >> "$l"; : > "$res/logs/$n.oom"; }
  local k=0; until mkdir "$OUT/$FIRST/lock" 2>/dev/null || [ $k -ge 150 ]; do sleep 0.2; k=$((k + 1)); done
  cat "$l" >> "$res.log"; grep -E "$SHOW" "$l" | sed "s/^/[$s] /"; rmdir "$OUT/$FIRST/lock" 2>/dev/null
  echo $rc > "$res/logs/$n.rc"
}
# The container's count of processes its memory cap killed (0 on a PC).
oom_kills() { local v; v=$(sed -n 's/^oom_kill //p' "${H5CI_MEMEVENTS:-/sys/fs/cgroup/memory.events}" 2>/dev/null); echo "${v:-0}"; }
# Memory: the test processes of an assembly peak at the MB of test-mem.txt ("<MB> <set>/<assembly>" or "<MB> <assembly>",
# measured by memwatch.py; unknown: H5CI_MEM_DEFAULT_MB). On the server an assembly starts only while the peaks of the
# running ones and its own stay within H5CI_MEM_BUDGET_MB (default 5200 of the container's 6000: the rest is the
# runtime's, vstest's and the page cache's), or when nothing else runs; the next in line that fits goes first.
# Words after the name are environment settings for that assembly's test processes (K=V ...).
declare -A MEMW=() MEMENV=()
[ -f "$CTL/test-mem.txt" ] && while read -r mb key rest; do [ -n "$key" ] && [ "${mb:0:1}" != "#" ] && { MEMW[$key]=$mb; MEMENV[$key]=$rest; }; done < "$CTL/test-mem.txt"
mem_of() { echo "${MEMW[$1/$2]:-${MEMW[$2]:-${H5CI_MEM_DEFAULT_MB:-700}}}"; }
run_tests() { # SUB "SETS" FILTER_OF_SET(function: SET -> filter); sets RC_<set>: 0 all passed, 1 tests failed, 3 an assembly gave no result
  local sub=$1 sets=$2 ffn=$3 jobs=${H5CI_TEST_JOBS:-3} budget=${H5CI_MEM_BUDGET_MB:-5200} n s r i w used=0 pid
  [ -n "${H5CI_LOCAL:-}" ] && budget=${H5CI_MEM_BUDGET_MB:-1000000}
  local -a queue=() ; local -A pw=()
  for s in $sets; do rm -rf "$OUT/$s/$sub"; mkdir -p "$OUT/$s/$sub/logs"; : > "$OUT/$s/$sub.log"; done
  for n in "${NAMES[@]}"; do for s in $sets; do queue+=("$s $n"); done; done
  while [ ${#queue[@]} -gt 0 ]; do
    local pick=-1
    if [ ${#pw[@]} -lt "$jobs" ]; then
      for i in "${!queue[@]}"; do
        read -r s n <<< "${queue[$i]}"; w=$(mem_of "$s" "$n")
        if [ ${#pw[@]} = 0 ] || [ $((used + w)) -le "$budget" ]; then pick=$i; break; fi
      done
    fi
    if [ "$pick" -ge 0 ]; then
      read -r s n <<< "${queue[$pick]}"; w=$(mem_of "$s" "$n")
      unset 'queue[$pick]'; queue=("${queue[@]}")
      one "$s" "$n" "$sub" "$($ffn "$s")" & pw[$!]=$w; used=$((used + w))
    else
      wait -n "${!pw[@]}"   # its own test processes only: memwatch.py is a background job of this shell too
      for pid in "${!pw[@]}"; do kill -0 "$pid" 2>/dev/null || { used=$((used - pw[$pid])); unset 'pw[$pid]'; }; done
    fi
  done
  [ ${#pw[@]} = 0 ] || wait "${!pw[@]}"
  # An assembly that died while the memory cap killed a process runs once more, alone (its own trx replaces the
  # broken one); in-test.sh's summary lists it under "rerun after OOM".
  for s in $sets; do for n in "${NAMES[@]}"; do
    [ -e "$OUT/$s/$sub/logs/$n.oom" ] || continue
    echo "[$s] $n: rerun after OOM (the container's memory cap killed a process while it ran), alone"
    mv "$OUT/$s/$sub/logs/$n.oom" "$OUT/$s/$sub/logs/$n.oom-first"; rm -f "$OUT/$s/$sub/$n.trx"
    one "$s" "$n" "$sub" "$($ffn "$s")"; echo "$n" >> "$OUT/$s/oom-rerun.txt"
  done; done
  for s in $sets; do
    r=0; [ ${#NAMES[@]} -gt 0 ] || r=3
    for n in "${NAMES[@]}"; do v=$(cat "$OUT/$s/$sub/logs/$n.rc" 2>/dev/null || echo 3); [ "$v" -gt "$r" ] && r=$v; done
    eval "RC_$s=$r"
  done
}
# A new container's (or PC session's) first dotnet command sets up its home folder; several at once trip over each
# other there ("NuGet-Migrations" mutex). The build was that first command.
all_filter() { printf '%s' "${H5CI_FILTER:-}"; }
# H5CI_POOL: "set" (default, the server: its memory cap) = one data set after the other; "all" (the PC, full.sh) = the
# test processes of every set in one pool.
if [ "${H5CI_POOL:-set}" = all ]; then run_tests trx "$SETS" all_filter; else for s in $SETS; do run_tests trx "$s" all_filter; done; fi
t2=$(date +%s); echo "tests done ($((t2 - t1)) s)"
if [ -n "$MW" ]; then
  kill "$MW"; wait "$MW" 2>/dev/null
  for s in $SETS; do [ -f "$OUT/$s/mem-peaks.txt" ] && echo "[$s] memory peaks (MB): $(awk '{printf "%s%s=%s", (NR > 1 ? ", " : ""), $2, $1}' "$OUT/$s/mem-peaks.txt")"; done
  echo "test processes' peak sum $(cat "$OUT/$FIRST/mem-total.txt" 2>/dev/null) MB; other processes: $(tr '\n' ' ' < "$OUT/$FIRST/mem-other.txt" 2>/dev/null)"
fi
# The lobby tests have wall-clock limits (60 s waits; the server drops a connection whose first bytes take 10 s) that
# a loaded machine can miss while the whole assembly starts up. Up to 10 failed tests of a data set are run once
# more, alone: a real failure fails again; one that passes alone is reported as such (summary.json "rerun") and does
# not fail the run.
failed_filter() { tr -d '\r' < "$OUT/$1/failed.txt" | sed 's/^/FullyQualifiedName=/' | paste -sd'|'; }
fail=0
for s in $SETS; do
  mv "$OUT/$s/trx.log" "$OUT/$s/test.log"
  eval "rc=\$RC_$s"
  "$PY" "$CTL/trx-summary.py" --failed "$OUT/$s/trx" > "$OUT/$s/failed.txt" 2>/dev/null
  n=$(grep -c . "$OUT/$s/failed.txt")
  if [ "$rc" = 1 ] && [ "$n" -gt 0 ] && [ "$n" -le 10 ] && [ "${H5CI_RERUN:-1}" = 1 ]; then
    echo "[$s] rerunning $n failed test(s) alone"
    run_tests trx-rerun "$s" failed_filter; mv "$OUT/$s/trx-rerun.log" "$OUT/$s/rerun.log"
  fi
  "$PY" "$CTL/trx-summary.py" "$OUT/$s/trx" "$OUT/$s" "$rc" "$OUT/$s/trx-rerun" | sed "s/^/[$s] /"
  [ "${PIPESTATUS[0]}" = 0 ] || fail=1
done
[ -n "${H5CI_LOCAL:-}" ] || echo "peak memory $(( $(cat /sys/fs/cgroup/memory.peak 2>/dev/null || echo 0) / 1048576 )) MB"
exit $fail
