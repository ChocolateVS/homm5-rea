#!/usr/bin/env bash
# Remote Ghidra: run a headless post-script against the analysed H5_Game.exe project on the home server
# instead of on the PC. Needs no heavy.sh slot and no local project copy.
#
#   tools/remote/ghidra.sh [-s scriptDir] [-l logFile] [-t seconds] <Script.java> [script args...]
#   tools/remote/ghidra.sh --setup | --status
#
# Drop-in for the per-helper ghidra.sh wrappers (analyzeHeadless <proj> H5 -process H5_Game.exe -noanalysis
# -readOnly -scriptPath <dir> -postScript <Script> <args>), e.g.
#   tools/remote/ghidra.sh -s "$S/scripts" Decompile.java "$S/out/a.c" 004bd5d0 0078d1a0
#   tools/remote/ghidra.sh "$S/scripts/Callers.java" - 004fe5b0        # "-" = that output goes to stdout
#
# Script: a path to a .java file, or a name looked up in -s / $H5_GHIDRA_SCRIPTS / ./scripts. Every *.java in that
#   folder is sent along (helper classes work). Java only (this Ghidra has no Jython; PyGhidra is not installed).
# File arguments: an argument (or @argument) that names an existing local file, or that contains a slash and whose
#   folder exists, is treated as a file. Existing files are uploaded; after the run every such file the script
#   wrote or changed is copied back to the same local path. Give new output files with a folder ("./x.c", not "x.c").
#   Files named inside an uploaded file are not followed.
# stdout: only the content of a "-" argument. stderr: queue/run times and the log's ERROR/Exception lines.
#   The full Ghidra log (script println output) goes to -l / $H5_GHIDRA_LOG if given.
# Exit: 0 ok, 1 Ghidra reported a script error, 124 timeout (-t, default 1800 s), 255 ssh failure.
#   If the caller is killed or the connection drops, the server ends that run and frees its slot.
# Env: H5_GHIDRA_HOST (ssh host, default "server"), H5_GHIDRA_MAXMEM (JVM heap, default 2G).
#
# Server side (~/h5ci/ghidra, made by --setup): image + persistent container h5ci-ghidra (Ghidra 12.1.4, JDK 21,
#   4 CPUs, 6 GB, no network) and ONE master project that is never opened directly: each run gets its own project
#   folder whose database is a symlink into the master, mounted read-only in the container (instant, no extra
#   disk), and is opened -readOnly, so runs cannot collide or change it (createFunction etc. stay in memory, as with the local wrappers).
#   At most 2 runs at a time (flock slots); further runs wait. The run folder is deleted afterwards.
#   To rebuild: ssh server docker rm -f h5ci-ghidra (and docker rmi h5ci-ghidra:12.1.4 for the image), then --setup.
# PRIVATE: the project contains the game exe. It lives only on the PC and under ~/h5ci/ghidra (mode 700) on the
#   server. Never push it, the image, or a run folder anywhere.
set -u
HOST=${H5_GHIDRA_HOST:-server}
SSH="ssh -o BatchMode=yes -o ConnectTimeout=15 $HOST"
GHIDRA_ZIP_URL=https://github.com/NationalSecurityAgency/ghidra/releases/download/Ghidra_12.1.4_build/ghidra_12.1.4_PUBLIC_20260921.zip
GHIDRA_ZIP_SHA=ddac49f903da9d5bac833e5cc79395098b9c33cfd3279be5f31bd00387d2d4db

setup() {
  here=$(cd "$(dirname "$0")" && pwd)
  proj=${H5_GHIDRA_PROJECT:-$here/../ghidra_projects}
  [ -d "$proj/H5.rep" ] || proj=G:/H5Reborn/tools/ghidra_projects
  [ -d "$proj/H5.rep" ] || { echo "no analysed project (H5.gpr + H5.rep) at $proj; set H5_GHIDRA_PROJECT" >&2; exit 2; }
  $SSH 'mkdir -p ~/h5ci/ghidra/build ~/h5ci/ghidra/master ~/h5ci/ghidra/runs && chmod 700 ~/h5ci/ghidra' || exit 255
  if ! $SSH 'test -f ~/h5ci/ghidra/master/H5.rep/project.prp'; then
    echo "[setup] uploading the analysed project (private) ..." >&2
    tar czf - -C "$proj" H5.gpr H5.rep | $SSH 'cd ~/h5ci/ghidra/master && tar xzf -' || exit 255
  fi
  $SSH "GHIDRA_ZIP_URL=$GHIDRA_ZIP_URL GHIDRA_ZIP_SHA=$GHIDRA_ZIP_SHA bash -s" <<'SETUP'
set -eu
B=~/h5ci/ghidra; cd "$B/build"
if ! docker image inspect h5ci-ghidra:12.1.4 >/dev/null 2>&1; then
  [ -f ghidra.zip ] || curl -fsSL -o ghidra.zip "$GHIDRA_ZIP_URL"
  echo "$GHIDRA_ZIP_SHA  ghidra.zip" | sha256sum -c
  cat > Dockerfile <<'DOCKER'
# syntax=docker/dockerfile:1
FROM eclipse-temurin:21-jdk
ARG UID=1000
RUN apt-get update && apt-get install -y --no-install-recommends unzip procps && rm -rf /var/lib/apt/lists/* \
 && (userdel -r ubuntu 2>/dev/null || true) && useradd -u $UID -m h5ci
RUN --mount=type=bind,source=ghidra.zip,target=/tmp/ghidra.zip \
    unzip -q /tmp/ghidra.zip -d /opt && mv /opt/ghidra_* /opt/ghidra
USER h5ci
CMD ["sleep", "infinity"]
DOCKER
  DOCKER_BUILDKIT=1 docker build -q --build-arg UID=$(id -u) -t h5ci-ghidra:12.1.4 .
  rm -f ghidra.zip
fi
# the project is opened as the container user; the big database stays read-only for everyone
chmod -R u+w "$B/master"
sed -i 's/NAME="OWNER" TYPE="string" VALUE="[^"]*"/NAME="OWNER" TYPE="string" VALUE="h5ci"/' "$B/master/H5.rep/project.prp"
find "$B/master" -type f -exec chmod 444 {} +
if ! docker container inspect h5ci-ghidra >/dev/null 2>&1; then
  docker run -d --init --name h5ci-ghidra --restart unless-stopped --cpus 4 --memory 6g --memory-swap 6g --pids-limit 2048 \
    --network none --hostname h5ci-ghidra --add-host h5ci-ghidra:127.0.0.1 --cap-drop ALL --security-opt no-new-privileges -v "$B/runs:/runs" -v "$B/master:/master:ro" h5ci-ghidra:12.1.4 >/dev/null
fi
docker start h5ci-ghidra >/dev/null
echo "[setup] ok: $(docker ps --filter name='^h5ci-ghidra$' --format '{{.Names}} {{.Status}}'), master $(du -sh "$B/master" | cut -f1)"
SETUP
}

status() {
  $SSH 'B=~/h5ci/ghidra; docker ps -a --filter name="^h5ci-ghidra$" --format "{{.Names}}: {{.Status}}"
    docker stats --no-stream --format "cpu {{.CPUPerc}}  mem {{.MemUsage}}" h5ci-ghidra 2>/dev/null
    echo "runs in progress or queued: $(ls "$B/runs" 2>/dev/null | wc -l)"; ls "$B/runs" 2>/dev/null'
}

LOG=${H5_GHIDRA_LOG:-}; SDIR=${H5_GHIDRA_SCRIPTS:-}; TMO=1800
while [ $# -gt 0 ]; do
  case "$1" in
    --setup) setup; exit $? ;;
    --status) status; exit $? ;;
    -s) SDIR=$2; shift 2 ;;
    -l) LOG=$2; shift 2 ;;
    -t) TMO=$2; shift 2 ;;
    -h|--help) sed -n '2,33p' "$0" | sed 's/^# \{0,1\}//'; exit 0 ;;
    *) break ;;
  esac
done
[ $# -ge 1 ] || { sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
SCRIPT=$1; shift
if [ -f "$SCRIPT" ]; then s=${SCRIPT//\\//}; case "$s" in */*) SDIR=${s%/*} ;; *) SDIR=. ;; esac; SCRIPT=${s##*/}; fi
[ -n "$SDIR" ] || SDIR=./scripts
[ -f "$SDIR/$SCRIPT" ] || { echo "script not found: $SDIR/$SCRIPT (use -s <dir> or give a path)" >&2; exit 2; }
case "$SCRIPT" in *.java) ;; *) echo "only .java post-scripts are supported" >&2; exit 2 ;; esac

case "$SDIR" in /*|[A-Za-z]:*) ;; *) SDIR=$PWD/$SDIR ;; esac
javas=("$SDIR"/*.java); javas=("${javas[@]##*/}")

# few processes on purpose: the PC is usually loaded and every spawn costs up to a second
T=${TMPDIR:-/tmp}/h5-remote-ghidra-$$-$RANDOM
trap 'rm -rf "$T" &' EXIT
mkdir -p "$T/up/work" "$T/down" || exit 2
: > "$T/up/args"; : > "$T/map"
n=0; stdout_n=""
for a in "$@"; do
  n=$((n+1)); pre=""; p=$a
  case "$a" in @*) pre="@"; p=${a#@} ;; esac
  q=${p//\\//}; isfile=""
  if [ "$a" = "-" ]; then isfile=1; stdout_n=$n; q=stdout.txt
  elif [ -f "$p" ]; then isfile=1
  elif [ -z "$pre" ] && [ ! -d "$p" ]; then
    case "$q" in */*) d=${q%/*}; [ -d "${d:-/}" ] && isfile=1 ;; esac
  fi
  if [ -n "$isfile" ]; then
    base=${q##*/}
    if [ -f "$p" ]; then mkdir -p "$T/up/work/$n" && cp -p "$p" "$T/up/work/$n/$base" || exit 2; fi
    printf '%s\t%s\t%s\n' "$n" "$base" "$p" >> "$T/map"
    printf '%s\n' "${pre}@WORK@/$n/$base" >> "$T/up/args"
  else
    case "$a" in *$'\n'*) echo "arguments with newlines are not supported" >&2; exit 2 ;; esac
    printf '%s\n' "$a" >> "$T/up/args"
  fi
done
printf '%s\n%s\n%s\n%s\n' "$SCRIPT" "$TMO" "${H5_GHIDRA_MAXMEM:-2G}" "$n" > "$T/up/conf"

# ---- the part that runs on the server, inside the fresh run folder ----
IFS= read -r -d '' REMOTE <<'REMOTE_EOF'
#!/bin/bash
set -u
R=$(pwd); id=$(basename "$R"); B=$HOME/h5ci/ghidra; C=/runs/$id
WD=""
cleanup() { [ -n "$WD" ] && kill "$WD" 2>/dev/null; docker exec h5ci-ghidra pkill -KILL -f "$C/" >/dev/null 2>&1; rm -rf "$R"; }
trap cleanup EXIT; trap 'exit 130' INT TERM HUP PIPE
# watchdog: when the caller's connection goes away (our stdout closes), end the run and free the slot
if command -v python3 >/dev/null; then
  python3 -c 'import select,subprocess,sys
p=select.poll(); p.register(3,0); p.poll()
open("gone","w").close()
subprocess.call(["docker","exec","h5ci-ghidra","pkill","-KILL","-f",sys.argv[1]])' "$C/" 3>&1 >/dev/null 2>&1 </dev/null &
  WD=$!
fi
{ read -r SCRIPT; read -r TMO; read -r MAXMEM; read -r NARGS; } < conf
# run folders left by a broken connection (the in-container timeout has long ended them)
find "$B/runs" -mindepth 1 -maxdepth 1 -type d -mmin +180 -exec rm -rf {} + 2>/dev/null
t0=$(date +%s.%N)
while :; do
  for i in 1 2; do exec 9>"$B/slot$i.lock"; flock -n 9 && break 2; done
  [ -e gone ] && exit 130
  sleep 1
done
t1=$(date +%s.%N)
[ "$(docker inspect -f '{{.State.Running}}' h5ci-ghidra 2>/dev/null)" = true ] || docker start h5ci-ghidra >/dev/null || { echo "[remote-ghidra] container h5ci-ghidra missing: run tools/remote/ghidra.sh --setup" >&2; exit 3; }
# private project folder: small files copied, the database file a symlink into the read-only /master mount
mkdir -p proj home tmp out/work
for i in $(seq 1 "$NARGS"); do mkdir -p "work/$i"; done
(cd "$B/master" && find . -type d -exec mkdir -p "$R/proj/{}" \; \
  && find . -type f ! -name '*.gbf' -exec install -m 644 {} "$R/proj/{}" \; \
  && find . -type f -name '*.gbf' -exec ln -s "/master/{}" "$R/proj/{}" \;) || { echo "[remote-ghidra] master project missing: run tools/remote/ghidra.sh --setup" >&2; exit 3; }
touch stamp; sleep 0.02
[ -e gone ] && exit 130
mapfile -t ARGS < args; [ ${#ARGS[@]} -eq 0 ] || ARGS=("${ARGS[@]//@WORK@/$C/work}")
docker exec -i -w "$C/work" -e GHIDRA_HEADLESS_MAXMEM="$MAXMEM" -e XDG_CONFIG_HOME="$C/home/config" -e XDG_CACHE_HOME="$C/home/cache" \
  -e JAVA_TOOL_OPTIONS="-Duser.home=$C/home -Djava.io.tmpdir=$C/tmp" h5ci-ghidra \
  timeout -k 10 "$TMO" /opt/ghidra/support/analyzeHeadless "$C/proj" H5 -process H5_Game.exe -noanalysis -readOnly \
  -scriptPath "$C/scripts" -postScript "$SCRIPT" ${ARGS[@]+"${ARGS[@]}"} </dev/null >out/ghidra.log 2>&1
rc=$?
t2=$(date +%s.%N)
awk -v rc="$rc" -v a="$t0" -v b="$t1" -v c="$t2" 'BEGIN{printf "%d\nqueue %.1f s, run %.1f s\n", rc, b-a, c-b}' > out/result
(cd work && find . -type f -newer ../stamp -exec cp --parents {} ../out/work/ \;)
tar czf - -C out .
REMOTE_EOF
printf '%s' "$REMOTE" > "$T/up/run.sh"

printf -v run_id '%(%Y%m%d-%H%M%S)T-%s-%s' -1 "$$" "$RANDOM"
tar czf - -C "$T/up" . -C "$SDIR" --transform='flags=r;s,^\([^./][^/]*\.java\)$,scripts/\1,' "${javas[@]}" \
  | $SSH "set -e; R=~/h5ci/ghidra/runs/$run_id; mkdir -p \$R; cd \$R; tar xzf -; exec bash run.sh" \
  | tar xzf - -C "$T/down" 2>/dev/null
sshrc=${PIPESTATUS[1]}
if [ ! -f "$T/down/result" ]; then echo "[remote-ghidra] no result from $HOST (ssh exit $sshrc)" >&2; exit 255; fi
{ read -r rc; read -r times; } < "$T/down/result"
[ -n "$LOG" ] && cp "$T/down/ghidra.log" "$LOG"
while IFS=$'\t' read -r k base p; do
  f="$T/down/work/$k/$base"; [ -f "$f" ] || continue
  if [ "$k" = "$stdout_n" ]; then IFS= read -r -d '' txt < "$f"; printf '%s' "$txt"; else cp "$f" "$p"; fi
done < "$T/map"
echo "[remote-ghidra] $times" >&2
errs=$(grep -E "ERROR|Exception|Script not found|Unable to compile" "$T/down/ghidra.log")
[ -n "$errs" ] && printf '%s\n' "$errs" | head -20 >&2
[ "$rc" = 124 ] && { echo "[remote-ghidra] timed out after $TMO s" >&2; exit 124; }
case "$rc:$errs" in
  0:*"SCRIPT ERROR"*|0:*"Script execution failed"*|0:*"Script not found"*|0:*GhidraScriptLoadException*|0:*"Unable to compile"*) exit 1 ;;
  0:*) exit 0 ;;
  *) echo "[remote-ghidra] analyzeHeadless exit $rc" >&2; [ -z "$LOG" ] && tail -15 "$T/down/ghidra.log" >&2; exit 1 ;;
esac
