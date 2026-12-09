#!/usr/bin/env bash
# Copies the game files h5server needs from a local install to the server's git-ignored ./gamedata folder (mode 750,
# not served by nginx, mounted read-only into the container). Never commit game data anywhere.
#   deploy/server/sync-gamedata.sh ["G:/HoMM 5 - Tribes of the East (5.5)"] [gamedata-folder-name]
# What and why: data/*.pak, UserMODs/*.h5u|*.zip and UserCampaigns/*.h5c are the mounted archives and make up the data
# fingerprint (GameInstall.DataFingerprint: names + sizes), so ALL of them are copied, sound archives included;
# Maps/*.h5m are the user maps rooms may pick ("user:<name>"), DuelPresets/*.h5p the user duel presets.
# Nothing else (exe, video, music, profiles, index.bin) is read by the server.
set -euo pipefail
SRC=${1:-"G:/HoMM 5 - Tribes of the East (5.5)"}
NAME=${2:-gamedata}
HOST=${H5_DEPLOY_HOST:-server}
DIR=${H5_DEPLOY_DIR:-/opt/containers/config/apps/h5reborn-web}
cd "$SRC"
files=()
for pat in 'data/*.pak' 'UserMODs/*.h5u' 'UserMODs/*.zip' 'UserCampaigns/*.h5c' 'Maps/*.h5m' 'DuelPresets/*.h5p'; do
  for f in $pat; do [ -f "$f" ] && files+=("$f"); done
done
echo "copying ${#files[@]} files ($(du -ch "${files[@]}" | tail -1 | cut -f1)) to $HOST:$DIR/$NAME"
ssh "$HOST" "set -e; cd '$DIR'; rm -rf '$NAME.new'; mkdir -m 750 '$NAME.new'"
tar -c "${files[@]}" | ssh "$HOST" "set -e; cd '$DIR/$NAME.new'; tar -x; mkdir -p data UserMODs UserCampaigns Maps DuelPresets; chmod -R u=rwX,g=rX,o= .; cd ..; rm -rf '$NAME.old'; [ -d '$NAME' ] && mv '$NAME' '$NAME.old' || true; mv '$NAME.new' '$NAME'; rm -rf '$NAME.old'; chmod 750 '$NAME'"
ssh "$HOST" "cd '$DIR/$NAME' && find . -type f | wc -l && du -sh ."
