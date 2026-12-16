#!/usr/bin/env bash
# Fast inner loop: incremental build + only the test assemblies your change can affect.
#   tools/dev/quick.sh [--mmh|--stock|--both] [--all] [--filter EXPR] [--base REV] [--jobs N] [--slow N] [--list]
# Run from anywhere inside a checkout (ideally a warm worktree from tools/dev/wt.sh).
#   --mmh (default) MMH55 data   --stock  stock 3.1 data   --both  both, in parallel
#   --all      every test assembly (still parallel per assembly; this is the full suite)
#   --filter   passed to `dotnet test --filter` (e.g. "FullyQualifiedName~CaravanTests")
#   --only     run just these assemblies, affected or not (comma-separated, e.g. Adventure,AdvNet)
#   --base     diff base (default: merge-base of HEAD and main); changed = committed + uncommitted + untracked
#   --jobs     test processes at once (default 8; env H5_QUICK_JOBS)
#   --slow N   also print the N slowest tests of the run
#   --list     only print the changed files -> projects -> test assemblies mapping
#   --no-slot  never take a heavy.sh slot (default: a run of more than JOBS test processes queues for one by itself;
#              do not wrap quick.sh in heavy.sh)
# Mapping: src/H5.X/** -> every test project whose ProjectReference closure contains H5.X; tests/H5.X.Tests/** -> itself;
# tests/Shared, Directory.Build.props, *.sln, *.runsettings -> all; game/** -> compile game/H5Reborn.csproj only;
# docs/tools/other -> nothing. Any src or game change also compiles game/H5Reborn.csproj.
# Prints one line per assembly and data set; exit code 1 when a build or test fails. Logs + trx: obj/quick/.
set -uo pipefail
# Many helpers build at once on this PC: reused MSBuild nodes stay ~100 MB each and pile up (66 = 7 GB on 2026-12-15).
export MSBUILDDISABLENODEREUSE=1
main() {   # one function: bash has parsed all of it before running, so editing this file mid-run is harmless
TOP=$(git rev-parse --show-toplevel) || return 2
cd "$TOP"
MMH_DIR=${H5_MMH_DIR:-"G:/HoMM 5 - Tribes of the East (5.5)"}
ARGS=("$@"); HEAVY=${H5_HEAVY:-/g/H5Reborn-locks/heavy.sh}
ONLY=""; SETS="mmh"; ALL=0; FILTER=""; BASE=""; JOBS=${H5_QUICK_JOBS:-8}; SLOW=0; LIST=0
while [ $# -gt 0 ]; do case "$1" in
  --mmh) SETS="mmh";; --stock) SETS="stock";; --both) SETS="mmh stock";; --all) ALL=1;; --list) LIST=1;;
  --filter) FILTER=$2; shift;; --only) ONLY=$2; shift;; --base) BASE=$2; shift;; --jobs) JOBS=$2; shift;; --slow) SLOW=$2; shift;;
  --no-slot) H5_QUICK_SLOT=held;;
  -h|--help) sed -n '2,18p' "$0"; return 0;; *) echo "quick.sh: unknown argument $1" >&2; return 2;; esac; shift; done
T0=$(date +%s)

# ---- project graph (from the csproj files, nothing hard-coded) ----
declare -A REFS CLOSURE
TESTS=()
for p in src/*/*.csproj tests/*/*.csproj; do n=${p##*/}; n=${n%.csproj}; REFS[$n]=""; case $p in tests/*) TESTS+=("$n");; esac; done
while IFS= read -r l; do   # "path/A.csproj:ProjectReference Include="..\B\B.csproj""  (one grep: forks are slow on Windows)
  n=${l%%:*}; n=${n##*/}; n=${n%.csproj}; r=${l%.csproj\"*}; r=${r##*[\\/\"]}; REFS[$n]+="$r "
done < <(grep -o 'ProjectReference Include="[^"]*"' src/*/*.csproj tests/*/*.csproj)
for t in "${TESTS[@]}"; do   # transitive references, including itself
  seen=" $t "; todo="$t"
  while [ -n "$todo" ]; do c=${todo%% *}; todo=${todo#"$c"}; todo=${todo# }
    for r in ${REFS[$c]:-}; do case "$seen" in *" $r "*) ;; *) seen="$seen$r "; todo="${todo:+$todo }$r";; esac; done
  done; CLOSURE[$t]=$seen
done

# ---- changed files -> affected test projects ----
[ -n "$BASE" ] || BASE=$(git merge-base HEAD main 2>/dev/null || git rev-parse HEAD)
CHANGED=$( { git diff --name-only "$BASE" --; git ls-files --others --exclude-standard; } | sort -u)
declare -A HIT; GAME=0; EVERY=$ALL; SRCHIT=""
while IFS= read -r f; do [ -n "$f" ] || continue
  case "$f" in
    src/*/*) pr=${f#src/}; pr=${pr%%/*}; SRCHIT="$SRCHIT $pr"; GAME=1
             for t in "${TESTS[@]}"; do case "${CLOSURE[$t]}" in *" $pr "*) HIT[$t]=1;; esac; done;;
    tests/Shared/*|tests/Directory.Build.props|tests/*.runsettings|tests/shards.txt|Directory.Build.props|*.sln) EVERY=1;;
    tests/*/*) t=${f#tests/}; t=${t%%/*}; [ -f "tests/$t/$t.csproj" ] && HIT[$t]=1;;
    game/*.cs|game/*/*.cs|game/*.csproj) GAME=1;;
  esac
done <<< "$CHANGED"
[ $EVERY = 1 ] && { for t in "${TESTS[@]}"; do HIT[$t]=1; done; GAME=1; }
if [ -n "$ONLY" ]; then
  HIT=(); for o in ${ONLY//,/ }; do o=${o#H5.}; o=${o%.Tests}; [ "$o" = Tests ] && o=""
    t="H5.${o:+$o.}Tests"; [ -f "tests/$t/$t.csproj" ] || { echo "quick.sh: no test project $t" >&2; return 2; }; HIT[$t]=1; done
fi
RUN=(); for t in "${TESTS[@]}"; do [ -n "${HIT[$t]:-}" ] && RUN+=("$t"); done
NCH=0; while IFS= read -r f; do [ -n "$f" ] && NCH=$((NCH+1)); done <<< "$CHANGED"
SRCU=""; for pr in $SRCHIT; do case " $SRCU " in *" $pr "*) ;; *) SRCU="${SRCU:+$SRCU }$pr";; esac; done
echo "quick: $NCH changed file(s) vs $(git rev-parse --short "$BASE"); src: ${SRCU:-none}; game build: $([ $GAME = 1 ] && echo yes || echo no); tests (${#RUN[@]}/${#TESTS[@]}): ${RUN[*]:-none}"
[ $LIST = 1 ] && { printf '%s\n' "$CHANGED"; return 0; }
if [ ${#RUN[@]} = 0 ] && [ $GAME = 0 ]; then echo "quick: nothing to build or test (docs/tools-only change)"; return 0; fi
NSETS=0; for s in $SETS; do NSETS=$((NSETS+1)); done
if [ $(( ${#RUN[@]} * NSETS )) -gt "$JOBS" ] && [ -z "${H5_QUICK_SLOT:-}" ] && [ -x "$HEAVY" ]; then
  echo "quick: $(( ${#RUN[@]} * NSETS )) test processes: taking a heavy.sh slot"
  H5_QUICK_SLOT=held exec "$HEAVY" "$0" "${ARGS[@]}"
fi

# ---- one incremental build of exactly those projects (shared MSBuild nodes + compiler server stay warm) ----
OUT="$TOP/obj/quick"; rm -rf "$OUT"; mkdir -p "$OUT"
PROJS=""; for t in "${RUN[@]}"; do PROJS="$PROJS;tests/$t/$t.csproj"; done; [ $GAME = 1 ] && PROJS="$PROJS;game/H5Reborn.csproj"; PROJS=${PROJS#;}
cat > "$OUT/build.proj" <<XML
<Project>
  <ItemGroup><P Include="$(echo "$PROJS" | sed "s#\([^;]*\)#$TOP/\1#g")" /></ItemGroup>
  <Target Name="Restore"><MSBuild Projects="@(P)" Targets="Restore" BuildInParallel="true" Properties="MSBuildRestoreSessionId=\$([System.Guid]::NewGuid())" /></Target>
  <Target Name="Build"><MSBuild Projects="@(P)" Targets="Build" BuildInParallel="true" /></Target>
</Project>
XML
B0=$(date +%s)
NEEDRESTORE=0
for p in ${PROJS//;/ }; do [ -f "$(dirname "$p")/obj/project.assets.json" ] || NEEDRESTORE=1; done
printf '%s\n' "$CHANGED" | grep -qE '\.csproj$|\.props$|\.sln$' && NEEDRESTORE=1
if [ $NEEDRESTORE = 1 ]; then
  { dotnet restore H5Reborn.sln -nologo -v q && dotnet restore game/H5Reborn.csproj -nologo -v q; } > "$OUT/restore.log" 2>&1 || { echo "RESTORE FAILED  (see $OUT/restore.log)"; tail -20 "$OUT/restore.log"; return 1; }
fi
if ! dotnet msbuild "$OUT/build.proj" -t:Build -m -nologo -v:q -clp:NoSummary > "$OUT/build.log" 2>&1; then
  echo "BUILD FAILED  $(( $(date +%s)-B0 ))s  (log: $OUT/build.log)"; grep -E ': error ' "$OUT/build.log" | sort -u | head -40; return 1
fi
echo "BUILD ok  $(( $(date +%s)-B0 ))s$([ $NEEDRESTORE = 1 ] && echo ' (with restore)')"
[ ${#RUN[@]} = 0 ] && { echo "quick: game-only change, no test assembly affected; total $(( $(date +%s)-T0 ))s"; return 0; }

# ---- tests: one testhost per assembly (or shard) x data set, at most JOBS at once, slowest assemblies first ----
ORDERED=(); for t in H5.AdvNet.Tests H5.Adventure.Tests H5.Rmg.Tests H5.Scripting.Tests H5.Combat.Tests H5.Save.Tests; do [ -n "${HIT[$t]:-}" ] && ORDERED+=("$t"); done
for t in "${RUN[@]}"; do case " ${ORDERED[*]} " in *" $t "*) ;; *) ORDERED+=("$t");; esac; done
declare -A SHARDS   # assembly -> "name1 name2 ..." (tests/shards.txt)
if [ -f tests/shards.txt ]; then while read -r t n _; do case "$t" in ''|'#'*) ;; *) SHARDS[$t]+="$n ";; esac; done < tests/shards.txt; fi
mkdir -p "$OUT/res"
run_one() { # assembly, set, shard key ("" = whole assembly), shard filter
  local t=$1 s=$2 k=$3 f=$4 dll="tests/$1/bin/Debug/net8.0/$1.dll" log="$OUT/$1.$2${3:+.$3}.log" s0 rc line st secs
  if [ -n "$FILTER" ]; then if [ -n "$f" ]; then f="($f)&($FILTER)"; else f=$FILTER; fi; fi
  s0=$(date +%s)
  ( [ "$s" = mmh ] && export H5_GAME_DIR="$MMH_DIR" || unset H5_GAME_DIR
    dotnet test "$dll" --nologo --settings tests/stock.runsettings ${f:+--filter "$f"} \
      --logger "trx;LogFileName=$t.$s${k:+.$k}.trx" --results-directory "$OUT" > "$log" 2>&1 ); rc=$?
  secs=$(( $(date +%s)-s0 ))
  line=$(grep -E '^(Passed|Failed|Skipped)! ' "$log" | tail -1)
  if [ $rc = 0 ]; then st=PASS; elif grep -q 'No test matches the given testcase filter' "$log"; then st=NONE; rc=0; else st=FAIL; fi
  local nf=0 np=0 ns=0 nt=0
  [[ $line =~ Failed:\ *([0-9]+),\ Passed:\ *([0-9]+),\ Skipped:\ *([0-9]+),\ Total:\ *([0-9]+) ]] && { nf=${BASH_REMATCH[1]}; np=${BASH_REMATCH[2]}; ns=${BASH_REMATCH[3]}; nt=${BASH_REMATCH[4]}; }
  [ $st = FAIL ] && [ -z "$line" ] && nf=1   # crashed or aborted run
  if [ -n "$k" ]; then echo "$st $secs $nf $np $ns $nt $log" > "$OUT/res/$t.$s.$k"
  else report "$st" "$t" "$s" "$secs" $nf $np $ns $nt "$log"; fi
  return $rc
}
report() { # status assembly set secs failed passed skipped total logs...
  local st=$1 t=$2 s=$3 secs=$4 nf=$5 np=$6 ns=$7 nt=$8 l; shift 8
  if [ $st = NONE ]; then printf '%-4s %-22s %-5s %4ss  no test matches the filter\n' "$st" "$t" "$s" "$secs"
  else printf '%-4s %-22s %-5s %4ss  failed %d, passed %d, skipped %d, total %d\n' "$st" "$t" "$s" "$secs" "$nf" "$np" "$ns" "$nt"; fi
  if [ $st = FAIL ]; then for l in "$@"; do grep -E '^\s+Failed ' "$l" | head -15; done; echo "     log: $*"; fi
}
FAILS=0; running=0
# RAM gate: with other runs on the PC, a new testhost (1-2 GB each) waits for one of ours to end while free RAM is under
# H5_QUICK_MIN_GB (default 3); with none of ours running it starts anyway so the run always progresses.
freegb() { powershell.exe -NoProfile -Command '[int]((Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory/1MB)' 2>/dev/null | tr -d '\r'; }
lowram() { [ "$running" -gt 0 ] || return 1; local f; f=$(freegb); [ -n "$f" ] && [ "$f" -lt "${H5_QUICK_MIN_GB:-3}" ]; }
start() { while [ "$running" -ge "$JOBS" ] || lowram; do wait -n || FAILS=$((FAILS+1)); running=$((running-1)); done; run_one "$@" & running=$((running+1)); }
for t in "${ORDERED[@]}"; do for s in $SETS; do
  if [ -n "${SHARDS[$t]:-}" ]; then
    rest=""; k=0
    for n in ${SHARDS[$t]}; do k=$((k+1)); rest="${rest:+$rest&}FullyQualifiedName!~$n"; start "$t" "$s" "$k" "FullyQualifiedName~$n"; done
    start "$t" "$s" 0 "$rest"
  else start "$t" "$s" "" ""; fi
done; done
while [ "$running" -gt 0 ]; do wait -n || FAILS=$((FAILS+1)); running=$((running-1)); done
for t in "${ORDERED[@]}"; do [ -n "${SHARDS[$t]:-}" ] || continue; for s in $SETS; do   # one line for a sharded assembly
  mst=NONE; msecs=0; mf=0; mp=0; ms=0; mt=0; logs=()
  for r in "$OUT/res/$t.$s".*; do read -r st secs nf np ns nt log < "$r"
    [ "$secs" -gt "$msecs" ] && msecs=$secs; mf=$((mf+nf)); mp=$((mp+np)); ms=$((ms+ns)); mt=$((mt+nt))
    case $st in FAIL) mst=FAIL; logs+=("$log");; PASS) [ $mst = NONE ] && mst=PASS;; esac
  done
  report "$mst" "$t" "$s" "$msecs" $mf $mp $ms $mt "${logs[@]}"
done; done
if [ "$SLOW" -gt 0 ]; then
  echo "slowest $SLOW tests:"
  grep -ho '<UnitTestResult [^>]*' "$OUT"/*.trx 2>/dev/null | sed -E 's/.*testName="([^"]*)".*duration="([^"]*)".*/\2 \1/' | sort -r | head -"$SLOW"
fi
echo "quick: $([ $FAILS = 0 ] && echo ALL PASS || echo "$FAILS FAILED")  ${#RUN[@]} assemblies x [$SETS]  total $(( $(date +%s)-T0 ))s"
[ $FAILS = 0 ]
}
main "$@"; exit $?
