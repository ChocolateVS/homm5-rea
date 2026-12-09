#!/usr/bin/env bash
# The CI loop's results (docs/AGENT_RULES.md "Remote verification"; also https://<site>/ci/status.json and /ci/<sha>.log).
#   tools/remote/ci-status.sh                 state, the last run in full, the runs before it; exit 1 when the last run is not green
#   tools/remote/ci-status.sh --json          status.json as it is
#   tools/remote/ci-status.sh --log [SHA]     the log of a run (default: the running or the last one)
#   tools/remote/ci-status.sh --wait SHA [S]  wait (default 2 h) for a run that contains SHA: exit 0 green, 1 red, 2 no result yet
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
CI='python3 $HOME/h5ci/ci/ctl/ci.py'
case "${1:-}" in
  "") "${H5R_SSH[@]}" "$CI status" ;;
  --json) "${H5R_SSH[@]}" "$CI status --json" ;;
  --log) "${H5R_SSH[@]}" "$CI log$(h5r_q "${@:2}")" ;;
  --wait) [ $# -ge 2 ] || { sed -n '2,7p' "$0"; exit 2; }
          "${H5R_SSH[@]}" "$CI wait$(h5r_q "$(git rev-parse --verify "$2^{commit}" 2>/dev/null || echo "$2")" "${@:3}")" ;;
  *) sed -n '2,7p' "$0"; exit 2 ;;
esac
