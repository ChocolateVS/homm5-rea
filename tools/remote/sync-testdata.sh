#!/usr/bin/env bash
# Copies the install files the TESTS read beyond what the game server has (deploy/server/sync-gamedata.sh: paks, mods,
# campaigns, maps, presets) to the build server's private ~/h5ci/testdata/<set>/ (mode 700; mounted read-only into the
# test containers next to the server's game data). Today: the music folder (MusicSelectionTests) and video/ (movie lists).
#   tools/remote/sync-testdata.sh                         both installs at their default places
#   tools/remote/sync-testdata.sh stock|mmh ["<install folder>"]
# Re-run when an install changes or a new test needs another loose folder (add it to DIRS). Never commit game data.
set -euo pipefail
HOST="${H5_REMOTE_HOST:-server}"
DIRS="music video"          # matched ignoring case
sync() { # SET INSTALL
  local set=$1 src=$2 names=() d
  cd "$src"
  for d in *; do [ -d "$d" ] && case " $DIRS " in *" ${d,,} "*) names+=("$d") ;; esac; done
  [ ${#names[@]} -gt 0 ] || { echo "nothing to copy in $src" >&2; return 1; }
  echo "$set: copying ${names[*]} ($(du -csh "${names[@]}" | tail -1 | cut -f1)) from $src"
  tar -c "${names[@]}" | ssh "$HOST" "set -e; B=\$HOME/h5ci/testdata; mkdir -p -m 700 \$B; chmod 700 \$B; rm -rf \$B/$set.new; mkdir \$B/$set.new
    tar -x -C \$B/$set.new; chmod -R u=rwX,go= \$B/$set.new; rm -rf \$B/$set; mv \$B/$set.new \$B/$set; du -sh \$B/$set"
}
case "${1:-}" in
  "") sync stock "G:/HoMM 5 - Tribes of the East"; sync mmh "G:/HoMM 5 - Tribes of the East (5.5)" ;;
  stock) sync stock "${2:-G:/HoMM 5 - Tribes of the East}" ;;
  mmh) sync mmh "${2:-G:/HoMM 5 - Tribes of the East (5.5)}" ;;
  *) sed -n '2,8p' "$0"; exit 2 ;;
esac
