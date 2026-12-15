#!/usr/bin/env bash
# Server side of tools/remote/*.sh (docs/AGENT_RULES.md "Remote verification"). Runs on the build server, as the
# login user, from a run folder that tools/remote/lib.sh filled: RUN/ctl/ (this folder) and RUN/src.tgz (the sources).
#   h5ci.sh test RUN [--sets "stock mmh"] [--filter X] [--cpus N] [--mem MB] [--env K=V]...   one container: one build, the tests on every data set
#   h5ci.sh web  RUN [--interp] [--deploy] [--cpus N] [--mem MB] [--sha S]     tools/web/build.sh -> RUN/dist
#   h5ci.sh deploy-site DIST                                                   site.new swap + restart of h5reborn-web
#   h5ci.sh clean RUN                                                          containers + folder of a run
#   h5ci.sh cancel RUN                                                         stops the waiting / running test of RUN, then clean
#   h5ci.sh queue                                                              the runs in line for the build slot, oldest first
# Rules it keeps: everything lives under $H5CI_DIR (~/h5ci) and in h5ci-* containers / images / volumes; the game data
# folders of the h5reborn-web app are mounted read-only; every container has a CPU and a memory cap; a container only
# starts while the host keeps MIN_FREE_MB available (it waits otherwise), and a watchdog removes ours when the host
# gets low on memory all the same. One build at a time on the whole server: every test / web call (the CI's and
# everyone's test.sh / web.sh) takes the one build slot, first come first served; a second run waits. Containers get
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
# slot is ours when ours is the oldest ticket of a live h5ci.sh and no build container of another run is up (that
# also covers runs started by a checkout that predates the slot). Tickets of dead shells are dropped by whoever sees
# them. slot_release (and every exit) gives it back.
SLOT_TICKET=""
slot_release() { [ -n "$SLOT_TICKET" ] && rm -f "$SLOT_TICKET"; SLOT_TICKET=""; }
slot_acquire() { # RUN_ID WAIT_S -> 0, or 75 when the turn never came
  local id=$1 wait_s=$2 t0 t pid first other said=""
  [ "${H5CI_SLOT:-1}" = 1 ] || return 0
  mkdir -p "$BASE/queue"
  SLOT_TICKET="$BASE/queue/$(date +%s%N)-$$"; echo "$$ $id" > "$SLOT_TICKET"
  trap slot_release EXIT
  t0=$(date +%s)
  while :; do
    first=""
    for t in "$BASE"/queue/*; do
      [ -e "$t" ] || continue
      read -r pid _ < "$t" 2>/dev/null || continue
      if ! grep -qa h5ci.sh "/proc/$pid/cmdline" 2>/dev/null; then rm -f "$t"; continue; fi
      first=$t; break
    done
    other=$(docker ps --filter 'name=^h5ci-(test|web)-' --format '{{.Names}}' | grep -v -- "-$id" | head -1)
    if [ "$first" = "$SLOT_TICKET" ] && [ -z "$other" ]; then [ -n "$said" ] && echo "the build slot is ours after $(( $(date +%s) - t0 )) s"; return 0; fi
    [ -e "$SLOT_TICKET" ] || echo "$$ $id" > "$SLOT_TICKET"
    [ $(( $(date +%s) - t0 )) -ge "$wait_s" ] && { slot_release; return 75; }
    t="waiting for the build slot (one build at a time): $([ "$first" != "$SLOT_TICKET" ] && cut -d' ' -f2 "$first" 2>/dev/null || echo "$other") is running"
    [ "$t" != "$said" ] && { echo "$t"; said=$t; }
    sleep 10
  done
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

cmd_test() {
  local run=$1; shift
  local sets="stock mmh" filter="" cpus="" mem="" parallel=0 envs=()
  while [ $# -gt 0 ]; do case "$1" in
    --sets) sets=$2; shift 2 ;; --filter) filter=$2; shift 2 ;; --cpus) cpus=$2; shift 2 ;; --mem) mem=$2; shift 2 ;; --parallel) parallel=1; shift ;; --env) envs+=(-e "$2"); shift 2 ;;
    *) echo "h5ci test: unknown argument $1" >&2; return 2 ;; esac; done
  local id n=0 s; id=$(basename "$run")
  echo $$ > "$run/pid"
  trap "docker ps -aq --filter 'name=^h5ci-test-$id' | xargs -r docker rm -f >/dev/null 2>&1; kill \$(jobs -p) 2>/dev/null; cmd_clean '$run'; exit 130" INT TERM HUP
  slot_acquire "$id" "${H5CI_SLOT_WAIT_S:-14400}" || { echo "remote test: no turn on the build slot in time"; return 75; }
  for s in $sets; do data_dir "$s" >/dev/null || { echo "unknown data set: $s" >&2; return 2; }; n=$((n + 1)); done
  # One container for the run: it builds once and tests every data set from that build, one set after the other,
  # 3 test processes at a time (in-test.sh). Memory cap 6000 MB (as the web build's): with 9 CPUs the test classes
  # that run side by side, each with its own databases, need more than the 4500 MB of the 6-CPU days (a test host
  # was killed there in 3 of 6 runs); the peak without a cap in the way was 5.8 GB, with both sets in one pool.
  # That pool is no faster than set after set (the CPUs are the limit: 360 - 368 s of tests either way).
  # (--parallel, once "a container a set at the same time", is ignored.)
  local each=${mem:-6000} name="h5ci-test-$id-all" mounts=() m
  extract "$run/src.tgz" "$run/work" || return 1
  for s in $sets; do
    mkdir -p "$run/$s/out"; mounts+=(-v "$run/$s/out:/out/$s")
    while IFS= read -r m; do mounts+=("$m"); done < <(data_mounts "$s")
  done
  # The MMH 5.5 install is there in a stock-only run too: tests of 5.5 features run on stock data as well (H5_MMH_DIR).
  case " $sets " in *" mmh "*) ;; *) while IFS= read -r m; do mounts+=("$m"); done < <(data_mounts mmh) ;; esac
  # CPUs: MAX_TEST_CPUS while the Ghidra container is idle, MAX_CPUS while it works, followed through the run (a Ghidra
  # job is ~10 s: one look at the start left a whole run on 6 CPUs, 250 s of tests a set against 185 s); or what
  # --cpus says, at most MAX_TEST_CPUS.
  local follow=0
  ghidra_cpus() { if docker top h5ci-ghidra 2>/dev/null | grep -q java; then echo "$MAX_CPUS"; else echo "$MAX_TEST_CPUS"; fi; }
  if [ -z "$cpus" ]; then cpus=$(ghidra_cpus); follow=1; fi
  [ "$cpus" -gt "$MAX_TEST_CPUS" ] 2>/dev/null && cpus=$MAX_TEST_CPUS
  local t0; t0=$(date +%s)
  start_ctr() {
    run_ctr "$name" "$cpus" "$each" -v "$run/work:/work" -v "$CTL:/ctl:ro" "${mounts[@]}" -e H5CI_SETS="$sets" \
      "${envs[@]}" -e H5CI_FILTER="$filter" -e H5CI_BUILD_GAME="${H5CI_BUILD_GAME:-1}" \
      -w /work "$IMAGE" nice -n 10 bash /ctl/in-test.sh && echo "container started ($cpus cpus, $each MB)"
  }
  local fail=0 norun=0 wd rc
  WATCHDOG_FLAG="$run/low-memory"; watchdog "$name" & wd=$!
  cpu_follow() { local have=$cpus want; while sleep 10; do want=$(ghidra_cpus); [ "$want" = "$have" ] || { docker update --cpus "$want" "$name" >/dev/null 2>&1 && have=$want; }; done; }
  local cf=""; [ $follow = 1 ] && { cpu_follow & cf=$!; }
  if start_when_room "$each" "${H5CI_WAIT_S:-3600}" start_ctr; then
    docker logs -f "$name" 2>&1
    rc=$(docker wait "$name" 2>/dev/null || echo 125)
    [ "$(docker inspect -f '{{.State.OOMKilled}}' "$name" 2>/dev/null)" = true ] && echo "the container hit its memory cap ($each MB) and was killed"
    docker rm -f "$name" >/dev/null 2>&1
    [ "$rc" = 0 ] || fail=1
  else
    echo "could not start (memory: $(effective_avail_mb) MB available)"; norun=1
  fi
  kill $wd $cf 2>/dev/null; wait $wd $cf 2>/dev/null
  slot_release
  [ -e "$WATCHDOG_FLAG" ] && norun=1
  echo "remote test: $([ $fail$norun = 00 ] && echo PASS || echo FAIL) ($sets; $(( $(date +%s) - t0 )) s)"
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
  docker ps -aq --filter "name=^h5ci-(test|web)-$id" | xargs -r docker rm -f >/dev/null 2>&1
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
    docker ps -aq --filter "name=^h5ci-(test|web)-$(basename "$run")" | xargs -r docker rm -f >/dev/null 2>&1
    for i in $(seq 30); do [ -d "/proc/$pid" ] || break; sleep 1; done
  fi
  [ -d "$run" ] && cmd_clean "$run"
  return 0
}

# queue: "RUN_ID state" per run in line (state: running = it has a container, waiting), oldest first.
cmd_queue() {
  local t pid id
  for t in "$BASE"/queue/*; do
    [ -e "$t" ] || continue
    read -r pid id < "$t" 2>/dev/null || continue
    grep -qa h5ci.sh "/proc/$pid/cmdline" 2>/dev/null || continue
    echo "$id $(docker ps -q --filter "name=^h5ci-(test|web)-$id" | grep -q . && echo running || echo waiting)"
  done
}

# Run folders older than a day whose containers are gone (a caller that died before its clean).
cmd_sweep() {
  local d; for d in $(find "$BASE/runs" -mindepth 1 -maxdepth 1 -type d -mmin +1440 2>/dev/null); do
    docker ps -q --filter "name=^h5ci-(test|web)-$(basename "$d")" | grep -q . || rm -rf "$d"
  done
}

if [ "${BASH_SOURCE[0]}" = "$0" ]; then
  cmd=${1:-}; shift || true
  case "$cmd" in
    test) cmd_test "$@" ;; web) cmd_web "$@" ;; deploy-site) cmd_deploy_site "$@" ;; clean) cmd_clean "$@" ;; cancel) cmd_cancel "$@" ;; queue) cmd_queue ;; sweep) cmd_sweep ;;
    *) sed -n '2,8p' "${BASH_SOURCE[0]}"; exit 2 ;;
  esac
fi
