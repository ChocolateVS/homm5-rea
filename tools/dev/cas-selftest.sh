#!/usr/bin/env bash
# Usage: tools/dev/cas-selftest.sh
# Self-test of tools/dev/cas.sh in a scripted temp repo: a plain commit, a concurrent protocol Version bump
# (renumbered onto main's), and the cases that must still be refused (real conflicts next to a bump, Version
# decreased, a bump without its doc line). Prints one line per case; exit 0 = all pass.
set -euo pipefail
CAS="$(cd "$(dirname "$0")" && pwd)/cas.sh"; CHECK="$(dirname "$CAS")/cas-check.sh"
T=$(mktemp -d "${TMPDIR:-/tmp}/cas-selftest.XXXXXX"); trap 'rm -rf "$T"' EXIT
export H5_CAS_TRAILER="Co-Authored-By: selftest <noreply@example.com>"
FAIL=0; P=src/H5.Net/Protocol.cs
git init -q -b main "$T/r"; cd "$T/r"; git config user.email t@t; git config user.name t; git config core.autocrlf false
proto() {  # proto V "doc lines..." -> Protocol.cs with entries 37..V given as extra args
  local v=$1; shift
  printf 'namespace H5.Net;\n\npublic static class Protocol\n{\n    /// <summary>Wire protocol.\n    /// 37: ghosts.\n'
  local i last=$(($# )); for ((i = 1; i <= $#; i++)); do
    if [ $i = $last ]; then printf '%s</summary>\n' "${!i}"; else printf '%s\n' "${!i}"; fi; done

  printf '    public const int Version = %s;\n    public const int DefaultPort = 27615;\n    public const int MaxFrameBytes = 8;\n}\n' "$v"
}
export -f proto; mkdir -p src/H5.Net; proto 38 "    /// 38: killer id." > $P
printf 'a\nb\nc\nd\ne\nf\ng\n' > other.txt
git add -A; git commit -qm init; B0=$(git rev-parse main)

on_main() {  # on_main MSG CMD...: commit CMD's edits to main
  local m=$1; shift; "$@"; git add -A; git commit -qm "$m"
}
helper() {  # fresh helper worktree at $1
  rm -rf "$T/h"; git worktree prune; git worktree add -q --detach "$T/h" "$1"; git -C "$T/h" config core.autocrlf false
}
reset_main() { git checkout -q main; git reset -q --hard "$B0"; }
case_() {  # case_ NAME EXPECTED_EXIT [extra check]
  local name=$1 want=$2 rc=0; shift 2
  "$CAS" -C "$T/h" --base "$B0" -F "$T/msg" -- "${FILES[@]}" > "$T/out" 2> "$T/err" || rc=$?
  if [ "$rc" != "$want" ]; then echo "FAIL $name: exit $rc, want $want"; sed 's/^/    /' "$T/err"; FAIL=1; return; fi
  if [ $# -gt 0 ] && ! "$@"; then echo "FAIL $name: check failed"; sed 's/^/    /' "$T/err"; FAIL=1; return; fi
  echo "ok   $name"
}

# 1. no conflict: helper edits other.txt, main edited Protocol.cs meanwhile
reset_main; helper "$B0"
on_main "main: port" sed -i 's/27615/27616/' $P
sed -i 's/^b$/B/' "$T/h/other.txt"; echo "other: b" > "$T/msg"; FILES=(other.txt)
case_ "no conflict" 0 bash -c "git show main:other.txt | grep -qx B && git show main:$P | grep -q 27616"

# 2. concurrent bump: main 38 -> 39, helper 38 -> 39 (+ an unrelated line in Protocol.cs and other.txt) => 40
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P"
( cd "$T/h"; proto 39 "    /// 38: killer id." "    /// 39: helper thing," "    /// still helper." | sed 's/MaxFrameBytes = 8/MaxFrameBytes = 9/' > $P; sed -i 's/^f$/F/' other.txt )
printf 'helper thing (protocol 39); Version 39 noted; port 39 untouched\n' > "$T/msg"; FILES=($P other.txt)
check2() {
  local f; f=$(git show main:$P)
  [ "$f" = "$(proto 40 '    /// 38: killer id.' '    /// 39: main thing.' '    /// 40: helper thing,' '    /// still helper.' | sed 's/MaxFrameBytes = 8/MaxFrameBytes = 9/')" ] || { echo "$f"; return 1; }
  git log -1 --format=%B main | grep -q 'helper thing (protocol 40); Version 40 noted; port 39 untouched' || return 1
  "$CHECK" main main~1 --quiet
}
case_ "concurrent bump renumbered" 0 check2

# 2b. helper bumps by two (38 -> 40), main by one => 41
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P"
( cd "$T/h"; proto 40 "    /// 38: killer id." "    /// 39: h1." "    /// 40: h2." > $P )
printf 'h (protocol 40)\n' > "$T/msg"; FILES=($P)
case_ "double bump renumbered" 0 bash -c "git show main:$P | grep -q 'Version = 41;' && git show main:$P | grep -q '/// 40: h1.' && git show main:$P | grep -q '/// 41: h2.</summary>' && git log -1 --format=%B main | grep -q 'protocol 41'"

# 3. concurrent bump + a real conflict in the same file (both change MaxFrameBytes) => refused
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' | sed 's/MaxFrameBytes = 8/MaxFrameBytes = 7/' > $P"
( cd "$T/h"; proto 39 "    /// 38: killer id." "    /// 39: helper thing." | sed 's/MaxFrameBytes = 8/MaxFrameBytes = 9/' > $P )
printf 'h (protocol 39)\n' > "$T/msg"; FILES=($P)
case_ "bump + conflict in Protocol.cs refused" 1 bash -c "[ \$(git rev-parse main~1) = $B0 ]"

# 3b. concurrent bump + a real conflict in another file => refused
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P; sed -i 's/^c$/main-c/' other.txt"
( cd "$T/h"; proto 39 "    /// 38: killer id." "    /// 39: helper thing." > $P; sed -i 's/^c$/helper-c/' other.txt )
FILES=($P other.txt)
case_ "bump + conflict in other file refused" 1

# 4. Version decreased => refused
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P"
( cd "$T/h"; proto 37 > $P )
FILES=($P)
case_ "Version decreased refused" 1

# 4b. bump without a doc line => refused
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P"
( cd "$T/h"; proto 39 "    /// 38: killer id." > $P )
FILES=($P)
case_ "bump without doc line refused" 1

# 4c. helper also edits the doc line next to the bump (main moved its </summary>): refused (conservative)
reset_main; helper "$B0"
on_main "main: protocol 39" bash -c "proto 39 '    /// 38: killer id.' '    /// 39: main thing.' > $P"
( cd "$T/h"; proto 39 "    /// 38: killer id (fixed)." "    /// 39: helper." > $P )
FILES=($P)
case_ "bump + edit of main's neighbour doc line refused" 1

git worktree remove --force "$T/h" 2>/dev/null || true
[ $FAIL = 0 ] && echo "cas-selftest: all passed" || { echo "cas-selftest: FAILED"; exit 1; }
