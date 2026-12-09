#!/usr/bin/env python3
"""The CI loop on the build server (docs/AGENT_RULES.md "Remote verification"; installed by tools/remote/ci-install.sh
as the systemd user service h5ci, from ~/h5ci/ci/ctl).

  ci.py loop                 watch main and run (the service)
  ci.py status [--json]      the last results (tools/remote/ci-status.sh)
  ci.py log [SHA]            the log of a run (default: the last one)
  ci.py wait SHA [SECONDS]   block until a run that contains SHA has a result; exit 0 green, 1 red, 2 timeout

main is ~/h5ci/ci/repo.git: refs/heads/main as pushed by tools/remote/ci-push.sh, and GitHub's main (fetched once a
minute over https); the newer of the two is tested. For each new head, one run at a time:
  1. the full suite on both data sets (h5ci.sh test: one capped container a data set, one after the other);
  2. green: the web build, when switched on ("web": "off" is the default: no web build in the CI until an
     interpreter build has been seen to fit the 6 GB cap). "web": "interp" builds the interpreter variant as a check and deploys nothing
     to the site: the AOT build's wasm-opt pass needs more than 9 GB, which this server cannot spare (measured
     2026-12-10), and an interpreter build must not replace the site's AOT build. The AOT build is off on this server
     (h5ci.sh refuses it), so the site is deployed from a PC and "deploySite" has no effect today.
     Then the two game servers are rebuilt and restarted when their sources (src/, Directory.Build.props,
     deploy/server/) changed since the deployed revision (the same steps as deploy/server/deploy.sh), unless the
     protocol version (src/H5.Net/Protocol.cs) changed and the site was not deployed in this run: site and servers
     must change together then. Nothing is deployed unless every test passed. A failed web build is reported in the
     run ("web ... FAILED") but does not make it red: the tests decide;
  3. red: a bisect between the last green commit and the head, running only the failed tests on the failed data sets
     (or only the build when the build broke), names the first bad commit. Nothing is deployed.
Results: ~/h5ci/ci/status/status.json and <sha>.log, copied to the site's ci/ folder (served as /ci/status.json and
/ci/<sha>.log, behind the site's own access rules). After a green run the service installs tools/remote/server of
that commit as its own code and restarts.
Both deploy steps are OFF by default (they have not run end to end yet): switch them on in the settings.
Settings (optional ~/h5ci/ci/config.json): {"deploySite": false, "deployServers": false, "web": "interp"|"off",
"github": "<url>"|"", "cpus": 6, "testMemMb": 4500, "webMemMb": 6000, "sets": ["stock", "mmh"], "publish": true}
Every h5ci.sh call waits its turn on the server's one build slot (shared with everyone's test.sh / web.sh).
("publish": false keeps the results out of the site's ci/ folder; "filter": a `dotnet test --filter` for the main run).
"""
import datetime
import fcntl
import filecmp
import json
import os
import shutil
import subprocess
import sys
import time

HOME = os.path.expanduser("~")
BASE = os.environ.get("H5CI_DIR", os.path.join(HOME, "h5ci"))
CI = os.environ.get("H5CI_CI_DIR", os.path.join(BASE, "ci"))   # another folder = a second, private instance (tests of this script)
CTL = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.join(CI, "repo.git")
STATUS_DIR = os.path.join(CI, "status")
STATUS = os.path.join(STATUS_DIR, "status.json")
IMAGE_DIR = os.path.join(CI, "image")
APP = os.environ.get("H5CI_APP_DIR", "/opt/containers/config/apps/h5reborn-web")
DEFAULTS = {"deploySite": False, "deployServers": False, "web": "off", "filter": "", "github": "https://github.com/ChocolateVS/homm5-rea.git",
            "cpus": 6, "testMemMb": 4500, "webMemMb": 6000, "sets": ["stock", "mmh"], "publish": True}
SERVER_PATHS = ["src", "Directory.Build.props", "deploy/server"]
HISTORY = 30


def now():
    return datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def config():
    c = dict(DEFAULTS)
    try:
        with open(os.path.join(CI, "config.json"), encoding="utf-8") as f:
            c.update(json.load(f))
    except (OSError, ValueError):
        pass
    return c


def git(*args, check=False):
    r = subprocess.run(["git", "--git-dir", REPO, *args], capture_output=True, text=True)
    if check and r.returncode != 0:
        raise RuntimeError("git %s: %s" % (" ".join(args), r.stderr.strip()))
    return r.stdout.strip() if r.returncode == 0 else ""


def git_ok(*args):
    return subprocess.run(["git", "--git-dir", REPO, *args], capture_output=True).returncode == 0


def load_status():
    try:
        with open(STATUS, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return {"lastTested": None, "lastGreen": None, "current": None, "history": []}


def save_status(st):
    """Writes status.json and mirrors the status folder to the site's ci/ folder (logs of the kept runs only)."""
    os.makedirs(STATUS_DIR, exist_ok=True)
    st["updated"] = now()
    tmp = STATUS + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(st, f, indent=1)
    os.replace(tmp, STATUS)
    keep = {"status.json"} | {os.path.basename(h.get("log", "")) for h in st.get("history", [])}
    if st.get("current"):
        keep.add(st["current"]["sha"] + ".log")
    for name in os.listdir(STATUS_DIR):
        if name not in keep and name.endswith(".log"):
            os.remove(os.path.join(STATUS_DIR, name))
    site = os.path.join(APP, "site")
    if not os.path.isdir(site) or not config()["publish"]:
        return
    try:
        dst = os.path.join(site, "ci")
        os.makedirs(dst, exist_ok=True)
        for name in os.listdir(dst):
            if name not in keep:
                os.remove(os.path.join(dst, name))
        for name in keep:
            src = os.path.join(STATUS_DIR, name)
            if os.path.isfile(src):
                shutil.copyfile(src, os.path.join(dst, name + ".tmp"))
                os.replace(os.path.join(dst, name + ".tmp"), os.path.join(dst, name))
    except OSError as e:
        print("status: could not update %s/ci: %s" % (site, e), flush=True)


class Run:
    """One CI run of a commit: its folder under ~/h5ci/runs, its log, the h5ci.sh calls."""

    def __init__(self, sha, st):
        self.sha, self.st, self.cfg = sha, st, config()
        self.short = git("rev-parse", "--short", sha)
        self.log_path = os.path.join(STATUS_DIR, sha + ".log")
        self.dirs = []
        self.image = ensure_image(self.say)

    def say(self, text):
        line = "%s %s" % (datetime.datetime.now().strftime("%H:%M:%S"), text)
        print(line, flush=True)
        with open(self.log_path, "a", encoding="utf-8") as f:
            f.write(line + "\n")

    def phase(self, name):
        self.st["current"]["phase"] = name
        save_status(self.st)
        self.say("== " + name)

    def run_dir(self, sha, tag):
        d = os.path.join(BASE, "runs", "ci-%s-%s-%s" % (time.strftime("%Y%m%d-%H%M%S"), tag, sha[:8]))
        os.makedirs(d)
        self.dirs.append(d)
        with open(os.path.join(d, "src.tgz"), "wb") as f:
            subprocess.run(["git", "--git-dir", REPO, "archive", "--format=tar.gz", sha], stdout=f, check=True)
        return d

    def h5ci(self, *args, env=None):
        """Runs h5ci.sh, its output into the log (and the journal). Returns the exit code."""
        e = dict(os.environ, H5CI_IMAGE=self.image, H5CI_DIR=BASE, H5CI_APP_DIR=APP, **(env or {}))
        p = subprocess.Popen(["bash", os.path.join(CTL, "h5ci.sh"), *args], stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                             text=True, errors="replace", env=e)
        with open(self.log_path, "a", encoding="utf-8") as f:
            for line in p.stdout:
                f.write(line)
                f.flush()
                sys.stdout.write(line)
                sys.stdout.flush()
        return p.wait()

    def test(self, sha, tag, sets, test_filter=None, rerun=True):
        """-> (exit code, {set: {"build": bool, "passed", "failed", "skipped", "failures": [names]} or None when the set gave nothing})."""
        d = self.run_dir(sha, tag)
        args = ["test", d, "--sets", " ".join(sets), "--cpus", str(self.cfg["cpus"]), "--mem", str(self.cfg["testMemMb"])]
        if test_filter:
            args += ["--filter", test_filter]
        if not rerun:
            args += ["--env", "H5CI_RERUN=0"]
        rc = self.h5ci(*args)
        res = {}
        for s in sets:
            out = os.path.join(d, s, "out")
            try:
                with open(os.path.join(out, "summary.json"), encoding="utf-8") as f:
                    j = json.load(f)
                res[s] = {"build": True, "passed": j["passed"], "failed": j["failed"], "skipped": j["skipped"],
                          "ok": bool(j["ok"]), "failures": [x["test"] for x in j["failures"]],
                          "rerun": [x["test"] for x in j.get("rerun", [])]}
            except (OSError, ValueError, KeyError):
                built = os.path.isfile(os.path.join(out, "build.log"))
                tested = os.path.isfile(os.path.join(out, "test.log"))
                # A build log without a test log: the build broke. Anything else: the container never got that far.
                res[s] = {"build": False, "passed": 0, "failed": 0, "skipped": 0, "ok": False, "failures": [], "rerun": []} if built and not tested else None
        if rc == 75:                      # no memory to start, or stopped by the low-memory watchdog: no verdict
            res = {s: None for s in sets}
        self.clean(d)
        return rc, res

    def clean(self, d):
        subprocess.run(["bash", os.path.join(CTL, "h5ci.sh"), "clean", d], capture_output=True)
        if d in self.dirs:
            self.dirs.remove(d)

    def clean_all(self):
        for d in list(self.dirs):
            self.clean(d)


def image_tag():
    data = b""
    for name in ("Dockerfile", "workload-rollback.json"):
        with open(os.path.join(IMAGE_DIR, name), "rb") as f:
            data += f.read()
    h = subprocess.run(["git", "hash-object", "--stdin"], input=data, capture_output=True, check=True).stdout.decode().strip()
    return "h5ci-sdk:" + h[:12]


def ensure_image(say):
    tag = image_tag()
    if subprocess.run(["docker", "image", "inspect", tag], capture_output=True).returncode != 0:
        say("building the image " + tag)
        subprocess.run(["docker", "build", "-q", "-t", tag, IMAGE_DIR], check=True, capture_output=True)
        subprocess.run(["docker", "tag", tag, "h5ci-sdk:latest"], check=True)
    return tag


def subject(sha):
    return git("log", "-1", "--format=%s", sha)[:160]


def protocol_version(rev):
    for line in git("show", rev + ":src/H5.Net/Protocol.cs").splitlines():
        if "const int Version" in line:
            return line.split("=")[1].strip(" ;")
    return None


def deploy_servers(run, site_deployed):
    """deploy/server/deploy.sh, run on the server itself. -> "deployed" | "unchanged" | "off" | "protocol" | "failed"."""
    if not run.cfg["deployServers"]:
        return "off"
    rev_file = os.path.join(APP, "server-src", "REVISION")
    try:
        with open(rev_file, encoding="utf-8") as f:
            deployed = f.read().strip()
    except OSError:
        deployed = ""
    if deployed and git_ok("cat-file", "-e", deployed + "^{commit}") and git_ok("diff", "--quiet", deployed, run.sha, "--", *SERVER_PATHS):
        run.say("game servers: sources unchanged since %s, left running" % deployed)
        return "unchanged"
    old_v = protocol_version(deployed) if deployed and git_ok("cat-file", "-e", deployed + "^{commit}") else None
    if not site_deployed and old_v != protocol_version(run.sha):
        run.say("game servers: NOT deployed: the protocol version changed (%s -> %s) and the site was not deployed in this run; "
                "deploy the site (AOT build) and the servers (deploy/server/deploy.sh) together" % (old_v, protocol_version(run.sha)))
        return "protocol"
    new = os.path.join(APP, "server-src.new")
    shutil.rmtree(new, ignore_errors=True)
    os.makedirs(new)
    ar = subprocess.Popen(["git", "--git-dir", REPO, "archive", "--format=tar", run.sha, *SERVER_PATHS], stdout=subprocess.PIPE)
    ok = subprocess.run(["tar", "-x", "-C", new], stdin=ar.stdout).returncode == 0 and ar.wait() == 0
    if not ok:
        run.say("game servers: could not stage the sources")
        return "failed"
    with open(os.path.join(new, "REVISION"), "w", encoding="utf-8") as f:
        f.write(run.short + "\n")
    script = ("set -e; cd '%s'; rm -rf server-src; mv server-src.new server-src; "
              "docker compose build -q h5reborn-server; docker compose up -d h5reborn-server h5reborn-server-stock; "
              "sleep 5; docker logs --tail 3 h5reborn-server; docker logs --tail 3 h5reborn-server-stock") % APP
    p = subprocess.run(["bash", "-c", script], capture_output=True, text=True, errors="replace")
    for line in (p.stdout + p.stderr).splitlines()[-12:]:
        run.say("  " + line)
    run.say("game servers: %s (%s)" % ("deployed" if p.returncode == 0 else "FAILED", run.short))
    return "deployed" if p.returncode == 0 else "failed"


def web(run, entry):
    mode = run.cfg["web"]
    if mode == "off":
        return True
    for m in ["interp"]:   # the AOT build is off on this server (h5ci.sh web refuses it): not enough memory
        deploy = []        # an interpreter build is only a check: it never replaces the site's AOT build
        t0 = time.time()
        d = run.run_dir(run.sha, "web")
        rc = run.h5ci("web", d, "--sha", run.short, "--cpus", str(run.cfg["cpus"]), "--mem", str(run.cfg["webMemMb"]),
                      *(["--interp"] if m == "interp" else []), *deploy)
        run.clean(d)
        entry["web"] = {"mode": m, "ok": rc == 0, "seconds": int(time.time() - t0), "deployed": rc == 0 and bool(deploy)}
        if rc == 0:
            return True
        run.say("web build (%s) failed" % m)
    return False


def bisect(run, entry, results):
    """Names the first bad commit between the last green one and the head (test-only; nothing is deployed)."""
    green = run.st.get("lastGreen")
    if not green or not git_ok("merge-base", "--is-ancestor", green, run.sha):
        run.say("no bisect: no green ancestor on record")
        return
    commits = git("rev-list", "--reverse", "--first-parent", green + ".." + run.sha).split()
    if len(commits) <= 1:
        entry["firstBad"] = {"sha": run.sha, "subject": subject(run.sha), "steps": 0}
        run.say("first bad commit: %s (the only new one)" % run.short)
        return
    bad_sets = [s for s in results if results[s] is not None and not results[s]["ok"]]
    build_broke = any(not results[s]["build"] for s in bad_sets)
    if build_broke:
        sets, test_filter = bad_sets[:1], "FullyQualifiedName=H5CI.BuildOnly"
    else:
        names = sorted({n.split("(")[0] for s in bad_sets for n in results[s]["failures"]})[:25]
        if not names:
            run.say("no bisect: no failed test on record")
            return
        sets, test_filter = bad_sets, "|".join("FullyQualifiedName=" + n for n in names)
    run.phase("bisect")
    run.say("bisect over %d commits (%s), %s" % (len(commits), " ".join(sets), "the build" if build_broke else "%d failed tests" % len(names)))
    lo, hi, steps = 0, len(commits) - 1, 0
    while lo < hi:
        mid = (lo + hi) // 2
        steps += 1
        run.say("bisect step %d: %s %s" % (steps, commits[mid][:8], subject(commits[mid])))
        _, res = run.test(commits[mid], "bisect", sets, test_filter, rerun=False)
        if any(res[s] is None for s in sets):
            run.say("bisect stopped: a step gave no result")
            return
        bad = any(not res[s]["build"] for s in sets) if build_broke else any(not res[s]["build"] or res[s]["failed"] > 0 for s in sets)
        run.say("  -> %s" % ("bad" if bad else "good"))
        if bad:
            hi = mid
        else:
            lo = mid + 1
    entry["firstBad"] = {"sha": commits[lo], "subject": subject(commits[lo]), "steps": steps}
    run.say("first bad commit: %s %s" % (commits[lo][:8], subject(commits[lo])))


def self_update(run):
    """After a green run: tools/remote/server (+ the image recipe) of that commit become the service's own code."""
    tmp = os.path.join(CI, "ctl.new")
    shutil.rmtree(tmp, ignore_errors=True)
    os.makedirs(tmp)
    paths = ["tools/remote/server", "tools/remote/Dockerfile", "tools/web/workload-rollback.json"]
    if not all(git_ok("cat-file", "-e", "%s:%s" % (run.sha, p)) for p in paths):
        return False
    ar = subprocess.Popen(["git", "--git-dir", REPO, "archive", "--format=tar", run.sha, *paths], stdout=subprocess.PIPE)
    if subprocess.run(["tar", "-x", "-C", tmp], stdin=ar.stdout).returncode != 0 or ar.wait() != 0:
        return False
    new_ctl = os.path.join(tmp, "tools/remote/server")
    checks = [["python3", "-m", "py_compile", os.path.join(new_ctl, "ci.py")]] + \
             [["bash", "-n", os.path.join(new_ctl, n)] for n in os.listdir(new_ctl) if n.endswith(".sh")]
    if any(subprocess.run(c, capture_output=True).returncode != 0 for c in checks):
        run.say("self-update skipped: the new scripts do not parse")
        return False
    shutil.rmtree(os.path.join(new_ctl, "__pycache__"), ignore_errors=True)
    names = sorted(os.listdir(new_ctl))
    image = [(os.path.join(tmp, "tools/remote/Dockerfile"), "Dockerfile"), (os.path.join(tmp, "tools/web/workload-rollback.json"), "workload-rollback.json")]
    same = names == sorted(n for n in os.listdir(CTL) if n != "__pycache__") \
        and all(filecmp.cmp(os.path.join(new_ctl, n), os.path.join(CTL, n), shallow=False) for n in names) \
        and all(os.path.isfile(os.path.join(IMAGE_DIR, n)) and filecmp.cmp(src, os.path.join(IMAGE_DIR, n), shallow=False) for src, n in image)
    if same:
        shutil.rmtree(tmp, ignore_errors=True)
        return False
    os.makedirs(IMAGE_DIR, exist_ok=True)
    for src, n in image:
        shutil.copyfile(src, os.path.join(IMAGE_DIR, n))
    for n in os.listdir(CTL):
        if n not in names and n != "__pycache__":
            os.remove(os.path.join(CTL, n))
    for n in names:
        shutil.copyfile(os.path.join(new_ctl, n), os.path.join(CTL, n + ".tmp"))
        os.replace(os.path.join(CTL, n + ".tmp"), os.path.join(CTL, n))
    shutil.rmtree(tmp, ignore_errors=True)
    run.say("the CI scripts were updated from %s; restarting" % run.short)
    return True


def run_commit(sha, st):
    """Tests one head. -> True when the service should restart (new scripts)."""
    t0 = time.time()
    os.makedirs(STATUS_DIR, exist_ok=True)
    log = os.path.join(STATUS_DIR, sha + ".log")
    if os.path.exists(log):
        os.remove(log)
    st["current"] = {"sha": sha, "subject": subject(sha), "phase": "start", "started": now()}
    run = Run(sha, st)
    entry = {"sha": sha, "short": run.short, "subject": subject(sha), "started": st["current"]["started"], "log": "/ci/%s.log" % sha}
    restart = False
    try:
        run.say("CI run of %s %s" % (run.short, entry["subject"]))
        run.phase("tests")
        rc, results = run.test(sha, "test", run.cfg["sets"], run.cfg["filter"] or None)
        entry["tests"] = {s: ({k: r[k] for k in ("build", "passed", "failed", "skipped")} if r else None) for s, r in results.items()}
        entry["failures"] = ["%s: %s" % (s, n) for s, r in results.items() if r for n in r["failures"]][:40]
        entry["rerun"] = ["%s: %s" % (s, n) for s, r in results.items() if r for n in r["rerun"]][:40]
        if any(r is None for r in results.values()):
            entry["result"] = "error"          # no memory, docker trouble: not the commit's fault; tried again later
            run.say("the run gave no result for a data set (exit %d)" % rc)
        elif rc == 0 and all(r["ok"] for r in results.values()):
            # The tests decide green / red. The web build is recorded next to it ("web": ok or not): on this server it
            # can fail for want of memory, which says nothing about the commit.
            run.phase("web")
            web(run, entry)
            run.phase("servers")
            entry["servers"] = deploy_servers(run, bool(entry.get("web", {}).get("deployed")))
            entry["result"] = "green" if entry["servers"] != "failed" else "red"
        else:
            entry["result"] = "red"
            bisect(run, entry, results)
    except Exception as e:  # noqa: BLE001 - the loop must survive anything a run throws
        entry["result"] = "error"
        run.say("CI error: %r" % (e,))
    finally:
        run.clean_all()
    entry["finished"] = now()
    entry["seconds"] = int(time.time() - t0)
    run.say("RESULT %s (%d s)" % (entry["result"], entry["seconds"]))
    st["current"] = None
    if entry["result"] != "error":
        st["lastTested"] = sha
        st["errors"] = 0
        if entry["result"] == "green":
            st["lastGreen"] = sha
            restart = self_update(run)
    else:
        st["errors"] = st.get("errors", 0) + 1
        if st["errors"] >= 3:                  # give up on this head; the next commit starts afresh
            st["lastTested"] = sha
            st["errors"] = 0
    st["history"] = ([entry] + [h for h in st.get("history", []) if h["sha"] != sha])[:HISTORY]
    save_status(st)
    return restart


def head():
    pushed = git("rev-parse", "-q", "--verify", "refs/heads/main^{commit}")
    hub = git("rev-parse", "-q", "--verify", "refs/remotes/github/main^{commit}")
    if pushed and hub:
        return hub if git_ok("merge-base", "--is-ancestor", pushed, hub) else pushed
    return pushed or hub or None


def loop():
    os.makedirs(CI, exist_ok=True)
    lock = open(os.path.join(CI, "lock"), "w")
    try:
        fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
    except OSError:
        sys.exit("another CI loop is running")
    # Leftovers of a run that was cut short (service stopped): its containers and folders.
    subprocess.run("docker ps -aq --filter 'name=^h5ci-(test|web)-ci-' | xargs -r docker rm -f", shell=True, capture_output=True)
    for d in os.listdir(os.path.join(BASE, "runs")) if os.path.isdir(os.path.join(BASE, "runs")) else []:
        if d.startswith("ci-"):
            shutil.rmtree(os.path.join(BASE, "runs", d), ignore_errors=True)
    st = load_status()
    st["current"] = None
    save_status(st)
    last_fetch, retry_at = 0.0, 0.0
    print("h5ci loop: watching main (last tested %s, last green %s)" % (st.get("lastTested"), st.get("lastGreen")), flush=True)
    while True:
        hub = config()["github"]
        if hub and time.time() - last_fetch >= 60:
            last_fetch = time.time()
            subprocess.run(["git", "--git-dir", REPO, "fetch", "-q", "--no-tags", hub, "+refs/heads/main:refs/remotes/github/main"],
                           capture_output=True, timeout=600)
        h = head()
        if h and h != st.get("lastTested") and time.time() >= retry_at:
            if run_commit(h, st):
                return                         # systemd starts the new scripts
            if st["history"] and st["history"][0]["result"] == "error":
                retry_at = time.time() + 600
            continue
        time.sleep(15)


def fmt(h):
    lines = ["%s  %s  %s  (%s, %d min)" % (h["result"].upper(), h["short"], h["subject"], h.get("finished", "?"), h.get("seconds", 0) // 60)]
    for s, r in (h.get("tests") or {}).items():
        lines.append("    %-5s %s" % (s, "no result" if r is None else "BUILD FAILED" if not r["build"]
                                      else "passed %d, failed %d, skipped %d" % (r["passed"], r["failed"], r["skipped"])))
    for f in (h.get("failures") or [])[:15]:
        lines.append("    failed: " + f)
    for f in (h.get("rerun") or [])[:15]:
        lines.append("    passed only when rerun alone: " + f)
    if h.get("web"):
        w = h["web"]
        lines.append("    web   %s build %s in %d s%s" % (w["mode"], "ok" if w["ok"] else "FAILED", w["seconds"], ", deployed" if w.get("deployed") else ""))
    if h.get("servers"):
        lines.append("    game servers: " + h["servers"])
    if h.get("firstBad"):
        lines.append("    first bad commit: %s %s" % (h["firstBad"]["sha"][:8], h["firstBad"]["subject"]))
    lines.append("    log: " + h.get("log", ""))
    return "\n".join(lines)


def status(args):
    st = load_status()
    if "--json" in args:
        print(json.dumps(st, indent=1))
        return 0
    cur = st.get("current")
    print("CI: %s" % ("running %s (%s, since %s) %s" % (cur["sha"][:8], cur["phase"], cur["started"], cur["subject"]) if cur else "idle"))
    print("last green: %s" % ((st.get("lastGreen") or "none")[:8]))
    hist = st.get("history", [])
    for h in hist[:1]:
        print(fmt(h))
    for h in hist[1:8]:
        print("%-5s %s  %s" % (h["result"], h["short"], h["subject"][:90]))
    return 0 if not hist or hist[0]["result"] == "green" else 1


def show_log(args):
    st = load_status()
    sha = args[0] if args else (st["current"]["sha"] if st.get("current") else st["history"][0]["sha"] if st.get("history") else "")
    for name in sorted(os.listdir(STATUS_DIR)) if sha else []:
        if name.endswith(".log") and name.startswith(sha):
            with open(os.path.join(STATUS_DIR, name), encoding="utf-8", errors="replace") as f:
                sys.stdout.write(f.read())
            return 0
    print("no log for %r" % sha, file=sys.stderr)
    return 1


def wait(args):
    sha = git("rev-parse", "-q", "--verify", args[0] + "^{commit}") or args[0]
    deadline = time.time() + (int(args[1]) if len(args) > 1 else 7200)
    while time.time() < deadline:
        for h in load_status().get("history", []):
            if h["result"] != "error" and (h["sha"].startswith(sha) or git_ok("merge-base", "--is-ancestor", sha, h["sha"])):
                print(fmt(h))
                return 0 if h["result"] == "green" else 1
        time.sleep(20)
    print("no CI result for %s yet" % args[0][:8], file=sys.stderr)
    return 2


if __name__ == "__main__":
    cmd, rest = (sys.argv[1] if len(sys.argv) > 1 else ""), sys.argv[2:]
    if cmd == "loop":
        loop()
    elif cmd == "status":
        sys.exit(status(rest))
    elif cmd == "log":
        sys.exit(show_log(rest))
    elif cmd == "wait" and rest:
        sys.exit(wait(rest))
    else:
        print(__doc__)
        sys.exit(2)
