#!/usr/bin/env python3
"""trx-summary.py TRX_DIR OUT_DIR DOTNET_TEST_EXIT [RERUN_TRX_DIR]: totals + failed tests of a `dotnet test --logger trx` run.
trx-summary.py --failed TRX_DIR: only the failed tests' names (no theory arguments), one a line.
Writes OUT_DIR/results.txt (one "outcome<TAB>assembly<TAB>test" line per test, sorted: the pass set that is compared
between machines) and OUT_DIR/summary.json. A test that failed in the full run and passed when rerun alone
(RERUN_TRX_DIR, see in-test.sh) counts as passed and is listed under "rerun"; the assemblies of OUT_DIR/oom-rerun.txt
(run again alone after the memory cap killed a process, see in-test.sh) are listed under "oomRerun". Exit 0 only when nothing is left
failed, something ran, and dotnet test did not end with anything else than test failures."""
import glob, json, os, sys
import xml.etree.ElementTree as ET

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}


def read(trx_dir):
    """-> [(outcome, assembly, test, message, stack lines)]"""
    rows = []
    for path in sorted(glob.glob(os.path.join(trx_dir, "*.trx"))):
        root = ET.parse(path).getroot()
        tests = {}
        for ut in root.iterfind("t:TestDefinitions/t:UnitTest", NS):
            storage = os.path.basename((ut.get("storage") or "").replace("\\", "/"))
            tests[ut.get("id")] = storage[:-4] if storage.endswith(".dll") else storage
        for r in root.iterfind("t:Results/t:UnitTestResult", NS):
            msg = r.findtext("t:Output/t:ErrorInfo/t:Message", "", NS).strip()
            stack = r.findtext("t:Output/t:ErrorInfo/t:StackTrace", "", NS).strip().splitlines()
            rows.append((r.get("outcome"), tests.get(r.get("testId"), "?"), r.get("testName"), msg, stack[:6]))
    return rows


def bad(outcome):
    return outcome not in ("Passed", "NotExecuted")


if sys.argv[1] == "--failed":
    print("\n".join(sorted({r[2].split("(")[0] for r in read(sys.argv[2]) if bad(r[0])})))
    sys.exit(0)

trx_dir, out_dir, rc = sys.argv[1], sys.argv[2], int(sys.argv[3])
rows = read(trx_dir)
again = {(r[1], r[2]): r[0] for r in read(sys.argv[4])} if len(sys.argv) > 4 and os.path.isdir(sys.argv[4]) else {}
final, failures, rerun = [], [], []
for outcome, asm, name, msg, stack in rows:
    if bad(outcome) and again.get((asm, name)) == "Passed":
        rerun.append((asm, name, msg))
        outcome = "Passed"
    elif bad(outcome):
        failures.append((asm, name, outcome, msg, stack))
    final.append((outcome, asm, name))
final.sort()
with open(os.path.join(out_dir, "results.txt"), "w", encoding="utf-8") as f:
    for row in final:
        f.write("\t".join(row) + "\n")
count = lambda o: sum(1 for r in final if r[0] == o)
passed, skipped = count("Passed"), count("NotExecuted")
failed = len(final) - passed - skipped
# dotnet test: 0 = all passed, 1 = tests failed; anything else (or 1 without a failed test) = a crash, an aborted run.
ran_clean = rc == 0 or (rc == 1 and any(bad(r[0]) for r in rows))
ok = ran_clean and failed == 0 and passed > 0
oom_file = os.path.join(out_dir, "oom-rerun.txt")
oom = sorted({l.strip() for l in open(oom_file)} - {""}) if os.path.isfile(oom_file) else []
summary = {"ok": ok, "passed": passed, "failed": failed, "skipped": skipped, "dotnetTestExit": rc,
           "failures": [{"assembly": a, "test": n, "outcome": o, "message": m[:2000]} for a, n, o, m, _ in failures],
           "rerun": [{"assembly": a, "test": n, "message": m[:500]} for a, n, m in rerun],
           "oomRerun": oom}
with open(os.path.join(out_dir, "summary.json"), "w", encoding="utf-8") as f:
    json.dump(summary, f, indent=1)
for a, n, m in rerun:
    print(f"--- passed only when rerun alone (load-sensitive?): {a}: {n}: {m.splitlines()[0][:160] if m else ''}")
for a in oom:
    print(f"--- rerun after OOM (alone): {a}")
for a, n, o, m, stack in failures:
    print(f"--- {o}: {a}: {n}")
    for line in m.splitlines()[:12]:
        print("    " + line)
    for line in stack:
        print("      " + line.strip())
print(f"RESULT {'PASS' if ok else 'FAIL'}: passed {passed}" + (f" ({len(rerun)} only on the rerun)" if rerun else "")
      + f", failed {failed}, skipped {skipped}"
      + ("" if ran_clean else f" (dotnet test exit {rc}: see the log)") + ("" if passed else " (no test ran)") + (f" ({len(oom)} assembly rerun after OOM)" if oom else ""))
sys.exit(0 if ok else 1)
