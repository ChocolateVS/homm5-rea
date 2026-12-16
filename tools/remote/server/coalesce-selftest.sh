#!/usr/bin/env bash
# Self-test of h5ci.sh's coalescing of full runs (coal_*), on the build server (git, gzip, python3; no containers):
#   ssh server 'bash ~/h5ci/<run>/ctl/coalesce-selftest.sh'   or from a checkout: bash tools/remote/server/coalesce-selftest.sh
# A scratch H5CI_DIR with a little history c1 -> c2 -> c3 and a side branch c1 -> c4, fake waiting runs (a sleeping
# process named h5ci.sh each) and tickets in the line.
set -uo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
TMP=$(if [ -d "$HOME/h5ci" ]; then mktemp -d "$HOME/h5ci/tmp-coal.XXXXXX"; else mktemp -d; fi); export H5CI_DIR=$TMP/base H5CI_APP_DIR=$TMP/app H5CI_CI_REPO=$TMP/none
PIDS=()
trap 'for p in "${PIDS[@]}"; do pkill -P "$p"; kill "$p"; done 2>/dev/null; rm -rf "$TMP"' EXIT
. "$HERE/h5ci.sh"
coal_ctrs() { :; }
FAILS=0
check() { if eval "$2"; then echo "ok   $1"; else echo "FAIL $1"; FAILS=$((FAILS + 1)); fi; }

R=$TMP/repo; git init -q "$R"; g() { git -C "$R" -c user.name=t -c user.email=t@t "$@"; }
c() { echo "$1" > "$R/f.txt"; g add f.txt; g commit -qm "$1"; g rev-parse HEAD; }
C1=$(c one); C2=$(c two); C3=$(c three); g checkout -q -b side "$C1"; C4=$(c four)
mkdir -p "$TMP/fake" "$BASE/queue" "$BASE/runs"; printf 'sleep 600\n' > "$TMP/fake/h5ci.sh"
T=1797000000000000000
# mk ID REV TICKET_OFFSET [h5ci args...]: a waiting run of REV.
mk() {
  local id=$1 rev=$2 off=$3; shift 3
  mkdir -p "$BASE/runs/$id"; git -C "$R" archive --format=tar "$rev" | gzip -1 > "$BASE/runs/$id/src.tgz"
  bash "$TMP/fake/h5ci.sh" test "$BASE/runs/$id" "$@" & PIDS+=($!)
  echo $! > "$BASE/runs/$id/pid"
  echo "$! $id full - -" > "$BASE/queue/$((T + off))-$!"
}
mk r1 "$C1" 1000 --sets "stock mmh"
mk r1s "$C1" 1500 --sets stock
mk r2 "$C2" 2000 --sets "stock mmh"
mk r4 "$C4" 2500 --sets "stock mmh"
mk r3 "$C3" 3000 --sets "stock mmh"
mk r5 "$C1" 3500 --sets "stock mmh" --filter X
mk r6 "$C2" 3600 --sets stock
g rev-list "$C3" > "$BASE/runs/r3/ancestors"; g rev-list "$C4" > "$BASE/runs/r4/ancestors"
sleep 0.3
ids() { awk '{print $1}' | sort | paste -sd' '; }
check "c3 covers its ancestors' runs (not the side branch, not the filtered one)" '[ "$(coal_covered_by_me r3 | awk "{print \$2}" | ids)" = "r1 r1s r2 r6" ]'
check "c2 is covered by c3, so it covers nothing itself" '[ -z "$(coal_covered_by_me r2)" ]'
check "the side branch c4 covers c1's runs" '[ "$(coal_covered_by_me r4 | awk "{print \$2}" | ids)" = "r1 r1s" ]'
check "a stock-only run does not cover a both-sets run" '! coal_covers "$(coal_cands | awk "\$2==\"r6\"")" "$(coal_cands | awk "\$2==\"r2\"")"'
SLOT_TICKET=$(ls -d "$BASE"/queue/$((T + 3000))-*); coal_step r3 >/dev/null
first=$(slot_list | awk '$4 == "short" {print $1; exit} NR == 1 {f = $1} END {if (f != "") print f}' | head -1)
check "the head's ticket moved before the oldest run it covers (also for an older h5ci.sh's pick)" '[ "$first" = "$SLOT_TICKET" ] && [ "$(cut -d" " -f2 "$first")" = r3 ]'
# r3 gets the slot: claim, then pass.
RUN3=$BASE/runs/r3; KFULL=x; coal_claim "$RUN3" r3 >/dev/null
check "claimed runs are no candidates of another head" '[ "$(coal_covered_by_me r4 | awk "{print \$2}" | ids)" = "" ]'
for s in stock mmh; do mkdir -p "$RUN3/$s/out"; echo '{"ok": true, "failures": []}' > "$RUN3/$s/out/summary.json"; done
echo "[stock] Passed! 1" > "$RUN3/console.log"
coal_finish "$RUN3" r3 "$C3" 1 >/dev/null
served() { # ID SETS IMAGE -> 0 when a waiting h5ci.sh of ID is answered from the cache (plan: MODE none)
  local kf kc; read -r kf kc < <(python3 "$HERE/tree-key.py" keys "$BASE/runs/$1/src.tgz" "$(IMAGE=$3 cache_salt)")
  KFULL=$kf KCODE=$kc sets=$2 plan; [ "$MODE" = none ] && grep -q "^covered by ${C3:0:8}" "$CACHE/pass/${2%% *}-$kf/meta"
}
check "after the pass, each covered run is answered PASS covered by c3" 'served r1 "stock mmh" h5ci-sdk:latest && served r1s stock h5ci-sdk:latest && served r2 "stock mmh" h5ci-sdk:latest'
check "the side branch's run is not answered" '! served r4 "stock mmh" h5ci-sdk:latest'
check "claims are released" '[ -z "$(ls "$COAL/claimed" 2>/dev/null)" ]'
# A failing head: its covered runs are marked nocover and are candidates no more.
rm -f "$SLOT_TICKET"   # r3 is done: its ticket goes (slot_release)
rm -rf "$CACHE"; mk r7 "$C3" 4000 --sets "stock mmh"; g rev-list "$C3" > "$BASE/runs/r7/ancestors"; sleep 0.2
RUN7=$BASE/runs/r7; coal_claim "$RUN7" r7 >/dev/null
check "a new head claims the runs still in line" '[ "$(awk "{print \$1}" "$RUN7/covers" | ids)" = "r1 r1s r2 r6" ]'
coal_finish "$RUN7" r7 "$C3" 0 >/dev/null
check "after a failure the covered runs run themselves" '[ "$(ls "$COAL/nocover" | ids)" = "r1 r1s r2 r6" ] && [ -z "$(coal_covered_by_me r4)" ] && ! served r1 "stock mmh" h5ci-sdk:latest'
echo "coalesce self-test: $([ $FAILS = 0 ] && echo PASS || echo "FAIL ($FAILS)")"
exit $((FAILS > 0))
