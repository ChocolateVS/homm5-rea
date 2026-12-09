#!/usr/bin/env bash
# Hands a commit to the CI loop on the build server without waiting for GitHub (docs/AGENT_RULES.md "Remote verification"):
#   tools/remote/ci-push.sh [REV]     (default main; call it after each push of main, e.g. from the coordinator's watch script)
# It becomes refs/heads/main of the server's ~/h5ci/ci/repo.git; the loop picks it up within 15 s. The loop also polls
# GitHub's main once a minute, so this is only a shortcut (and the way in when GitHub is unreachable).
set -euo pipefail
HOST="${H5_REMOTE_HOST:-server}"
REV="$(git rev-parse --verify "${1:-main}^{commit}")"
git push -q "$HOST:h5ci/ci/repo.git" "+$REV:refs/heads/main"
echo "CI: $(git rev-parse --short "$REV") handed to $HOST (tools/remote/ci-status.sh [--wait $(git rev-parse --short "$REV")])"
