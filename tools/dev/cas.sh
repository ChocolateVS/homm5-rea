#!/usr/bin/env bash
# Usage: tools/dev/cas.sh (-m MSG | -F FILE) [--base REV] [-C WORKTREE] [--ref REF] [--dry-run] (--all | [--] PATH...)
# The one way helpers commit to main. Takes YOUR change only (BASE -> your worktree's files, for the PATHs given or,
# with --all, every changed/untracked file), applies it as a patch (git apply --cached --3way) onto the CURRENT main in
# a private index, refuses on conflicts, commits, verifies that main -> new commit removes and adds exactly the lines
# your patch removes and adds (per file, context ignored: the clobber check), then moves main by compare-and-swap.
#   --base     the commit your worktree started from (default: the worktree's HEAD)
#   -C         the worktree (default: the checkout you run it from)
#   --ref      the branch to move (default refs/heads/main)
#   --dry-run  do everything except moving the branch; prints the commit it would have made
# The message gets the "Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>" trailer if it lacks one (override: H5_CAS_TRAILER).
# Exit: 0 done; 1 refused (conflict, empty patch, verify failure); 3 lost the race (the branch moved: rerun cas.sh,
# re-test first with tools/dev/quick.sh --base <new main> if the new commits touch your area); 2 usage.
set -euo pipefail
usage() { sed -n '2,13p' "$0" >&2; exit 2; }
WT=""; BASE=""; REF=refs/heads/main; DRY=0; ALL=0; MSG=""; MSGF=""; PATHS=()
TRAILER=${H5_CAS_TRAILER:-"Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>"}
while [ $# -gt 0 ]; do case "$1" in
  -m) MSG=$2; shift;; -F) MSGF=$2; shift;; --base) BASE=$2; shift;; -C) WT=$2; shift;; --ref) REF=$2; shift;;
  --dry-run) DRY=1;; --all) ALL=1;; -h|--help) sed -n '2,13p' "$0"; exit 0;;
  --) shift; PATHS+=("$@"); break;; -*) echo "cas.sh: unknown option $1" >&2; usage;; *) PATHS+=("$1");; esac; shift; done
[ -n "$MSG$MSGF" ] || { echo "cas.sh: give -m MSG or -F FILE" >&2; usage; }
[ $ALL = 1 ] || [ ${#PATHS[@]} -gt 0 ] || { echo "cas.sh: give the PATHs to commit, or --all" >&2; usage; }
[ $ALL = 0 ] || [ ${#PATHS[@]} = 0 ] || { echo "cas.sh: --all and PATHs exclude each other" >&2; usage; }
[ -n "$MSGF" ] && MSG=$(cat "$MSGF")
WT=$(git -C "${WT:-.}" rev-parse --show-toplevel); cd "$WT"
BASE=$(git rev-parse --verify "${BASE:-HEAD}^{commit}")
TMP=$(mktemp -d "${TMPDIR:-/tmp}/cas.XXXXXX"); trap 'rm -rf "$TMP"' EXIT
g() { GIT_INDEX_FILE="$TMP/$1" git "${@:2}"; }

# ---- 1. your patch: BASE -> worktree files ----
if [ $ALL = 1 ]; then
  mapfile -t PATHS < <({ git diff --name-only --no-renames "$BASE" --; git ls-files --others --exclude-standard; } | sort -u)
  [ ${#PATHS[@]} -gt 0 ] || { echo "cas.sh: nothing changed since ${BASE:0:8}" >&2; exit 1; }
  echo "cas.sh: --all takes: ${PATHS[*]}" >&2
fi
g wt read-tree "$BASE"
g wt add -A -- "${PATHS[@]}"
# New scripts (#! first line) are committed executable even where the file system has no x bit (Windows).
while IFS= read -r f; do
  [ -z "$f" ] || [ "$(head -c2 "$f" 2>/dev/null)" != "#!" ] || g wt update-index --chmod=+x -- "$f"
done < <(g wt diff --cached --name-only --diff-filter=A "$BASE")
WTT=$(g wt write-tree)
git diff --binary --no-renames --full-index "$BASE" "$WTT" > "$TMP/patch"
[ -s "$TMP/patch" ] || { echo "cas.sh: your paths do not differ from ${BASE:0:8}: nothing to commit" >&2; exit 1; }
FILES=$(git diff --name-only --no-renames "$BASE" "$WTT")

# ---- 2. onto the current branch tip, in a private index ----
OLD=$(git rev-parse --verify "$REF^{commit}")
g new read-tree "$OLD"
if ! g new apply --cached --3way --binary "$TMP/patch" 2> "$TMP/apply.err"; then
  echo "cas.sh: REFUSED: your patch does not apply cleanly on ${REF#refs/heads/} ${OLD:0:8}:" >&2
  sed 's/^/  /' "$TMP/apply.err" >&2
  echo "  Merge main's current version of those files into your worktree by hand, re-test, rerun cas.sh." >&2
  exit 1
fi
if [ -n "$(g new ls-files -u)" ]; then echo "cas.sh: REFUSED: conflicts in: $(g new ls-files -u | cut -f2 | sort -u | tr '\n' ' ')" >&2; exit 1; fi
NT=$(g new write-tree)
[ "$NT" != "$(git rev-parse "$OLD^{tree}")" ] || { echo "cas.sh: REFUSED: ${REF#refs/heads/} ${OLD:0:8} already has your change; nothing to commit" >&2; exit 1; }

# ---- 3. clobber check: OLD -> NT must remove/add exactly the lines BASE -> WTT does (per file, context ignored) ----
lines() {  # "file<TAB>-line" / "file<TAB>+line" / file mode and binary markers, sorted (order and context ignored)
  git diff -U0 --no-color --no-ext-diff --no-renames "$1" "$2" | awk '
    /^diff --git /{ f=$0; sub(/^diff --git a\//,"",f); sub(/ b\/.*$/,"",f); hdr=1; next }
    hdr && /^(new|deleted) file mode|^Binary files/ { print f "\t" $0; next }
    hdr && /^(index |old mode|new mode|--- |\+\+\+ )/ { if ($0 ~ /^(old|new) mode/) print f "\t" $0; next }
    /^@@/ { hdr=0; next }
    !hdr && /^[-+]/ { print f "\t" $0 }' | LC_ALL=C sort
}
lines "$BASE" "$WTT" > "$TMP/want"; lines "$OLD" "$NT" > "$TMP/got"
if ! cmp -s "$TMP/want" "$TMP/got"; then
  echo "cas.sh: REFUSED: main -> the new commit is not your patch (< only in your patch, > only in the commit;" >&2
  echo "  a '>' line starting with '-' would remove someone else's line):" >&2
  diff "$TMP/want" "$TMP/got" | grep '^[<>]' | head -n 25 | sed 's/^/  /' >&2
  exit 1
fi
GOT=$(git diff --name-only --no-renames "$OLD" "$NT")
[ "$GOT" = "$FILES" ] || { echo "cas.sh: REFUSED: commit touches other files than your patch:" >&2; diff <(echo "$FILES") <(echo "$GOT") >&2; exit 1; }
# Files nobody else changed since BASE (binary ones included) must come out byte-identical to yours.
while IFS= read -r f; do
  [ "$(git rev-parse -q --verify "$OLD:$f" || true)" = "$(git rev-parse -q --verify "$BASE:$f" || true)" ] || continue
  [ "$(git rev-parse -q --verify "$NT:$f" || true)" = "$(git rev-parse -q --verify "$WTT:$f" || true)" ] || { echo "cas.sh: REFUSED: $f differs from your file" >&2; exit 1; }
done <<< "$FILES"

# ---- 4. commit + compare-and-swap ----
case "$MSG" in *"$TRAILER"*) ;; *) MSG=$(printf '%s\n' "$MSG" | git interpret-trailers --trailer "$TRAILER");; esac
NEW=$(printf '%s\n' "$MSG" | git commit-tree "$NT" -p "$OLD")
echo "cas.sh: ${NEW:0:8} on ${OLD:0:8}, verified: $(echo "$FILES" | wc -l) file(s), +$(grep -c $'\t+' "$TMP/got" || true)/-$(grep -c $'\t-' "$TMP/got" || true) lines" >&2
if [ $DRY = 1 ]; then echo "cas.sh: --dry-run: ${REF#refs/heads/} not moved" >&2; echo "$NEW"; exit 0; fi
[ -z "${H5_CAS_TEST_HOOK:-}" ] || eval "$H5_CAS_TEST_HOOK"   # tests only: e.g. move the branch to lose the race
if ! git update-ref -m "cas.sh: $(printf '%s' "$MSG" | head -n1 | cut -c1-80)" "$REF" "$NEW" "$OLD" 2> "$TMP/ur.err"; then
  echo "cas.sh: LOST THE RACE: ${REF#refs/heads/} moved from ${OLD:0:8} to $(git rev-parse --short "$REF") meanwhile; nothing changed." >&2
  echo "  Rerun the same cas.sh command (re-test first with tools/dev/quick.sh --base $(git rev-parse --short "$REF") if the new commits touch your files)." >&2
  exit 3
fi
echo "cas.sh: ${REF#refs/heads/} ${OLD:0:8} -> ${NEW:0:8}" >&2
echo "$NEW"
