#!/usr/bin/env bash
# Builds and (re)starts the hosted h5server (docs/MULTIPLAYER.md, "Online (hosted server)").
#   deploy/server/deploy.sh [git-rev]        (default HEAD; run from the repository; "--dirty" = HEAD plus the
#                                            uncommitted changes of tracked files, for testing before a commit)
# Sends the sources of <git-rev> (src/, Directory.Build.props, deploy/server/) to the server's app folder
# ($H5_DEPLOY_HOST, default "server"; $H5_DEPLOY_DIR, default /opt/containers/config/apps/h5reborn-web) as server-src/
# (git-ignored there), then `docker compose up -d --build h5reborn-server`. The image is built on the server.
set -euo pipefail
REV=${1:-HEAD}
HOST=${H5_DEPLOY_HOST:-server}
DIR=${H5_DEPLOY_DIR:-/opt/containers/config/apps/h5reborn-web}
cd "$(git rev-parse --show-toplevel)"
if [ "$REV" = "--dirty" ]; then
  SHA="$(git rev-parse --short HEAD)+dirty"
  src() { tar -c --exclude=bin --exclude=obj src Directory.Build.props deploy/server; }
else
  SHA=$(git rev-parse --short "$REV")
  src() { git archive --format=tar "$REV" src Directory.Build.props deploy/server; }
fi
echo "deploying h5server from $SHA to $HOST:$DIR"
src | ssh "$HOST" "set -e; cd '$DIR'; rm -rf server-src.new; mkdir server-src.new; tar -x -C server-src.new; echo $SHA > server-src.new/REVISION; rm -rf server-src; mv server-src.new server-src"
ssh "$HOST" "cd '$DIR' && docker compose build h5reborn-server && docker compose up -d h5reborn-server h5reborn-server-stock && sleep 5 && docker logs --tail 3 h5reborn-server && docker logs --tail 3 h5reborn-server-stock"
