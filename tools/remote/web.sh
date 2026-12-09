#!/usr/bin/env bash
# Web build on the build server instead of this PC (docs/WEB_BUILD.md; docs/AGENT_RULES.md "Remote verification").
#   tools/remote/web.sh [REV|--dirty] [--interp] [--out DIR] [--deploy]
#     REV / --dirty   as tools/remote/test.sh (default HEAD)
#     --interp        interpreter-only build (a build check). Required: the AOT build is off on the server for good
#                     (its wasm-opt pass needs more than 9 GB; with swap it stalled the host). The site's AOT build
#                     comes from a PC: tools/web/build.sh. Measured 2026-12-10 (c85ea07e): the interpreter build
#                     is killed at the 6000 MB cap too (wasm-opt, after 134 s): today no web build fits here
#     --out DIR       fetch the build into DIR (a static site, as tools/web/build.sh --out)
#     --deploy        put it on the hosted site: the server's site.new swap + restart of the h5reborn-web container
#     --mem MB        the container's memory cap (default and most 6000; no swap)
# Runs tools/web/build.sh of REV in a capped container (.NET SDK 10.0.402 + the pinned wasm-tools workload are in the
# image h5ci-sdk; NuGet packages are cached in the volume h5ci-nuget). No game data is involved.
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
REV=HEAD OUT="" ARGS=()
while [ $# -gt 0 ]; do
  case "$1" in
    --interp) ARGS+=(--interp); shift ;; --deploy) ARGS+=(--deploy); shift ;; --out) OUT=$2; shift 2 ;;
    --mem) ARGS+=(--mem "$2"); shift 2 ;;
    --dirty) REV=--dirty; shift ;;
    -h|--help) sed -n '2,14p' "$0"; exit 0 ;;
    -*) echo "unknown argument: $1" >&2; exit 2 ;;
    *) REV=$1; shift ;;
  esac
done
case " ${ARGS[*]} " in *" --interp "*) ;; *) echo "the AOT web build is off on the build server (not enough memory): use --interp here, tools/web/build.sh on a PC for the site" >&2; exit 2 ;; esac
[ -n "$OUT" ] && { mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"; }
cd "$(git rev-parse --show-toplevel)"
h5r_resolve "$REV"
echo "remote web build of $H5R_SHA on $H5R_HOST"
h5r_begin
[ "$H5R_DIRTY" = true ] && ARGS+=(--dirty)
RC=0; h5r_run web "$H5R_RUN" --sha "${H5R_SHA%+dirty}" "${ARGS[@]}" || RC=$?
if [ $RC = 0 ] && [ -n "$OUT" ]; then
  find "$OUT" -mindepth 1 -delete
  "${H5R_SSH[@]}" "tar -c -C $H5R_RUN/dist ." | tar -x -C "$OUT"
  echo "web build fetched: $OUT"
fi
exit $RC
