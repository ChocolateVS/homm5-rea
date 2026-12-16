#!/usr/bin/env python3
"""Content keys of a run's sources for the server's result cache (h5ci.sh; docs/AGENT_RULES.md "Remote verification").

  tree-key.py keys SRC.TGZ SALT   -> "FULL CODE": sha256 of every file (path, mode, content) of the archive, and of the
                                     files the build and the tests read (CODE: all but the NOT_CODE folders), each salted
                                     (image id, game data fingerprint).
  tree-key.py repo-filter WORK    -> the `dotnet test --filter` of the test classes that read the checkout itself (they
                                     find its root through H5Reborn.sln or "../../../../.."), or exit 1 when that cannot be
                                     told safely (a marker outside a test class file).

Why CODE leaves out docs/ game/ web/ tools/ beta/ README.md: H5Reborn.sln holds only src/ and tests/ projects, so the
solution's build and every test assembly read none of them, except through the checkout-reading test classes that
repo-filter finds (SpanBindingSourceTests, XmlIntScanTests, ... scan game/src, web/game/src and tools for *.cs). A run
whose CODE key matches a passed full run therefore only needs the build (solution + game project) and those classes.
"""
import hashlib, os, re, sys, tarfile

NOT_CODE = ("docs/", "game/", "web/", "tools/", "beta/")
NOT_CODE_FILES = ("README.md",)
MARKERS = ("H5Reborn.sln", "../../../../..")


def keys(tgz, salt):
    files = []
    with tarfile.open(tgz, "r:gz") as t:
        for m in t:
            if not m.isfile() and not m.issym():
                continue
            name = m.name[2:] if m.name.startswith("./") else m.name
            if m.issym():
                digest = "link:" + m.linkname
            else:
                digest = hashlib.sha256(t.extractfile(m).read()).hexdigest()
            files.append((name, "x" if m.mode & 0o111 else "-", digest))
    files.sort()
    full, code = hashlib.sha256(salt.encode()), hashlib.sha256(salt.encode())
    for name, mode, digest in files:
        line = ("%s %s %s\n" % (mode, digest, name)).encode()
        full.update(line)
        if not name.startswith(NOT_CODE) and name not in NOT_CODE_FILES:
            code.update(line)
    print(full.hexdigest()[:32], code.hexdigest()[:32])


def repo_filter(work):
    classes = []
    for root, _, names in os.walk(os.path.join(work, "tests")):
        if os.sep + "bin" in root or os.sep + "obj" in root:
            continue
        for n in names:
            if not n.endswith(".cs"):
                continue
            text = open(os.path.join(root, n), encoding="utf-8", errors="replace").read()
            if not any(m in text for m in MARKERS):
                continue
            # The marker must sit in a file of test classes: a shared helper that finds the root for other classes
            # would hide which tests read the checkout.
            if not re.search(r"\[(Fact|Theory|SkippableFact|SkippableTheory)\b", text):
                return 1
            classes += re.findall(r"^\s*(?:(?:public|internal|private|protected|sealed|static|partial|abstract)\s+)*class\s+(\w+)", text, re.M)
    if not classes:
        return 1
    print("|".join("FullyQualifiedName~.%s." % c for c in sorted(set(classes))))
    return 0


if __name__ == "__main__":
    if len(sys.argv) == 4 and sys.argv[1] == "keys":
        keys(sys.argv[2], sys.argv[3])
    elif len(sys.argv) == 3 and sys.argv[1] == "repo-filter":
        sys.exit(repo_filter(sys.argv[2]))
    else:
        print(__doc__, file=sys.stderr)
        sys.exit(2)
