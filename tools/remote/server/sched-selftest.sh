#!/usr/bin/env bash
# Self-test of in-test.sh's memory-weighted test scheduling and its rerun after OOM, on the build server (bash, python3;
# no containers, no .NET): ssh server 'bash ~/h5ci/<run>/ctl/sched-selftest.sh'  or  bash tools/remote/server/sched-selftest.sh
# A scratch checkout with six fake test projects and a fake `dotnet` (build: nothing; test: sleeps, logs its start and
# end); a fake memory.events whose oom_kill count the fake test of H5.B.Tests raises once while it dies without a result.
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TMP=$(if [ -d "$HOME/h5ci" ]; then mktemp -d "$HOME/h5ci/tmp-sched.XXXXXX"; else mktemp -d; fi)
trap 'rm -rf "$TMP"' EXIT
mkdir -p "$TMP/work/tests" "$TMP/out" "$TMP/bin" "$TMP/ctl"
cp "$HERE/in-test.sh" "$HERE/trx-summary.py" "$HERE/memwatch.py" "$TMP/ctl/"
# weights: A 3000, B 2500, C 2000, D..F unknown (default 700); budget 5200, 3 jobs
printf '3000 H5.A.Tests\n2500 stock/H5.B.Tests\n2000 H5.C.Tests\n' > "$TMP/ctl/test-mem.txt"
for n in A B C D E F; do
  mkdir -p "$TMP/work/tests/H5.$n.Tests/bin/Debug/net8.0"; : > "$TMP/work/tests/H5.$n.Tests/bin/Debug/net8.0/H5.$n.Tests.dll"
  echo "Project(\"x\") = \"H5.$n.Tests\", \"tests\\H5.$n.Tests\\H5.$n.Tests.csproj\", \"{x}\"" >> "$TMP/work/H5Reborn.sln"
done
echo 'oom_kill 0' > "$TMP/memevents"
cat > "$TMP/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
[ "$1" = test ] || exit 0
n=$(basename "$2" .dll); res=""; while [ $# -gt 0 ]; do [ "$1" = --results-directory ] && res=$2; shift; done
echo "start $n $(date +%s.%N)" >> "$SCHED_LOG"
case $n in H5.A.Tests) sleep 1.2;; H5.B.Tests) sleep 1;; *) sleep 0.6;; esac
if [ "$n" = H5.B.Tests ] && [ ! -e "$SCHED_LOG.killed" ]; then
  : > "$SCHED_LOG.killed"; echo 'oom_kill 1' > "$H5CI_MEMEVENTS"; echo "end $n $(date +%s.%N)" >> "$SCHED_LOG"
  echo "The active test run was aborted. Reason: Test host process crashed"; exit 1
fi
cat > "$res/$n.trx" <<T
<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><TestDefinitions><UnitTest id="1" storage="/x/$n.dll"/></TestDefinitions><Results><UnitTestResult testId="1" testName="$n.T1" outcome="Passed"/></Results></TestRun>
T
echo "end $n $(date +%s.%N)" >> "$SCHED_LOG"; echo "Passed!  - Failed:     0, Passed:     1 - $n.dll"
EOF
chmod +x "$TMP/bin/dotnet"
export PATH="$TMP/bin:$PATH" SCHED_LOG="$TMP/sched.log" H5CI_MEMEVENTS="$TMP/memevents" H5CI_WORK="$TMP/work" H5CI_OUT="$TMP/out" \
  H5CI_SETS=stock H5CI_BUILD_GAME=0 H5CI_TEST_JOBS=3 H5CI_MEM_BUDGET_MB=5200
unset H5CI_LOCAL
timeout 120 bash "$TMP/ctl/in-test.sh" > "$TMP/console.log" 2>&1; rc=$?
FAILS=0
check() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; FAILS=$((FAILS + 1)); fi; }
# the most memory in use at once (by the weights) over the run, from the start/end log
maxw=$(python3 - "$TMP/sched.log" <<'EOF'
import sys
w = {"H5.A.Tests": 3000, "H5.B.Tests": 2500, "H5.C.Tests": 2000}
ev = sorted((float(t), k, n) for k, n, t in (l.split() for l in open(sys.argv[1])))
cur = best = 0
for t, k, n in sorted(ev, key=lambda e: (e[0], e[1] == "start")):
    cur += w.get(n, 700) * (1 if k == "start" else -1); best = max(best, cur)
print(best)
EOF
)
check "concurrent weights stay within the budget (max $maxw MB)" '[ "$maxw" -le 5200 ]'
check "A and B never run together (3000 + 2500 > 5200)" '! python3 - "$TMP/sched.log" <<EOF
import sys
ev = [l.split() for l in open(sys.argv[1])]
run = set(); bad = False
for k, n, t in sorted(ev, key=lambda e: (float(e[2]), e[0] == "start")):
    (run.add if k == "start" else run.discard)(n)
    bad |= {"H5.A.Tests", "H5.B.Tests"} <= run
sys.exit(0 if bad else 1)
EOF'
check "a lighter one jumps ahead of B while A runs" '[ "$(grep -c "^start" "$TMP/sched.log")" = 7 ] && [ "$(grep "^start" "$TMP/sched.log" | head -2 | cut -d" " -f2 | sort | paste -sd" ")" = "H5.A.Tests H5.C.Tests" ]'
check "B ran twice (rerun after OOM)" '[ "$(grep -c "^start H5.B.Tests" "$TMP/sched.log")" = 2 ]'
check "the console says rerun after OOM" 'grep -q "H5.B.Tests: rerun after OOM" "$TMP/console.log"'
check "summary.json lists the OOM rerun" 'grep -q "\"oomRerun\": \[\"H5.B.Tests\"\]" "$TMP/out/stock/summary.json" || python3 -c "import json,sys; sys.exit(0 if json.load(open(\"$TMP/out/stock/summary.json\"))[\"oomRerun\"]==[\"H5.B.Tests\"] else 1)"'
check "memwatch.py ran through the tests and wrote its peaks" '[ -s "$TMP/out/stock/mem-peaks.txt" ]'
check "the console prints the peaks" 'grep -q "^\[stock\] memory peaks (MB): H5\." "$TMP/console.log"'
check "the run passes (exit $rc)" '[ "$rc" = 0 ]'
check "RESULT PASS, 6 passed" 'grep -q "RESULT PASS: passed 6, failed 0, skipped 0 (1 assembly rerun after OOM)" "$TMP/console.log"'
[ $FAILS = 0 ] || { echo "--- console:"; cat "$TMP/console.log"; echo "--- schedule:"; cat "$TMP/sched.log"; }
echo "sched-selftest: $([ $FAILS = 0 ] && echo PASS || echo "FAIL ($FAILS)")"
[ $FAILS = 0 ]
