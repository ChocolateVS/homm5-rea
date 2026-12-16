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
# Concurrent protocol bumps: your patch moves `public const int Version` in $PROTO from A to P while main moved it
# from A to M. Then your bump is renumbered onto main's: Version = M+(P-A), your "/// n:" doc lines become
# "/// n-A+M:" after main's ones (main's last line gives up the closing </summary>), "protocol n"/"Version n" in the
# message likewise. Everything else in the file still merges 3-way or is refused; a decreased Version is refused.
PROTO=${H5_CAS_PROTO:-src/H5.Net/Protocol.cs}; RENUM=0; APPLYX=()
pver() { git cat-file blob "$1:$PROTO" 2>/dev/null | grep -E '^[[:space:]]*public const int Version = [0-9]+;' | sed -E 's/.*= ([0-9]+);.*/\1/' || true; }
if printf '%s\n' "$FILES" | grep -qxF -- "$PROTO"; then
  PA=$(pver "$BASE"); PP=$(pver "$WTT"); PM=$(pver "$OLD")
  if [ -n "$PA" ] && [ -n "$PP" ] && [ -n "$PM" ] && [ "$PP" != "$PA" ] && [ "$PM" != "$PA" ]; then
    case "$PA$PP$PM" in *$'\n'*) echo "cas.sh: REFUSED: $PROTO has more than one Version line" >&2; exit 1;; esac
    [ "$PP" -gt "$PA" ] && [ "$PM" -gt "$PA" ] || { echo "cas.sh: REFUSED: $PROTO Version went down (base $PA, yours $PP, main $PM)" >&2; exit 1; }
    PN=$((PM + PP - PA)); RENUM=1; APPLYX=(--exclude="$PROTO")
    for r in b:$BASE w:$WTT o:$OLD; do git cat-file blob "${r#*:}:$PROTO" > "$TMP/p.${r%%:*}"; done
    # split FILE -> FILE.s (doc entries > A and the Version line replaced by one marker; </summary> taken off the line
    # before), FILE.mid (those entries), FILE.v (the Version line). Exit 1 when the shape is not the expected one.
    split_proto() { awk -v A="$PA" -v out="$1" '
      { L[NR]=$0 } /^[[:space:]]*public const int Version = [0-9]+;/ { v=NR }
      END { if (!v) exit 1
        s=v; for (i=v-1; i>0 && L[i] ~ /^[[:space:]]*\/\/\//; i--) { t=L[i]; if (match(t, /^[[:space:]]*\/\/\/ [0-9]+:/)) { n=substr(t,RSTART,RLENGTH); gsub(/[^0-9]/,"",n); if (n+0 > A+0) s=i } }
        for (i=s; i<v; i++) print L[i] > (out ".mid"); print L[v] > (out ".v")
        for (i=1; i<s; i++) { t=L[i]; if (i==s-1) sub(/<\/summary>$/,"",t); print t > (out ".s") }
        print "@@H5CAS_VERSION@@" > (out ".s"); for (i=v+1; i<=NR; i++) print L[i] > (out ".s") }' "$1"; }
    for x in b w o; do : > "$TMP/p.$x.mid"; split_proto "$TMP/p.$x" || { echo "cas.sh: REFUSED: no Version line in $PROTO ($x)" >&2; exit 1; }; done
    [ ! -s "$TMP/p.b.mid" ] && [ -s "$TMP/p.w.mid" ] && [ -s "$TMP/p.o.mid" ] && grep -q '</summary>$' "$TMP/p.w.mid" && [ "$(tail -n1 "$TMP/p.o.mid" | grep -c '</summary>$')" = 1 ] \
      || { echo "cas.sh: REFUSED: $PROTO Version bump without the expected '/// $((PA+1)): ...</summary>' doc lines (yours or main's)" >&2; exit 1; }
    if ! git merge-file -p "$TMP/p.w.s" "$TMP/p.b.s" "$TMP/p.o.s" > "$TMP/p.m.s" 2>/dev/null; then
      echo "cas.sh: REFUSED: $PROTO conflicts with main beyond the Version bump; merge it by hand" >&2; exit 1; fi
    [ "$(grep -cx '@@H5CAS_VERSION@@' "$TMP/p.m.s")" = 1 ] || { echo "cas.sh: REFUSED: $PROTO Version marker lost in the merge" >&2; exit 1; }
    sed '$ s#</summary>$##' "$TMP/p.o.mid" > "$TMP/p.o.mid2"
    awk -v A="$PA" -v P="$PP" -v M="$PM" '{ if (match($0, /^[[:space:]]*\/\/\/ [0-9]+:/)) { h=substr($0,1,RLENGTH); n=h; gsub(/[^0-9]/,"",n)
        if (n+0 > A+0 && n+0 <= P+0) { sub(/[0-9]+:$/, (n-A+M) ":", h); $0 = h substr($0, RLENGTH+1) } } print }' "$TMP/p.w.mid" > "$TMP/p.w.mid2"
    sed -E "s/= [0-9]+;/= $PN;/" "$TMP/p.w.v" > "$TMP/p.n.v"
    awk -v f1="$TMP/p.o.mid2" -v f2="$TMP/p.w.mid2" -v f3="$TMP/p.n.v" '
      $0 == "@@H5CAS_VERSION@@" { while ((getline l < f1) > 0) print l; while ((getline l < f2) > 0) print l; while ((getline l < f3) > 0) print l; next } { print }' "$TMP/p.m.s" > "$TMP/p.r"
    # the clobber check's expectation for $PROTO: your bump's lines as they are renumbered
    { bl=$(awk -v v="$(cat "$TMP/p.b.v")" '$0==v{print prev; exit} {prev=$0}' "$TMP/p.b")
      printf '%s\t-%s\x01%s\t-%s\n' "$PROTO" "$bl" "$PROTO" "$(tail -n1 "$TMP/p.o.mid")"
      printf '%s\t+%s\x01%s\t+%s\n' "$PROTO" "${bl%</summary>}" "$PROTO" "$(tail -n1 "$TMP/p.o.mid2")"
      printf '%s\t-%s\x01%s\t-%s\n' "$PROTO" "$(cat "$TMP/p.b.v")" "$PROTO" "$(cat "$TMP/p.o.v")"
      printf '%s\t+%s\x01%s\t+%s\n' "$PROTO" "$(cat "$TMP/p.w.v")" "$PROTO" "$(cat "$TMP/p.n.v")"
      awk -v f="$PROTO" 'NR == FNR { w[FNR] = $0; next } w[FNR] != $0 { print f "\t+" w[FNR] "\001" f "\t+" $0 }' "$TMP/p.w.mid" "$TMP/p.w.mid2"
    } > "$TMP/renum.map"
    OLDMSG=$MSG
    for ((n = PP; n > PA; n--)); do MSG=$(printf '%s\n' "$MSG" | sed -E "s/\\b([Pp]rotocol|PROTOCOL|[Vv]ersion) $n\\b/\\1 $((n - PA + PM))/g"); done
    echo "cas.sh: $PROTO: main bumped Version $PA -> $PM meanwhile; yours $PA -> $PP renumbered to $PN (doc lines $((PA+1))..$PP -> $((PM+1))..$PN)" >&2
    [ "$MSG" = "$OLDMSG" ] || diff <(printf '%s\n' "$OLDMSG") <(printf '%s\n' "$MSG") | grep '^[<>]' | sed 's/^/  message: /' >&2 || true
  fi
fi
if ! g new apply --cached --3way --binary "${APPLYX[@]}" "$TMP/patch" 2> "$TMP/apply.err"; then
  echo "cas.sh: REFUSED: your patch does not apply cleanly on ${REF#refs/heads/} ${OLD:0:8}:" >&2
  sed 's/^/  /' "$TMP/apply.err" >&2
  echo "  Merge main's current version of those files into your worktree by hand, re-test, rerun cas.sh." >&2
  exit 1
fi
if [ -n "$(g new ls-files -u)" ]; then echo "cas.sh: REFUSED: conflicts in: $(g new ls-files -u | cut -f2 | sort -u | tr '\n' ' ')" >&2; exit 1; fi
if [ $RENUM = 1 ]; then
  g new update-index --add --cacheinfo "$(git ls-tree "$WTT" -- "$PROTO" | cut -d' ' -f1),$(git hash-object -w --no-filters "$TMP/p.r"),$PROTO"
fi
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
if [ $RENUM = 1 ]; then
  awk 'NR == FNR { i = index($0, "\001"); m[substr($0, 1, i - 1)] = substr($0, i + 1); next } { print (($0 in m) ? m[$0] : $0) }' \
    "$TMP/renum.map" "$TMP/want" | LC_ALL=C sort > "$TMP/want2"; mv "$TMP/want2" "$TMP/want"
fi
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
