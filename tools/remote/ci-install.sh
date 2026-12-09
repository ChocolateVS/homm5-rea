#!/usr/bin/env bash
# Installs / updates the CI loop on the build server (docs/AGENT_RULES.md "Remote verification").
#   tools/remote/ci-install.sh              install tools/remote/server of this checkout as ~/h5ci/ci/ctl and (re)start the service
#   tools/remote/ci-install.sh --stop       stop and disable the service (state and results stay)
#   tools/remote/ci-install.sh --start      enable and start it again
#   tools/remote/ci-install.sh --retest     forget the last tested commit: the current main is run again
# The service is the systemd user unit h5ci (server/ci.py loop; `journalctl --user -u h5ci` on the server). It watches
# main (GitHub over https + what tools/remote/ci-push.sh sends), tests every new head on both data sets, deploys the
# web build and the game servers when everything passed, bisects when not. Afterwards it keeps itself up to date from
# each green commit, so this script is only needed once (or to force a version).
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
UNIT='[Unit]
Description=H5Reborn CI loop (tools/remote/server/ci.py)
After=docker.service network-online.target

[Service]
ExecStart=/usr/bin/python3 -u %h/h5ci/ci/ctl/ci.py loop
Restart=always
RestartSec=10
Nice=10

[Install]
WantedBy=default.target'
case "${1:-}" in
  --stop)  "${H5R_SSH[@]}" 'systemctl --user disable --now h5ci; systemctl --user is-active h5ci || true'; exit 0 ;;
  --start) "${H5R_SSH[@]}" 'systemctl --user enable --now h5ci; systemctl --user is-active h5ci'; exit 0 ;;
  --retest) "${H5R_SSH[@]}" 'systemctl --user stop h5ci; python3 - <<PY
import json, os
p = os.path.expanduser("~/h5ci/ci/status/status.json")
st = json.load(open(p)); st["lastTested"] = None; json.dump(st, open(p, "w"), indent=1)
PY
systemctl --user start h5ci; systemctl --user is-active h5ci'; exit 0 ;;
  "") ;;
  *) sed -n '2,10p' "$0"; exit 2 ;;
esac
tar -c -C "$H5R_HERE" server Dockerfile -C "$H5R_HERE/../web" workload-rollback.json | "${H5R_SSH[@]}" "
  set -e; CI=\$HOME/h5ci/ci; mkdir -p \$CI/ctl \$CI/image \$CI/status \$HOME/h5ci/runs \$HOME/.config/systemd/user
  T=\$(mktemp -d -p \$CI); tar -x -C \$T
  systemctl --user stop h5ci 2>/dev/null || true
  rm -rf \$CI/ctl/*; mv \$T/server/* \$CI/ctl/; mv \$T/Dockerfile \$T/workload-rollback.json \$CI/image/; rm -rf \$T
  [ -d \$CI/repo.git ] || git init -q --bare -b main \$CI/repo.git
  cat > \$HOME/.config/systemd/user/h5ci.service <<'UNIT'
$UNIT
UNIT
  systemctl --user daemon-reload; systemctl --user enable --now h5ci; sleep 2; systemctl --user is-active h5ci"
echo "h5ci installed on $H5R_HOST; tools/remote/ci-status.sh shows the results"
