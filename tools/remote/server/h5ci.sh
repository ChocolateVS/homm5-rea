#!/usr/bin/env bash
# Server side of tools/remote/*.sh (docs/AGENT_RULES.md "Remote verification"). Runs on the build server, as the
# login user, from a run folder that tools/remote/lib.sh filled: RUN/ctl/ (this folder) and RUN/src.tgz (the sources).
#   h5ci.sh test RUN [--sets "stock mmh"] [--filter X] [--cpus N] [--mem MB] [--env K=V]... [--origin O] [--no-cache]
#                                                     one container: one build, the tests on every data set (or the result cache)
#   h5ci.sh web  RUN [--interp] [--deploy] [--cpus N] [--mem MB] [--sha S]     tools/web/build.sh -> RUN/dist
#   h5ci.sh campaigns RUN [--sets "mmh stock"] [--only LIST] [--jobs N] [--cpus N] [--mem MB] [--extra ARGS]
#                                                     the headless campaign sweep (in-campaigns.sh) -> RUN/camp: low
#                                                     priority, outside the build slot (see cmd_campaigns)
#   h5ci.sh deploy-site DIST                                                   site.new swap + restart of h5reborn-web
#   h5ci.sh clean RUN                                                          containers + folder of a run
#   h5ci.sh cancel RUN                                                         stops the waiting / running test of RUN, then clean
#   h5ci.sh queue                                                              the runs in line for the build slot, in turn order
# Rules it keeps: everything lives under $H5CI_DIR (~/h5ci) and in h5ci-* containers / images / volumes; the game data
# folders of the h5reborn-web app are mounted read-only; every container has a CPU and a memory cap; a container only
# starts while the host keeps MIN_FREE_MB available (it waits otherwise), and a watchdog removes ours when the host
# gets low on memory all the same. One build at a time on the whole server: every test / web call (the CI's and
# everyone's test.sh / web.sh) takes the one build slot, short runs first, else first come first served; a second run
# waits (and the result cache below answers what already passed). Containers get
# at most MAX_CPUS CPUs at a quarter of the normal CPU weight and niced, so the server's own services always win.
# No container may swap, and the AOT web build is refused here (its wasm-opt pass needs more memory than the cap).
set -uo pipefail
CTL="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BASE="${H5CI_DIR:-$HOME/h5ci}"
APP="${H5CI_APP_DIR:-/opt/containers/config/apps/h5reborn-web}"
IMAGE="${H5CI_IMAGE:-h5ci-sdk:latest}"
MIN_FREE_MB=3072
MAX_CPUS=6
MAX_TEST_CPUS=9   # a test container while h5ci-ghidra is idle (12 cores: 3 stay free, and ours yield, see run_ctr)
MAX_WEB_MB=6000
mkdir -p "$BASE"

data_dir() { case "$1" in stock) echo "$APP/gamedata-stock" ;; mmh) echo "$APP/gamedata" ;; *) return 1 ;; esac; }

# The install of a data set a test container sees at /gamedata/<set>: the game server's folders (paks, mods, campaigns, maps, presets) plus
# the loose folders only tests read (~/h5ci/testdata/<set>/: music, video; tools/remote/sync-testdata.sh), all read-only.
data_mounts() {
  local d
  for d in "$(data_dir "$1")"/*/ "$BASE/testdata/$1"/*/; do
    [ -d "$d" ] && printf '%s\n' -v "${d%/}:/gamedata/$1/$(basename "$d"):ro"
  done
}

# What the host can give without swapping anything out, in MB: MemAvailable plus the swap cache nobody maps
# (anon LRU - AnonPages - Shmem: clean copies of pages that are also in swap, dropped at no cost; MemAvailable leaves
# them out, and after a spell of memory pressure they are several GB for hours).
host_avail_mb() {
  awk '/^MemAvailable:/ {a=$2} /^Active\(anon\):/ {l+=$2} /^Inactive\(anon\):/ {l+=$2} /^AnonPages:/ {p=$2} /^Shmem:/ {s=$2}
       END {c = l - p - s; if (c < 0) c = 0; print int((a + c) / 1024)}' /proc/meminfo
}

# host_avail_mb minus what the running build containers (h5ci-test-*, h5ci-web-*) may still take (their cap - their
# current use), in MB. Other containers count with what they use now; the watchdog below covers their growth.
effective_avail_mb() {
  local avail pending=0 id lim cur
  avail=$(host_avail_mb)
  while read -r id lim; do
    [ -n "$id" ] && [ "$lim" -gt 0 ] 2>/dev/null || continue
    cur=$(cat "/sys/fs/cgroup/system.slice/docker-$id.scope/memory.current" 2>/dev/null || echo 0)
    pending=$((pending + (lim - cur) / 1048576))
  done < <(docker ps -q --no-trunc --filter 'name=^h5ci-(test|web)-' | xargs -r docker inspect -f '{{.Id}} {{.HostConfig.Memory}}' 2>/dev/null)
  [ "$pending" -lt 0 ] && pending=0
  echo $((avail - pending))
}

# Who holds memory back: the running build containers and their caps.
reservations() {
  docker ps --no-trunc --filter 'name=^h5ci-(test|web)-' --format '{{.Names}}' | xargs -r docker inspect -f '{{.Name}} {{.HostConfig.Memory}}' 2>/dev/null \
    | awk '$2 > 0 { sub("^/", "", $1); printf "%s%s (cap %d MB)", (n++ ? ", " : ""), $1, $2 / 1048576 }'
}

# start_when_room NEED_MB WAIT_S CMD...: runs CMD (which must start the containers and return) once NEED_MB fit above
# MIN_FREE_MB; one starter at a time. Returns 75 when the room never came.
start_when_room() {
  local need=$1 wait_s=$2 t0 avail said=0; shift 2
  t0=$(date +%s)
  while :; do
    exec 9>"$BASE/ram.lock"; flock 9
    avail=$(effective_avail_mb)
    if [ $((avail - need)) -ge "$MIN_FREE_MB" ]; then "$@"; local rc=$?; sleep 2; exec 9>&-; return $rc; fi
    exec 9>&-
    [ $(( $(date +%s) - t0 )) -ge "$wait_s" ] && return 75
    [ $said = 0 ] && { echo "waiting for memory: $avail MB to spare, $need MB wanted + $MIN_FREE_MB MB kept free; running: $(reservations)"; said=1; }
    sleep "${H5CI_ROOM_POLL_S:-20}"
  done
}

# The build slot. A ticket in $BASE/queue (named by its time, holding this shell's pid) is a place in the line; the
# slot is ours when ours is the first ticket of a live h5ci.sh and no build container of another run is up (that
# also covers runs started by a checkout that predates the slot). Tickets of dead shells are dropped by whoever sees
# them. slot_release (and every exit) gives it back.
# A ticket holds "PID RUN_ID CLASS ORIGIN SIG": CLASS "short" (a filtered run, or one the result cache cut down to the
# build + a few test classes: 1 - 2 min) goes before every "full" one; within a class, first come first served.
# ORIGIN / SIG (test.sh: the checkout a HEAD / --dirty run came from, and its sets + filter) are "-" otherwise.
# Tickets of an older h5ci.sh ("PID RUN_ID") count as full.
SLOT_TICKET="" SLOT_CLASS=full SLOT_ORIGIN=- SLOT_SIG=-
slot_release() { [ -n "$SLOT_TICKET" ] && rm -f "$SLOT_TICKET"; SLOT_TICKET=""; }
slot_write() { echo "$$ $1 $SLOT_CLASS $SLOT_ORIGIN $SLOT_SIG" > "$SLOT_TICKET"; }
# The live tickets, oldest first: "TICKET PID RUN_ID CLASS ORIGIN SIG" (dead shells' tickets are dropped).
slot_list() {
  local t pid id cls org sig
  for t in "$BASE"/queue/*; do
    [ -e "$t" ] || continue
    read -r pid id cls org sig < "$t" 2>/dev/null || continue
    if ! grep -qa h5ci.sh "/proc/$pid/cmdline" 2>/dev/null; then rm -f "$t"; continue; fi
    echo "$t $pid $id ${cls:-full} ${org:--} ${sig:--}"
  done
}
# slot_acquire RUN_ID WAIT_S -> 0 the slot is ours; 75 the turn never came; 10 slot_hook (if defined) said while
# waiting that the run needs no slot any more (it is answered from the result cache).
slot_acquire() {
  local id=$1 wait_s=$2 t0 t first other said="" k=0
  [ "${H5CI_SLOT:-1}" = 1 ] || return 0
  mkdir -p "$BASE/queue"
  SLOT_TICKET="$BASE/queue/$(date +%s%N)-$$"; slot_write "$id"
  trap slot_release EXIT
  t0=$(date +%s)
  while :; do
    [ $k = 0 ] && supersede "$id"
    [ "${COAL_ME:-0}" = 1 ] && [ "$SLOT_CLASS" = full ] && coal_step "$id"
    if [ $k -gt 0 ] && declare -F slot_hook >/dev/null; then slot_hook || { slot_release; return 10; }; slot_write "$id"; fi
    k=$((k + 1))
    first=$(slot_list | awk '$4 == "short" {print $1; exit} NR == 1 {f = $1} END {if (f != "") print f}' | head -1)
    other=$(docker ps --filter 'name=^h5ci-(test|web)-' --format '{{.Names}}' | grep -v -- "-$id" | head -1)
    if [ "$first" = "$SLOT_TICKET" ] && [ -z "$other" ]; then [ -n "$said" ] && echo "the build slot is ours after $(( $(date +%s) - t0 )) s"; return 0; fi
    [ -e "$SLOT_TICKET" ] || slot_write "$id"
    [ $(( $(date +%s) - t0 )) -ge "$wait_s" ] && { slot_release; return 75; }
    t="waiting for the build slot (one build at a time): ${other:-$(cut -d' ' -f2 "$first" 2>/dev/null)} $([ -n "$other" ] && echo is running || echo goes first); $(slot_list | awk -v me="$SLOT_TICKET" '
      $1 == me {mine = NR; mc = $4} {c[NR] = $4}
      END {n = 0; for (i = 1; i <= NR; i++) if (i != mine && (c[i] == "short" && (mc != "short" || i < mine) || mc != "short" && i < mine)) n++; print n}') run(s) in line before this one"
    [ "$t" != "$said" ] && { echo "$t"; said=$t; }
    # The head of the line looks every 3 s: it then starts before the waiting runs of an older h5ci.sh (10 s, oldest first).
    if [ "$first" = "$SLOT_TICKET" ]; then sleep 3; else sleep 10; fi
  done
}

# supersede RUN_ID: a HEAD / --dirty run of a checkout replaces that checkout's older runs with the same sets and filter
# that still wait for the slot (they test a state the checkout has moved on from). Those end with exit 76.
# Runs of an explicit commit, the CI's and every run that has a container are never touched.
supersede() {
  local id=$1 t pid oid cls org sig
  [ "$SLOT_ORIGIN" != - ] || return 0
  while read -r t pid oid cls org sig; do
    [ "$oid" != "$id" ] && [ "$org" = "$SLOT_ORIGIN" ] && [ "$sig" = "$SLOT_SIG" ] || continue
    [ "$t" \< "$SLOT_TICKET" ] || continue
    docker ps -q --filter "name=^h5ci-(test|web)-$oid" | grep -q . && continue
    [ -d "$BASE/runs/$oid" ] || continue
    echo "$id" > "$BASE/runs/$oid/superseded"; kill -TERM "$pid" 2>/dev/null && echo "superseded: $oid (an older run of this checkout, still in line) is dropped"
  done < <(slot_list)
}

# ---- Coalescing of full runs (successive commits of one line of history) ----
# Full runs in line whose commit another full run in line contains are not run on their own: the newest such run (a
# "head": no run in line contains it) takes the place of the oldest run it covers (its ticket is renamed to sort just
# before that one's, which every h5ci.sh, also an older one, follows), and when it passes, each run it covered at the
# moment it got the slot is answered PASS "covered by <rev>" through the result cache (an entry under the covered run's
# own sources key, so a waiting h5ci.sh of any version picks it up). When it fails (or gives no result), the covered runs
# are marked "nocover" and run themselves, from their old (front) places in the line. Runs that come in while it runs
# join the next pick. Only unfiltered runs of a commit (not --dirty) without --env / --no-cache, class full, waiting
# (no container), whose data sets the head's include. "A contains B": B is in A's run folder's `ancestors` (test.sh,
# `git rev-list`), else the CI's clone says so (merge-base --is-ancestor). The commit of a run is the one `git archive`
# wrote into src.tgz (git get-tar-commit-id). H5CI_COALESCE=0 turns it off.
COAL="$BASE/coal"
# coal_info RUN_ID PID -> "REV|SETS|OK|IMAGE" (OK 1 = may be coalesced); kept in $COAL/info/RUN_ID.
coal_info() {
  local id=$1 pid=$2 f="$COAL/info/$1" rev="" sets="stock mmh" ok=1 img=h5ci-sdk:latest a i args=()
  [ -s "$f" ] && { cat "$f"; return 0; }
  [ -f "$BASE/runs/$id/src.tgz" ] || return 1
  mapfile -d '' args < "/proc/$pid/cmdline" 2>/dev/null || return 1
  for ((i = 0; i < ${#args[@]}; i++)); do case "${args[i]}" in
    */h5ci.sh) [ "${args[i+1]:-}" = test ] || ok=0 ;;
    --sets) sets=${args[i+1]:-} ;; --filter|--env|--no-cache) ok=0 ;; esac; done
  img=$(tr '\0' '\n' < "/proc/$pid/environ" 2>/dev/null | sed -n 's/^H5CI_IMAGE=//p' | head -1); img=${img:-h5ci-sdk:latest}
  rev=$(gzip -dc "$BASE/runs/$id/src.tgz" 2>/dev/null | git get-tar-commit-id 2>/dev/null)
  [ -n "$rev" ] || ok=0
  mkdir -p "$COAL/info"; echo "${rev:--}|$sets|$ok|$img" > "$f.$$" && mv "$f.$$" "$f"; cat "$f"
}
# coal_contains HEAD_ID HEAD_REV REV -> 0 when HEAD_REV contains REV (or is it).
declare -A COAL_ANC=()
coal_contains() {
  local k="$2 $3" r=1
  [ -n "${COAL_ANC[$k]:-}" ] && return "${COAL_ANC[$k]}"
  if [ "$2" = "$3" ]; then r=0
  elif [ -f "$BASE/runs/$1/ancestors" ]; then grep -qx "$3" "$BASE/runs/$1/ancestors" && r=0
  fi
  [ $r = 1 ] && git --git-dir "${H5CI_CI_REPO:-$BASE/ci/repo.git}" merge-base --is-ancestor "$3" "$2" 2>/dev/null && r=0
  COAL_ANC[$k]=$r; return $r
}
# coal_claimed RUN_ID -> 0 when a live run has claimed it (it waits for that run's result).
coal_claimed() {
  local by pid; by=$(cat "$COAL/claimed/$1" 2>/dev/null) || return 1
  pid=$(cat "$BASE/runs/$by/pid" 2>/dev/null)
  [ -n "$pid" ] && grep -qa h5ci.sh "/proc/$pid/cmdline" 2>/dev/null
}
coal_ctrs() { docker ps --filter 'name=^h5ci-(test|web)-' --format '{{.Names}}'; }
# coal_cands: the waiting full runs that may be coalesced, oldest ticket first: "TICKET RUN_ID REV SETS IMAGE" (sets with ",").
coal_cands() {
  local t pid id cls org sig info rev sets ok img ctrs
  ctrs=$(coal_ctrs)
  while read -r t pid id cls org sig; do
    [ "$cls" = full ] && [ ! -e "$COAL/nocover/$id" ] || continue
    coal_claimed "$id" && continue
    info=$(coal_info "$id" "$pid") || continue
    IFS='|' read -r rev sets ok img <<< "$info"
    [ "$ok" = 1 ] && ! grep -q -- "-$id" <<< "$ctrs" || continue
    echo "$t $id $rev ${sets// /,} $img"
  done < <(slot_list)
}
# coal_covers "T_HEAD ID REV SETS" "T_OTHER ID REV SETS" -> 0 when the first run covers the second: its commit contains
# the other's, its sets include the other's, and for the same commit the older ticket covers the newer.
coal_covers() {
  local ht hid hrev hsets ot oid orev osets s
  read -r ht hid hrev hsets _ <<< "$1"; read -r ot oid orev osets _ <<< "$2"
  [ "$hid" != "$oid" ] || return 1
  for s in ${osets//,/ }; do case ",$hsets," in *",$s,"*) ;; *) return 1 ;; esac; done
  if [ "$hrev" = "$orev" ]; then [ "$(basename "$ht")" \< "$(basename "$ot")" ]; return; fi
  coal_contains "$hid" "$hrev" "$orev"
}
# coal_covered_by_me RUN_ID: the candidates this run covers (lines of coal_cands); none when another candidate covers it.
coal_covered_by_me() {
  local me="" c cands
  cands=$(coal_cands)
  me=$(awk -v id="$1" '$2 == id' <<< "$cands"); [ -n "$me" ] || return 0
  while IFS= read -r c; do [ -n "$c" ] && coal_covers "$c" "$me" && return 0; done <<< "$cands"
  while IFS= read -r c; do [ -n "$c" ] && coal_covers "$me" "$c" && echo "$c"; done <<< "$cands"
}
# coal_step RUN_ID (in slot_acquire): a head moves its ticket just before the oldest run it covers.
coal_step() {
  local cov oldest new
  cov=$(coal_covered_by_me "$1"); [ -n "$cov" ] || return 0
  oldest=$(awk '{print $1}' <<< "$cov" | xargs -n1 basename | sort | head -1)
  [ "$(basename "$SLOT_TICKET")" \< "$oldest" ] && return 0
  new="$BASE/queue/$(printf '%019d' $((10#${oldest%%-*} - 1)))-$$"
  mv "$SLOT_TICKET" "$new" 2>/dev/null || return 0
  SLOT_TICKET=$new
  echo "coalesced: this run covers $(wc -l <<< "$cov") older run(s) in line ($(awk '{print substr($3, 1, 8)}' <<< "$cov" | paste -sd' ')), and goes in the place of the oldest; they pass with it"
}
# coal_claim RUN RUN_ID: the runs covered at the moment this one got the slot -> RUN/covers ("RUN_ID REV SETS IMAGE").
coal_claim() {
  local c
  awk '{print $2, $3, $4, $5}' <<< "$(coal_covered_by_me "$2")" | grep . > "$1/covers" || { rm -f "$1/covers"; return 0; }
  mkdir -p "$COAL/claimed"
  for c in $(awk '{print $1}' "$1/covers"); do echo "$2" > "$COAL/claimed/$c"; done
  echo "coalesced: this run stands for $(grep -c . "$1/covers") older run(s) in line: $(awk '{print substr($2, 1, 8)}' "$1/covers" | paste -sd' ')"
}
# coal_finish RUN RUN_ID REV PASS(0|1): on a pass, a cache entry "covered by" for each covered run's sources (unless
# they are this run's own); otherwise the covered runs are marked nocover and run themselves.
coal_finish() {
  local run=$1 id=$2 rev=$3 ok=$4 cid crev csets cimg kf kc s d t salt n=0 names=""
  [ -s "$run/covers" ] || return 0
  mkdir -p "$COAL/nocover"
  while read -r cid crev csets cimg; do
    if [ "$ok" != 1 ] || [ ! -f "$BASE/runs/$cid/src.tgz" ]; then touch "$COAL/nocover/$cid"; continue; fi
    salt=$(IMAGE=$cimg cache_salt)
    read -r kf kc < <(python3 "$CTL/tree-key.py" keys "$BASE/runs/$cid/src.tgz" "$salt" 2>/dev/null) || { touch "$COAL/nocover/$cid"; continue; }
    for s in ${csets//,/ }; do
      d="$CACHE/pass/$s-$kf"
      [ "$kf" = "$KFULL" ] && [ -f "$d/summary.json" ] && continue
      grep -q '"ok": *true' "$run/$s/out/summary.json" 2>/dev/null || { touch "$COAL/nocover/$cid"; continue 2; }
      t="$d.tmp$$"; rm -rf "$t"; mkdir -p "$t"
      cp "$run/$s/out/summary.json" "$t/"; cp "$run/$s/out/results.txt" "$t/" 2>/dev/null
      { grep -a "^\[$s\]" "$run/console.log" 2>/dev/null; echo "[$s] (the results above are those of ${rev:0:8}, which contains this commit)"; } > "$t/console.txt"
      echo "covered by ${rev:0:8}: a newer commit that contains this one passed in run $id ($(date '+%Y-%m-%d %H:%M')); this commit itself was not run" > "$t/meta"
      rm -rf "$d"; mv "$t" "$d"
    done
    n=$((n + 1)); names+=" ${crev:0:8}"
  done < "$run/covers"
  awk '{print $1}' "$run/covers" | while read -r cid; do [ -n "$cid" ] && rm -f "$COAL/claimed/$cid"; done
  if [ "$ok" = 1 ]; then echo "coalesced: $n older run(s) in line pass as covered by this one:$names"
  else echo "coalesced: this run did not pass, so the $(grep -c . "$run/covers") older run(s) it covered run themselves (first in line)"; fi
}

# run_ctr NAME CPUS MEM_MB [docker run args...] IMAGE CMD...: detached, capped; `docker logs -f` / `docker wait` follow.
# No swap for the container (--memory-swap = --memory): a job that outgrows its cap is killed there and then. With swap
# allowed, the AOT web build's wasm-opt pushed 11 GB of the host into swap and stalled every other service on it.
# At most MAX_CPUS CPUs, a quarter of the default CPU weight (--cpu-shares 256) and the commands niced: under load
# the server's other containers get the CPU first.
run_ctr() {
  local name=$1 cpus=$2 mem=$3; shift 3
  [ "$cpus" -gt "$MAX_TEST_CPUS" ] 2>/dev/null && cpus=$MAX_TEST_CPUS
  docker run -d --init --name "$name" --cpus "$cpus" --cpu-shares 256 --memory "${mem}m" --memory-swap "${mem}m" \
    --user "$(id -u):$(id -g)" -v h5ci-nuget:/nuget "$@" >/dev/null
}

# watchdog NAME...: while these containers run, the host must keep LOW_MB available; three low samples in a row
# (30 s) and they are removed (the run then ends with "no result": exit 75), so a build never squeezes the host.
LOW_MB=$((MIN_FREE_MB - 256))
watchdog() {
  local low=0 avail
  while sleep 10; do
    avail=$(host_avail_mb)
    if [ "$avail" -lt "$LOW_MB" ]; then low=$((low + 1)); else low=0; fi
    if [ $low -ge 3 ]; then
      echo "the host is low on memory ($avail MB available): stopping $*"
      touch "$WATCHDOG_FLAG"; docker rm -f "$@" >/dev/null 2>&1; return
    fi
  done
}

extract() { mkdir -p "$2" && tar -xzf "$1" -C "$2"; }

# ---- The result cache ($BASE/cache; tree-key.py) ----
# A data set's full run that passed leaves pass/SET-FULLKEY (its summary, results, logs, console lines) and
# code/SET-CODEKEY. A later run of the same sources (FULLKEY: every file, the build image, the game data) gets that
# result at once, also while it waits in line (an identical run ahead of it passed). A run whose sources differ only
# outside the build's and the tests' inputs (CODEKEY: docs/ game/ web/ tools/ beta/ README.md left out) runs a short
# run: the build (solution + game project) and the test classes that read the checkout (tree-key.py repo-filter).
# Only unfiltered runs without --env are cached; failures never are. Entries live CACHE_DAYS days.
CACHE="$BASE/cache"; CACHE_DAYS=3
cache_salt() {
  local s d
  printf 'image %s\n' "$(docker image inspect -f '{{.Id}}' "$IMAGE" 2>/dev/null)"
  # The game data: names, sizes and times of the installs' files two levels down (paks, maps, mods, campaigns).
  for s in stock mmh; do for d in "$(data_dir "$s")" "$BASE/testdata/$s"; do
    find -L "$d" -maxdepth 2 -printf "$s %P %s %T@\n" 2>/dev/null
  done; done | sort | sha256sum | cut -c1-32
}
# plan: from SETS and the cache -> RUN_SETS (still to run), CACHED_SETS (answered), MODE full | short | none.
plan() {
  local s short=1; RUN_SETS="" CACHED_SETS="" MODE=full
  if [ -z "$KFULL" ]; then RUN_SETS=$sets; return; fi
  for s in $sets; do
    if [ -f "$CACHE/pass/$s-$KFULL/summary.json" ]; then CACHED_SETS+=" $s"; else RUN_SETS+=" $s"; [ -e "$CACHE/code/$s-$KCODE" ] || short=0; fi
  done
  RUN_SETS=${RUN_SETS# } CACHED_SETS=${CACHED_SETS# }
  if [ -z "$RUN_SETS" ]; then MODE=none; elif [ $short = 1 ]; then MODE=short; fi
}
cache_serve() { # RUN SET: the cached result into RUN/SET/out and on the screen
  local d="$CACHE/pass/$2-$KFULL"
  mkdir -p "$1/$2/out"; cp "$d"/* "$1/$2/out/" 2>/dev/null; rm -f "$1/$2/out/console.txt" "$1/$2/out/meta"
  echo "[$2] the result cache has these sources: $(cat "$d/meta")"
  cat "$d/console.txt"
  touch "$d"
}
cache_store() { # RUN SET RUN_ID MODE: a passed set into the cache
  local out="$1/$2/out" d="$CACHE/pass/$2-$KFULL" t
  [ -n "$KFULL" ] && grep -q '"ok": *true' "$out/summary.json" 2>/dev/null || return 0
  t="$d.tmp$$"; rm -rf "$t"; mkdir -p "$t" "$CACHE/code"
  cp "$out/summary.json" "$t/"; cp "$out/results.txt" "$out/build.log" "$t/" 2>/dev/null
  [ "$(stat -c %s "$out/test.log" 2>/dev/null || echo 0)" -lt 20000000 ] && cp "$out/test.log" "$t/" 2>/dev/null
  grep -a "^\[$2\]" "$1/console.log" > "$t/console.txt" 2>/dev/null
  echo "passed in run $3 ($([ "$4" = short ] && echo 'short run: build + the tests that read the checkout' || echo 'full run'), $(date '+%Y-%m-%d %H:%M'))" > "$t/meta"
  rm -rf "$d"; mv "$t" "$d"
  [ "$4" = full ] && echo "$3" > "$CACHE/code/$2-$KCODE"
  return 0
}

cmd_test() {
  local run=$1; shift
  local sets="stock mmh" filter="" cpus="" mem="" parallel=0 envs=() nocache=0
  while [ $# -gt 0 ]; do case "$1" in
    --sets) sets=$2; shift 2 ;; --filter) filter=$2; shift 2 ;; --cpus) cpus=$2; shift 2 ;; --mem) mem=$2; shift 2 ;; --parallel) parallel=1; shift ;; --env) envs+=(-e "$2"); shift 2 ;;
    --origin) SLOT_ORIGIN=$2; shift 2 ;; --no-cache) nocache=1; shift ;;
    *) echo "h5ci test: unknown argument $1" >&2; return 2 ;; esac; done
  local id s; id=$(basename "$run")
  echo $$ > "$run/pid"
  # Stopped (Ctrl-C, cancel, or a newer run of the same checkout: supersede): containers, ticket and folder go.
  on_stop() {
    local by; by=$(cat "$run/superseded" 2>/dev/null)
    docker ps -aq --filter "name=^h5ci-test-$id" | xargs -r docker rm -f >/dev/null 2>&1; kill $(jobs -p) 2>/dev/null; cmd_clean "$run"
    [ -n "$by" ] && { echo "remote test: not run: superseded by $by, a newer run of the same checkout"; exit 76; }
    exit 130
  }
  trap on_stop INT TERM HUP
  for s in $sets; do data_dir "$s" >/dev/null || { echo "unknown data set: $s" >&2; return 2; }; done
  SLOT_SIG=$(printf '%s|%s|%s' "$sets" "$filter" "${envs[*]}" | sha256sum | cut -c1-12)
  KFULL="" KCODE=""
  if [ $nocache = 0 ] && [ -z "$filter" ] && [ ${#envs[@]} = 0 ] && [ "${H5CI_CACHE:-1}" = 1 ]; then
    read -r KFULL KCODE < <(python3 "$CTL/tree-key.py" keys "$run/src.tgz" "$(cache_salt)" 2>/dev/null) || { KFULL="" KCODE=""; }
  fi
  plan
  SLOT_CLASS=full; [ $MODE != full ] || [ -n "$filter" ] && SLOT_CLASS=short
  # Coalescing (see coal_step): a run of a commit (src.tgz names it) without filter / --env / --no-cache.
  local rev; rev=$(gzip -dc "$run/src.tgz" 2>/dev/null | git get-tar-commit-id 2>/dev/null)
  COAL_ME=0; [ -n "$KFULL" ] && [ -n "$rev" ] && [ "${H5CI_COALESCE:-1}" = 1 ] && COAL_ME=1
  local t0 qrc=0; t0=$(date +%s)
  # While in line: an identical run that passed ahead of this one answers it; a full run of the same code makes it short.
  slot_hook() { plan; [ $MODE = none ] && return 1; [ $MODE != full ] || [ -n "$filter" ] && SLOT_CLASS=short; return 0; }
  if [ $MODE != none ]; then
    slot_acquire "$id" "${H5CI_SLOT_WAIT_S:-14400}" || qrc=$?
    [ $qrc = 75 ] && { echo "remote test: no turn on the build slot in time"; return 75; }
  fi
  [ $COAL_ME = 1 ] && coal_claim "$run" "$id"
  plan
  local fail=0 norun=0 rc
  for s in $CACHED_SETS; do cache_serve "$run" "$s"; grep -q '"ok": *true' "$run/$s/out/summary.json" || fail=1; done
  if [ $MODE = none ]; then
    [ $COAL_ME = 1 ] && coal_finish "$run" "$id" "$rev" "$([ $fail = 0 ] && echo 1 || echo 0)"
    slot_release
    local cov; cov=$(cat "$CACHE"/pass/*-"$KFULL"/meta 2>/dev/null | sed -n 's/^\(covered by [0-9a-f]*\).*/\1/p' | head -1)
    echo "remote test: $([ $fail = 0 ] && echo PASS || echo FAIL) ($sets; from the result cache${cov:+; $cov}; $(( $(date +%s) - t0 )) s)"
    return $fail
  fi
  local tfilter=$filter
  extract "$run/src.tgz" "$run/work" || return 1
  if [ $MODE = short ]; then
    if tfilter=$(python3 "$CTL/tree-key.py" repo-filter "$run/work"); then
      echo "short run: these sources differ from a passed full run only in docs/ game/ web/ tools/ beta/ (files the tests do not read): the build + the test classes that read the checkout"
    else MODE=full tfilter=$filter; fi
  fi
  # One container for the run: it builds once and tests every data set from that build, one set after the other,
  # 3 test processes at a time (in-test.sh). Memory cap 6000 MB (as the web build's): with 9 CPUs the test classes
  # that run side by side, each with its own databases, need more than the 4500 MB of the 6-CPU days (a test host
  # was killed there in 3 of 6 runs); the peak without a cap in the way was 5.8 GB, with both sets in one pool.
  # That pool is no faster than set after set (the CPUs are the limit: 360 - 368 s of tests either way).
  # (--parallel, once "a container a set at the same time", is ignored.)
  local each=${mem:-6000} name="h5ci-test-$id-all" mounts=() m
  for s in $RUN_SETS; do
    mkdir -p "$run/$s/out"; mounts+=(-v "$run/$s/out:/out/$s")
    while IFS= read -r m; do mounts+=("$m"); done < <(data_mounts "$s")
  done
  # The MMH 5.5 install is there in a stock-only run too: tests of 5.5 features run on stock data as well (H5_MMH_DIR).
  case " $RUN_SETS " in *" mmh "*) ;; *) while IFS= read -r m; do mounts+=("$m"); done < <(data_mounts mmh) ;; esac
  # CPUs: MAX_TEST_CPUS while the Ghidra container is idle, MAX_CPUS while it works, followed through the run (a Ghidra
  # job is ~10 s: one look at the start left a whole run on 6 CPUs, 250 s of tests a set against 185 s); or what
  # --cpus says, at most MAX_TEST_CPUS.
  local follow=0
  ghidra_cpus() { if docker top h5ci-ghidra 2>/dev/null | grep -q java; then echo "$MAX_CPUS"; else echo "$MAX_TEST_CPUS"; fi; }
  if [ -z "$cpus" ]; then cpus=$(ghidra_cpus); follow=1; fi
  [ "$cpus" -gt "$MAX_TEST_CPUS" ] 2>/dev/null && cpus=$MAX_TEST_CPUS
  start_ctr() {
    run_ctr "$name" "$cpus" "$each" -v "$run/work:/work" -v "$CTL:/ctl:ro" "${mounts[@]}" -e H5CI_SETS="$RUN_SETS" \
      "${envs[@]}" -e H5CI_FILTER="$tfilter" -e H5CI_BUILD_GAME="${H5CI_BUILD_GAME:-1}" \
      -w /work "$IMAGE" nice -n 10 bash /ctl/in-test.sh && echo "container started ($cpus cpus, $each MB)"
  }
  local wd
  WATCHDOG_FLAG="$run/low-memory"; watchdog "$name" & wd=$!
  cpu_follow() { local have=$cpus want; while sleep 10; do want=$(ghidra_cpus); [ "$want" = "$have" ] || { docker update --cpus "$want" "$name" >/dev/null 2>&1 && have=$want; }; done; }
  local cf=""; [ $follow = 1 ] && { cpu_follow & cf=$!; }
  if start_when_room "$each" "${H5CI_WAIT_S:-3600}" start_ctr; then
    docker logs -f "$name" 2>&1 | tee "$run/console.log"
    rc=$(docker wait "$name" 2>/dev/null || echo 125)
    [ "$(docker inspect -f '{{.State.OOMKilled}}' "$name" 2>/dev/null)" = true ] && echo "the container hit its memory cap ($each MB) and was killed"
    docker rm -f "$name" >/dev/null 2>&1
    [ "$rc" = 0 ] || fail=1
  else
    echo "could not start (memory: $(effective_avail_mb) MB available)"; norun=1
  fi
  kill $wd $cf 2>/dev/null; wait $wd $cf 2>/dev/null
  [ -e "$WATCHDOG_FLAG" ] && norun=1
  if [ $norun = 0 ]; then
    for s in $RUN_SETS; do cache_store "$run" "$s" "$id" "$MODE"; done
  fi
  # Before the slot goes: the covered runs waiting behind this one find their answer (or their nocover mark) first.
  [ $COAL_ME = 1 ] && coal_finish "$run" "$id" "$rev" "$([ $fail$norun = 00 ] && echo 1 || echo 0)"
  slot_release
  echo "remote test: $([ $fail$norun = 00 ] && echo PASS || echo FAIL) ($sets$([ $MODE = short ] && echo '; short run')$([ -n "$CACHED_SETS" ] && echo "; $CACHED_SETS from the result cache"); $(( $(date +%s) - t0 )) s)"
  [ -e "$WATCHDOG_FLAG" ] && return 75
  [ $fail = 0 ] && [ $norun = 1 ] && return 75
  return $fail
}
cmd_web() {
  local run=$1; shift
  local interp="" deploy=0 cpus=$MAX_CPUS mem=$MAX_WEB_MB sha=unknown dirty=false
  while [ $# -gt 0 ]; do case "$1" in
    --interp) interp=--interp; shift ;; --deploy) deploy=1; shift ;; --cpus) cpus=$2; shift 2 ;; --mem) mem=$2; shift 2 ;;
    --sha) sha=$2; shift 2 ;; --dirty) dirty=true; shift ;;
    *) echo "h5ci web: unknown argument $1" >&2; return 2 ;; esac; done
  local id name; id=$(basename "$run"); name="h5ci-web-$id"
  trap "docker rm -f $name >/dev/null 2>&1; kill \$(jobs -p) 2>/dev/null; cmd_clean '$run'; exit 130" INT TERM HUP
  # The AOT build is off on this server for good: wasm-opt over the 90 MB module needs more than 9 GB (killed at caps
  # of 6.8, 8 and 9 GB), and with swap it stalled the host. The site's AOT build comes from a PC (tools/web/build.sh).
  [ -n "$interp" ] || { echo "web build: the AOT build is off on this server (not enough memory); use --interp here, tools/web/build.sh on a PC for the site"; return 2; }
  [ "$mem" -gt "$MAX_WEB_MB" ] 2>/dev/null && mem=$MAX_WEB_MB
  [ "$cpus" -gt "$MAX_CPUS" ] 2>/dev/null && cpus=$MAX_CPUS
  slot_acquire "$id" "${H5CI_SLOT_WAIT_S:-14400}" || { echo "web build: no turn on the build slot in time"; return 75; }
  extract "$run/src.tgz" "$run/web/work" || return 1
  mkdir -p "$run/dist"
  local t0; t0=$(date +%s)
  start_web() {
    run_ctr "$name" "$cpus" "$mem" -v "$run/web/work:/work" -v "$run/dist:/dist" -w /work \
      -e H5_WEB_DOTNET_ROOT=/usr/share/dotnet -e H5_WEB_COMMIT="$sha" -e H5_WEB_DIRTY="$dirty" \
      -e H5_WEB_PUBLISH_ARGS="${H5_WEB_PUBLISH_ARGS:-}" -e BINARYEN_CORES="${H5CI_BINARYEN_CORES:-2}" "$IMAGE" bash -c \
      'nice -n 10 bash tools/web/build.sh --out /dist "$@"; rc=$?; echo "peak memory $(( $(cat /sys/fs/cgroup/memory.peak 2>/dev/null || echo 0) / 1048576 )) MB"; exit $rc' web $interp
  }
  # wasm-opt is the memory peak of the link (BINARYEN_CORES bounds its threads).
  start_when_room "$mem" "${H5CI_WAIT_S:-3600}" start_web || { echo "web build could not start (memory: $(effective_avail_mb) MB available)"; return 75; }
  echo "web build (interpreter; $cpus cpus, $mem MB)"
  docker logs -f "$name" > "$run/web.log" 2>&1 &
  local wd; WATCHDOG_FLAG="$run/low-memory"; watchdog "$name" & wd=$!
  local rc; rc=$(docker wait "$name" 2>/dev/null || echo 125)
  kill $wd 2>/dev/null; wait
  slot_release
  [ -e "$WATCHDOG_FLAG" ] && { docker rm -f "$name" >/dev/null 2>&1; echo "web build: stopped (host memory)"; return 75; }
  [ "$(docker inspect -f '{{.State.OOMKilled}}' "$name" 2>/dev/null)" = true ] && echo "the web build hit its memory cap ($mem MB) and was killed"
  docker rm -f "$name" >/dev/null 2>&1
  grep -E ' error |^error|warning NETSDK|^web build:|^peak memory' "$run/web.log" | cut -c1-600 | sort -u | tail -40
  if [ "$rc" != 0 ] || [ ! -f "$run/dist/index.html" ]; then echo "web build: FAIL (exit $rc, $(( $(date +%s) - t0 )) s); last lines:"; tail -12 "$run/web.log" | cut -c1-400; return 1; fi
  echo "web build: ok ($(( $(date +%s) - t0 )) s, $(du -sh "$run/dist" | cut -f1))"
  [ $deploy = 1 ] && { cmd_deploy_site "$run/dist" || return 1; }
  return 0
}

# The coordinator's swap: the new build becomes $APP/site in one rename; nginx mounts the folder itself, so the
# h5reborn-web container is restarted (the one existing container this tooling may touch). site/ci (the CI status
# pages, ci-loop.sh) is carried over.
# campaigns RUN: the headless campaign sweep of RUN's sources (tools/remote/campaign-sweep.sh). It must not hold up the
# test line, so it takes no build slot and is the lowest priority on the host: CAMP_CPUS CPUs (default 3 = what a test
# run's MAX_TEST_CPUS leaves of the 12), CPU weight 64 (a test container's is 256), nice 19, and a small memory cap
# (CAMP_MB; it counts with what it uses now, so a test run's start_when_room still finds its 6000 MB + MIN_FREE_MB).
# One sweep at a time (camp.lock); the watchdog removes it when the host runs low on memory (exit 75).
CAMP_CPUS=3 CAMP_MB=3000
cmd_campaigns() {
  local run=$1; shift
  local sets="mmh stock" only="" jobs="" cpus=$CAMP_CPUS mem=$CAMP_MB extra="" id rc mounts=() m s
  while [ $# -gt 0 ]; do case "$1" in
    --sets) sets=$2; shift 2 ;; --only) only=$2; shift 2 ;; --jobs) jobs=$2; shift 2 ;; --cpus) cpus=$2; shift 2 ;;
    --mem) mem=$2; shift 2 ;; --extra) extra=$2; shift 2 ;;
    *) echo "h5ci campaigns: unknown argument $1" >&2; return 2 ;; esac; done
  [ "$cpus" -gt "$CAMP_CPUS" ] 2>/dev/null && cpus=$CAMP_CPUS
  jobs=${jobs:-$cpus}
  id=$(basename "$run"); echo $$ > "$run/pid"
  local name="h5ci-camp-$id"
  trap 'docker rm -f "$name" >/dev/null 2>&1; kill $(jobs -p) 2>/dev/null; cmd_clean "$run"; exit 130' INT TERM HUP
  exec 8>"$BASE/camp.lock"
  flock -n 8 || { echo "another campaign sweep runs on the server: waiting for it"; flock 8; }
  extract "$run/src.tgz" "$run/work" || return 1
  mkdir -p "$run/camp"
  for s in $sets; do data_dir "$s" >/dev/null || { echo "unknown data set: $s" >&2; return 2; }
    while IFS= read -r m; do mounts+=("$m"); done < <(data_mounts "$s"); done
  start_camp() {
    docker run -d --init --name "$name" --cpus "$cpus" --cpu-shares 64 --memory "${mem}m" --memory-swap "${mem}m" \
      --user "$(id -u):$(id -g)" -v h5ci-nuget:/nuget -v "$run/work:/work" -v "$CTL:/ctl:ro" -v "$run/camp:/out" "${mounts[@]}" \
      -e H5CI_SETS="$sets" -e H5CI_ONLY="$only" -e H5CI_JOBS="$jobs" -e H5CI_EXTRA="$extra" \
      -w /work "$IMAGE" nice -n 19 bash /ctl/in-campaigns.sh >/dev/null && echo "container started ($cpus cpus, $jobs at a time, $mem MB)"
  }
  local wd; WATCHDOG_FLAG="$run/low-memory"; watchdog "$name" & wd=$!
  if start_when_room "$mem" "${H5CI_WAIT_S:-3600}" start_camp; then
    # In the background + wait: a hang-up (the caller gone) runs the trap at once, not after the hours-long sweep.
    docker logs -f "$name" > >(tee "$run/console.log") 2>&1 & wait $!
    rc=$(docker wait "$name" 2>/dev/null || echo 125)
    [ "$(docker inspect -f '{{.State.OOMKilled}}' "$name" 2>/dev/null)" = true ] && echo "the container hit its memory cap ($mem MB) and was killed"
    docker rm -f "$name" >/dev/null 2>&1
  else rc=75; echo "could not start (memory: $(effective_avail_mb) MB available)"; fi
  kill $wd 2>/dev/null; wait $wd 2>/dev/null
  [ -e "$WATCHDOG_FLAG" ] && rc=75
  return "$rc"
}

cmd_deploy_site() {
  local dist=$1
  [ -f "$dist/index.html" ] && [ -f "$dist/godot.wasm" ] && [ -f "$dist/godot.pck" ] || { echo "deploy-site: $dist is not a web build" >&2; return 1; }
  # Never publish game data: a build output holds no archives of the original game.
  if find "$dist" -iname '*.pak' -o -iname '*.h5m' -o -iname '*.h5u' -o -iname '*.h5c' | grep -q .; then echo "deploy-site: $dist holds game data files, refusing" >&2; return 1; fi
  (
    set -e
    cd "$APP"
    rm -rf site.new site.old
    cp -a "$dist" site.new
    chmod -R u=rwX,go=rX site.new
    [ -d site/ci ] && cp -a site/ci site.new/ci
    mv site site.old
    mv site.new site
    rm -rf site.old
    docker compose restart h5reborn-web >/dev/null 2>&1
  ) || { echo "deploy-site: FAILED" >&2; return 1; }
  echo "site deployed: $(tr -d '\n' < "$APP/site/build-info.json" | cut -c1-120)"
}

cmd_clean() {
  local run=$1 id; id=$(basename "$run")
  case "$run" in "$BASE"/runs/?*) ;; *) echo "clean: $run is not a run folder" >&2; return 2 ;; esac
  docker ps -aq --filter "name=^h5ci-(test|web|camp)-$id" | xargs -r docker rm -f >/dev/null 2>&1
  rm -rf "$run"
}

# cancel RUN: the h5ci.sh test of that run (waiting for the slot or running) is told to stop; its own trap removes its
# containers and its ticket. For a caller that found another machine first (tools/remote/test.sh --where auto).
cmd_cancel() {
  local run=$1 pid i
  case "$run" in "$BASE"/runs/?*) ;; *) echo "cancel: $run is not a run folder" >&2; return 2 ;; esac
  pid=$(cat "$run/pid" 2>/dev/null)
  if [ -n "$pid" ] && grep -qa h5ci.sh "/proc/$pid/cmdline" 2>/dev/null; then
    kill -TERM "$pid" 2>/dev/null
    # The shell acts on the signal once its foreground command ends: a sleep while waiting, `docker logs -f` while running.
    docker ps -aq --filter "name=^h5ci-(test|web|camp)-$(basename "$run")" | xargs -r docker rm -f >/dev/null 2>&1
    for i in $(seq 30); do [ -d "/proc/$pid" ] || break; sleep 1; done
  fi
  [ -d "$run" ] && cmd_clean "$run"
  return 0
}

# queue: "RUN_ID state class" per run in line (state: running = it has a container, waiting; class: full / short),
# oldest first (short runs go before full ones).
cmd_queue() {
  local t pid id cls org sig
  while read -r t pid id cls org sig; do
    echo "$id $(docker ps -q --filter "name=^h5ci-(test|web)-$id" | grep -q . && echo running || echo waiting) $cls"
  done < <(slot_list)
}

# Run folders older than a day whose containers are gone (a caller that died before its clean).
cmd_sweep() {
  local d; for d in $(find "$BASE/runs" -mindepth 1 -maxdepth 1 -type d -mmin +1440 2>/dev/null); do
    docker ps -q --filter "name=^h5ci-(test|web|camp)-$(basename "$d")" | grep -q . || rm -rf "$d"
  done
  # Result cache entries unused for CACHE_DAYS days.
  find "$CACHE/pass" "$CACHE/code" -mindepth 1 -maxdepth 1 -mtime +"$CACHE_DAYS" -exec rm -rf {} + 2>/dev/null
  # Coalescing notes of runs long gone.
  find "$COAL" -mindepth 2 -maxdepth 2 -type f -mtime +2 -delete 2>/dev/null
  return 0
}

if [ "${BASH_SOURCE[0]}" = "$0" ]; then
  cmd=${1:-}; shift || true
  case "$cmd" in
    test) cmd_test "$@" ;; web) cmd_web "$@" ;; campaigns) cmd_campaigns "$@" ;; deploy-site) cmd_deploy_site "$@" ;; clean) cmd_clean "$@" ;; cancel) cmd_cancel "$@" ;; queue) cmd_queue ;; sweep) cmd_sweep ;;
    *) sed -n '2,8p' "${BASH_SOURCE[0]}"; exit 2 ;;
  esac
fi
