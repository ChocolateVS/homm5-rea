# Sourced by tools/remote/*.sh: the caller's side of a run on the build server (docs/AGENT_RULES.md "Remote verification").
# Host: $H5_REMOTE_HOST (default the ssh alias "server"). Everything on it lives in ~/h5ci and in h5ci-* containers.
H5R_HOST="${H5_REMOTE_HOST:-server}"
H5R_HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
H5R_SSH=(ssh -o BatchMode=yes -o ServerAliveInterval=30 "$H5R_HOST")

# Quotes its arguments for the remote shell.
h5r_q() { local a out=""; for a in "$@"; do out+=" $(printf '%q' "$a")"; done; printf '%s' "$out"; }

# h5r_resolve REV|--dirty -> H5R_REV (the commit or tree to archive), H5R_SHA (short name), H5R_DIRTY.
# --dirty = HEAD plus the uncommitted changes of tracked files (and of files added to the index; neither the index nor the tree is touched).
h5r_resolve() {
  H5R_DIRTY=false
  if [ "$1" = "--dirty" ]; then
    # A tree built in a private index: HEAD + the changes of tracked files + files added to the index (also `git add -N`).
    local idx tree; idx="$(mktemp -u)"
    tree="$(export GIT_INDEX_FILE="$idx"; git read-tree HEAD && git add -u \
      && { env -u GIT_INDEX_FILE git diff --name-only --diff-filter=A -z HEAD | xargs -0 -r git add --; } && git write-tree)" \
      || { rm -f "$idx"; echo "error: could not snapshot the working tree" >&2; return 1; }
    rm -f "$idx"
    H5R_REV="$tree"; H5R_SHA="$(git rev-parse --short HEAD)"
    # A clean tree is HEAD itself: the commit is archived (its id in the archive: the server can coalesce the run).
    if [ "$tree" = "$(git rev-parse 'HEAD^{tree}')" ]; then H5R_REV="$(git rev-parse HEAD)"; else H5R_DIRTY=true; H5R_SHA+="+dirty"; fi
  else
    H5R_REV="$(git rev-parse --verify "$1^{commit}")" || return 1
    H5R_SHA="$(git rev-parse --short "$H5R_REV")"
  fi
}

# h5r_begin: makes the run folder on the server (ctl/ = tools/remote/server of THIS checkout, src.tgz = the sources of
# H5R_REV) and the build image if its recipe changed. Sets H5R_RUN (remote path) and H5R_IMAGE; installs the cleanup trap.
h5r_begin() {
  local tag id
  tag="$(cat "$H5R_HERE/Dockerfile" "$H5R_HERE/../web/workload-rollback.json" | git hash-object --stdin | cut -c1-12)"
  H5R_IMAGE="h5ci-sdk:$tag"
  id="$(date +%Y%m%d-%H%M%S)-${H5R_SHA%+dirty}-$$"
  H5R_RUN="$(tar -c -C "$H5R_HERE" server Dockerfile -C "$H5R_HERE/../web" workload-rollback.json | "${H5R_SSH[@]}" "
    set -e; RUN=\$HOME/h5ci/runs/$id; mkdir -p \$RUN/ctl \$RUN/image; tar -x -C \$RUN/image
    mv \$RUN/image/server/* \$RUN/ctl/; rmdir \$RUN/image/server; bash \$RUN/ctl/h5ci.sh sweep
    if ! docker image inspect $H5R_IMAGE >/dev/null 2>&1; then
      echo 'building the build image $H5R_IMAGE (first run with this recipe: a few minutes)' >&2
      docker build -q -t $H5R_IMAGE \$RUN/image >&2 && docker tag $H5R_IMAGE h5ci-sdk:latest
    fi
    echo \$RUN")" || { echo "error: could not prepare the run on $H5R_HOST" >&2; return 1; }
  trap h5r_end EXIT
  trap 'exit 130' INT TERM HUP
  # H5R_EXCLUDE: top-level folders a run does not read (beta/ = the 75 MB packaged build: 17 s of upload against 4 s).
  local ex=() e; for e in ${H5R_EXCLUDE:-}; do ex+=(":(exclude)$e"); done
  git archive --format=tar "$H5R_REV" ${ex:+. "${ex[@]}"} | gzip -1 | "${H5R_SSH[@]}" "cat > $H5R_RUN/src.tgz" \
    || { echo "error: could not send the sources" >&2; return 1; }
}

# h5r_run ARGS...: `h5ci.sh ARGS` on the server with the image; output streamed; returns its exit code. A pty makes the
# remote side die with this one (Ctrl-C, a killed helper), and its own trap removes the containers.
h5r_run() {
  ssh -tt -o BatchMode=yes -o ServerAliveInterval=30 -o LogLevel=ERROR "$H5R_HOST" \
    "H5CI_IMAGE=$H5R_IMAGE H5CI_BUILD_GAME=${H5CI_BUILD_GAME:-1} bash $H5R_RUN/ctl/h5ci.sh$(h5r_q "$@")" </dev/null | sed -u 's/\r$//'
  return "${PIPESTATUS[0]}"
}

h5r_end() {
  [ -n "${H5R_RUN:-}" ] || return 0
  "${H5R_SSH[@]}" "bash $H5R_RUN/ctl/h5ci.sh cancel $H5R_RUN" </dev/null >/dev/null 2>&1 || true
  H5R_RUN=""
}

# h5r_queue_note: the server's line, and the runs in it whose commit H5R_REV (or HEAD, for --dirty) contains or is
# contained in. Full runs are coalesced by the server (h5ci.sh coal_step): the newest commit runs, the ones it contains pass with it.
h5r_queue_note() {
  local mine id st sha ahead=0 full
  mine=$(git rev-parse -q --verify "$H5R_REV^{commit}" 2>/dev/null || git rev-parse HEAD)
  while read -r id st; do
    [ -n "$id" ] && [ "$id" != "$(basename "$H5R_RUN")" ] || continue
    ahead=$((ahead + 1))
    sha=$(printf '%s\n' "$id" | sed -n 's/^[0-9]\{8\}-[0-9]\{6\}-\([0-9a-f]\{7,40\}\)-[0-9]*$/\1/p; s/^ci-.*-\([0-9a-f]\{7,40\}\)$/\1/p')
    full=$(git rev-parse -q --verify "$sha^{commit}" 2>/dev/null) || continue
    if [ "$full" = "$mine" ]; then echo "note: $id in the server's line ($st) tests this same commit"
    elif git merge-base --is-ancestor "$full" "$mine" 2>/dev/null; then echo "note: $id in the server's line ($st) tests $sha, which this commit contains (coalesced: it passes with this one)"
    elif git merge-base --is-ancestor "$mine" "$full" 2>/dev/null; then echo "note: $id in the server's line ($st) tests $sha, which contains this commit (coalesced: this one passes with it)"; fi
  done < <("${H5R_SSH[@]}" "bash $H5R_RUN/ctl/h5ci.sh queue" </dev/null 2>/dev/null)
  [ $ahead -gt 0 ] && echo "server: $ahead run(s) in line before this one"
  return 0
}
