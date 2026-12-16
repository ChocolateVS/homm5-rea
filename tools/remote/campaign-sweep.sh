#!/usr/bin/env bash
# The headless campaign sweep (docs/rules/AUDIT_CAMPAIGN.md "Headless completion sweep") on the build server: campaign
# sweeps do not run on the PCs (they held the shared heavy.sh slots for hours).
#   tools/remote/campaign-sweep.sh OUTDIR [REV|--dirty] [--stock|--mmh|--both] [--only C1,A2C3] [--compare PREV]
#                                  [--jobs N] [--cpus N] [--mem MB] [-- extra campaign-complete args]
#     OUTDIR      local folder: OUTDIR/{mmh,stock}/<campaign>.txt (raw output), OUTDIR/table.md (tools/dev/campaign-sweep.sh)
#     REV/--dirty as tools/remote/test.sh (default HEAD)
#     --compare   list the missions whose outcome differs from an earlier OUTDIR (regressions first)
#     --only      campaigns to play (default every campaign of the sweep's lists)
#     --cpus/--jobs/--mem  container caps (default 3 CPUs, 3 at a time, 3000 MB; at most 3 CPUs)
# Server side: h5ci.sh campaigns (one container h5ci-camp-*, lowest CPU weight, nice 19, no build slot: the test line
# keeps its turn; one sweep at a time). Measured 2026-12-17: see docs/rules/AUDIT_CAMPAIGN.md "Server sweep".
set -euo pipefail
. "$(dirname "${BASH_SOURCE[0]}")/lib.sh"
OUT=${1:?usage: campaign-sweep.sh OUTDIR [REV|--dirty] [--stock|--mmh|--both] [--only LIST] [--compare PREV]}; shift
REV=HEAD SETS="mmh stock" PREV="" ARGS=() EXTRA=""
while [ $# -gt 0 ]; do
  case "$1" in
    --stock) SETS=stock; shift ;; --mmh) SETS=mmh; shift ;; --both) SETS="mmh stock"; shift ;;
    --only) ARGS+=(--only "$2"); shift 2 ;; --compare) PREV=$2; shift 2 ;;
    --jobs|--cpus|--mem) ARGS+=("$1" "$2"); shift 2 ;;
    --dirty) REV=--dirty; shift ;;
    --) shift; EXTRA="$*"; break ;;
    -h|--help) sed -n '2,13p' "$0"; exit 0 ;;
    -*) echo "unknown argument: $1" >&2; exit 2 ;;
    *) REV=$1; shift ;;
  esac
done
mkdir -p "$OUT"; OUT="$(cd "$OUT" && pwd)"
TOP="$(git rev-parse --show-toplevel)"; cd "$TOP"
H5R_EXCLUDE="beta"
h5r_resolve "$REV"
echo "remote campaign sweep of $H5R_SHA ($SETS) on $H5R_HOST"
h5r_begin
echo "$H5R_SHA" > "$OUT/rev.txt"
RC=0; h5r_run campaigns "$H5R_RUN" --sets "$SETS" ${EXTRA:+--extra "$EXTRA"} "${ARGS[@]}" || RC=$?
rm -rf "$OUT/mmh" "$OUT/stock"
"${H5R_SSH[@]}" "tar -c -C $H5R_RUN/camp ." | tar -x -C "$OUT" || true
bash "$TOP/tools/dev/campaign-sweep.sh" "$OUT" --table-only ${PREV:+--compare "$PREV"}
exit $RC
