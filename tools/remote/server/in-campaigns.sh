#!/usr/bin/env bash
# The campaign sweep inside an h5ci-camp container (h5ci.sh campaigns; tools/remote/campaign-sweep.sh): /work = the
# sources, /gamedata/<set> = the installs (read-only), /out = the results (/out/<set>/<campaign>.txt, the raw
# `h5tool campaign-complete` output that tools/dev/campaign-sweep.sh --table-only reads), /ctl = this folder.
# H5CI_SETS = "mmh stock" (or one), H5CI_ONLY = campaigns to play (empty = the sweep's lists), H5CI_JOBS = processes
# at a time, H5CI_EXTRA = extra campaign-complete arguments. Exit 0 = every campaign ran (won or not), 3 = no build.
set -uo pipefail
cd /work || exit 3
SETS="${H5CI_SETS:-mmh stock}"; JOBS="${H5CI_JOBS:-2}"
MMH_SET="C1 C2 C3 C4 C5 C6 A1C1 A1C2 A1C3 A2C0 A2C1 A2C2 A2C3"; STOCK_SET="A2C0 A2C1 A2C2 A2C3"   # = tools/dev/campaign-sweep.sh
[ -f global.json ] || printf '{ "sdk": { "version": "8.0.415", "rollForward": "latestPatch" } }\n' > global.json
t0=$(date +%s)
dotnet build src/H5.Tool/H5.Tool.csproj -c Release -o /tmp/tool -nologo -v q -p:UseSharedCompilation=false >/out/build.log 2>&1 \
  || { tail -20 /out/build.log; echo "BUILD FAILED"; exit 3; }
echo "h5tool built ($(( $(date +%s) - t0 )) s)"
list=""
for s in $SETS; do
  case $s in mmh) all=$MMH_SET ;; stock) all=$STOCK_SET ;; *) echo "unknown set $s"; exit 2 ;; esac
  mkdir -p "/out/$s"
  for c in $all; do
    [ -n "${H5CI_ONLY:-}" ] && ! printf ' %s ' ${H5CI_ONLY//,/ } | grep -q " $c " && continue
    list+="$s $c"$'\n'
  done
done
# The longest campaigns first (A2C1, C6, A2C3, A2C2: 25 - 30 min on a PC), so the tail of the run is short.
list=$(printf '%s' "$list" | awk '{p = ($2 ~ /^(A2C1|C6|A2C3|A2C2|C5)$/) ? 0 : 1; print p, $0}' | sort -s -k1,1n | cut -d' ' -f2-)
one() {
  local s=$1 c=$2 t=$(date +%s)
  H5_GAME_DIR=/gamedata/$s dotnet /tmp/tool/h5tool.dll campaign-complete "$c" ${H5CI_EXTRA:-} >"/out/$s/$c.txt" 2>&1
  echo "[$s] $c done ($(( $(date +%s) - t )) s): $(grep -cE '^[AC][0-9C]* +M[0-9]+ .* Won ' "/out/$s/$c.txt") won"
}
export -f one
printf '%s\n' "$list" | grep . | xargs -P "$JOBS" -L 1 bash -c 'one "$0" "$1"'
echo "sweep done ($(( $(date +%s) - t0 )) s)"
