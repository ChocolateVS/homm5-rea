#!/usr/bin/env bash
# Usage: tools/dev/wt.sh NAME [REV] [--discard]
# Warm per-helper worktree: creates G:/H5Reborn-wt/NAME, or resets the existing one to REV (default: main),
# KEEPING bin/ obj/ and game/.godot (all git-ignored), so the next build is incremental instead of cold.
# Tracked edits or untracked files left in it make the reset refuse unless --discard is given.
# Prints the worktree path on stdout (everything else goes to stderr):  cd "$(tools/dev/wt.sh myname)"
# One NAME = one helper; never share a NAME between two running helpers.
set -euo pipefail
ROOT=${H5_WT_ROOT:-G:/H5Reborn-wt}; REPO=${H5_REPO:-G:/H5Reborn}
NAME=""; REV=main; DISCARD=0
for a in "$@"; do case "$a" in --discard) DISCARD=1;; -*) echo "wt.sh: unknown option $a" >&2; exit 2;; *) if [ -z "$NAME" ]; then NAME=$a; else REV=$a; fi;; esac; done
[ -n "$NAME" ] || { sed -n '2,7p' "$0" >&2; exit 2; }
case "$NAME" in */*|*\\*|.*) echo "wt.sh: NAME must be a plain folder name" >&2; exit 2;; esac
WT="$ROOT/$NAME"; mkdir -p "$ROOT"
SHA=$(git -C "$REPO" rev-parse --verify "$REV^{commit}")
if [ -e "$WT/.git" ]; then
  if [ -n "$(git -C "$WT" status --porcelain)" ]; then
    if [ $DISCARD = 1 ]; then git -C "$WT" reset -q --hard >&2; git -C "$WT" clean -qfd >&2
    else echo "wt.sh: $WT has uncommitted changes (commit them, or pass --discard):" >&2; git -C "$WT" status --short >&2; exit 1; fi
  fi
  git -C "$WT" -c advice.detachedHead=false checkout -q --detach "$SHA" >&2
  echo "wt.sh: reset $WT to $REV ($(git -C "$WT" rev-parse --short HEAD)), build outputs kept" >&2
else
  git -C "$REPO" worktree prune >&2 || true
  git -C "$REPO" -c advice.detachedHead=false worktree add -q --detach "$WT" "$SHA" >&2
  echo "wt.sh: created $WT at $REV ($(git -C "$WT" rev-parse --short HEAD)); first build is cold" >&2
fi
echo "$WT"
