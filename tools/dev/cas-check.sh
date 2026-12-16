#!/usr/bin/env bash
# Usage: tools/dev/cas-check.sh COMMIT HELPERBASE [--quiet]
# Clobber audit of an existing commit: did COMMIT drop or revert lines that its parent had but HELPERBASE (the
# helper's base checkout) did not, i.e. other helpers' work, by copying whole files from an older base?
# Method: 3-way merge of (base HELPERBASE, ours COMMIT^, theirs COMMIT) with git merge-tree. A commit that only adds
# its own change on top of its parent merges back to itself; a clobbering commit does not: the merge keeps the
# parent's lines that the commit lost, and those lines are printed. HELPERBASE may be older than the true base (it
# must predate the lost lines); a commit that deliberately reverts a parent change (a fix-up) is flagged too.
# Exit: 0 clean, 1 clobber found, 2 usage error.
set -euo pipefail
QUIET=0; ARGS=()
for a in "$@"; do case "$a" in --quiet) QUIET=1;; -h|--help) sed -n '2,9p' "$0"; exit 0;; *) ARGS+=("$a");; esac; done
[ ${#ARGS[@]} = 2 ] || { sed -n '2,9p' "$0" >&2; exit 2; }
C=$(git rev-parse --verify "${ARGS[0]}^{commit}"); B=$(git rev-parse --verify "${ARGS[1]}^{commit}")
P=$(git rev-parse --verify "$C^1")
say() { [ $QUIET = 1 ] || echo "$@"; }
if ! git merge-base --is-ancestor "$B" "$P"; then echo "cas-check: $B is not an ancestor of $C's parent" >&2; exit 2; fi
OUT=$(git merge-tree --write-tree --no-messages --name-only --merge-base="$B" "$P" "$C" 2>&1) && RC=0 || RC=$?
[ $RC -le 1 ] || { echo "cas-check: git merge-tree failed: $OUT" >&2; exit 2; }
T=${OUT%%$'\n'*}; CT=$(git rev-parse "$C^{tree}"); BAD=(); NOTE=()
mapfile -t CONF < <(printf '%s\n' "$OUT" | tail -n +2 | grep -v '^$' | sort -u)
# Overlapping edits (merge conflicts): redo that file with the commit's side winning each overlap; whatever the merge
# still adds over the commit is a parent line it lost outside the overlaps.
TMP=$(mktemp -d "${TMPDIR:-/tmp}/cas-check.XXXXXX"); trap 'rm -rf "$TMP"' EXIT
blob() { git cat-file blob "$1:$2" > "$3" 2>/dev/null || : > "$3"; }
for f in "${CONF[@]}"; do
  blob "$B" "$f" "$TMP/b"; blob "$P" "$f" "$TMP/p"; blob "$C" "$f" "$TMP/c"
  git merge-file -p --theirs "$TMP/p" "$TMP/b" "$TMP/c" > "$TMP/m" || true
  if cmp -s "$TMP/m" "$TMP/c"; then NOTE+=("$f"); else BAD+=("$f"); diff -U1 "$TMP/c" "$TMP/m" | tail -n +3 > "$TMP/d.${#BAD[@]}" || true; fi
done
mapfile -t DIFF < <(git diff --name-only "$C" "$T" | grep -vxF -f <(printf '%s\n' "${CONF[@]}" "") || true)
[ ${#NOTE[@]} = 0 ] || say "cas-check: note: overlapping edits in ${NOTE[*]} taken as the commit's (only lines outside the overlaps are checked)"
if [ ${#DIFF[@]} = 0 ] && [ ${#BAD[@]} = 0 ]; then say "cas-check: OK ${C:0:8} (base ${B:0:8}): no lines of its parent lost"; exit 0; fi
echo "cas-check: CLOBBER ${C:0:8} (base ${B:0:8}): it loses changes its parent had (+ = lines the commit dropped):"
if [ ${#DIFF[@]} -gt 0 ]; then
  git --no-pager diff --stat "$C" "$T" -- "${DIFF[@]}" | sed 's/^/  /'
  [ $QUIET = 1 ] || git --no-pager diff -U1 --no-color "$C" "$T" -- "${DIFF[@]}" | sed 's/^/  /' | head -n 200
fi
for i in "${!BAD[@]}"; do echo "  ${BAD[$i]} (overlapping edits)"; [ $QUIET = 1 ] || sed 's/^/    /' "$TMP/d.$((i+1))" | head -n 60; done
exit 1
