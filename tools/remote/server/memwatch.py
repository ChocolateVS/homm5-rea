#!/usr/bin/env python3
"""memwatch.py OUT FIRST_SET: the memory of the test processes in an h5ci test container (Linux /proc), run by in-test.sh.
Every 0.5 s it sums the anonymous memory (RssAnon + RssShmem: what the memory cap cannot reclaim) of the processes by
their H5CI_ASM tag ("<set>/<assembly>", set by in-test.sh for each `dotnet test` and inherited by its test host), and
keeps each tag's peak; untagged processes (the build's leftovers) count as "-/other". On SIGTERM / SIGINT it writes
OUT/<set>/mem-peaks.txt ("<peak MB> <assembly>" a line, largest first) for each set, and in OUT/FIRST_SET mem-other.txt
and mem-total.txt (the peak of the sum over all processes)."""
import os, signal, sys, time

out, first = sys.argv[1], sys.argv[2]
peak, tags, total_peak = {}, {}, 0


def tag_of(pid):
    try:
        st = open(f"/proc/{pid}/stat", "rb").read()
        key = (pid, st[st.rfind(b")") + 2:].split()[19])  # pid + start time: a reused pid is a new process
    except OSError:
        return None, None
    if key not in tags:
        try:
            env = open(f"/proc/{pid}/environ", "rb").read().split(b"\0")
        except OSError:
            env = []
        tags[key] = next((e[9:].decode() for e in env if e.startswith(b"H5CI_ASM=")), "-/other")
    return key, tags[key]


def anon_mb(pid):
    kb = 0
    try:
        for line in open(f"/proc/{pid}/status"):
            if line.startswith(("RssAnon:", "RssShmem:")):
                kb += int(line.split()[1])
    except OSError:
        pass
    return kb / 1024


def write(*_):
    sets = {}
    for t, mb in peak.items():
        s, n = t.split("/", 1)
        sets.setdefault(s, []).append((mb, n))
    for s, rows in sets.items():
        d = os.path.join(out, s if s != "-" else first)
        if os.path.isdir(d):
            with open(os.path.join(d, "mem-peaks.txt" if s != "-" else "mem-other.txt"), "w") as f:
                for mb, n in sorted(rows, reverse=True):
                    f.write(f"{mb:.0f} {n}\n")
    with open(os.path.join(out, first, "mem-total.txt"), "w") as f:
        f.write(f"{total_peak:.0f}\n")
    sys.exit(0)


signal.signal(signal.SIGTERM, write)
signal.signal(signal.SIGINT, write)
me = os.getpid()
while True:
    now, live = {}, set()
    for p in os.listdir("/proc"):
        if not p.isdigit() or int(p) == me:
            continue
        key, t = tag_of(p)
        if key is None:
            continue
        live.add(key)
        now[t] = now.get(t, 0) + anon_mb(p)
    for t, mb in now.items():
        if mb > peak.get(t, 0):
            peak[t] = mb
    total_peak = max(total_peak, sum(now.values()))
    for k in [k for k in tags if k not in live]:
        del tags[k]
    time.sleep(0.5)
