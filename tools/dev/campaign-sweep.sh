#!/usr/bin/env bash
# Headless campaign sweep (docs/rules/AUDIT_CAMPAIGN.md "Headless completion sweep") with a per-mission result table.
#   tools/dev/campaign-sweep.sh OUTDIR [--compare PREV_OUTDIR] [--table-only] [-- extra campaign-complete args]
# Builds h5tool from this checkout into OUTDIR/tool, plays every campaign of the MMH55 set (60 missions) and the stock A2
# campaigns (15) through heavy.sh, one process per campaign, keeps the raw output in OUTDIR/{mmh,stock}/<campaign>.txt and
# writes OUTDIR/table.md: one row per mission, "Won d5" / "Stuck d45 action limit" / "Lost d6 failed pri3" per data set.
# --compare PREV lists the missions whose outcome differs from an earlier OUTDIR (regressions first).
# --table-only rebuilds table.md (and the comparison) from the raw output already in OUTDIR.
set -uo pipefail
export MSBUILDDISABLENODEREUSE=1
OUT=${1:?usage: campaign-sweep.sh OUTDIR [--compare PREV] [--table-only] [-- args]}; shift
PREV=""; ONLY=0; EXTRA=()
while [ $# -gt 0 ]; do case "$1" in
  --compare) PREV=$2; shift;; --table-only) ONLY=1;; --) shift; EXTRA=("$@"); break;; *) echo "unknown: $1" >&2; exit 2;; esac; shift; done
MMH_DIR=${H5_MMH_DIR:-"G:/HoMM 5 - Tribes of the East (5.5)"}; STOCK_DIR=${H5_STOCK_DIR:-"G:/HoMM 5 - Tribes of the East"}
HEAVY=${H5_HEAVY:-/g/H5Reborn-locks/heavy.sh}
MMH_SET="C1 C2 C3 C4 C5 C6 A1C1 A1C2 A1C3 A2C0 A2C1 A2C2 A2C3"; STOCK_SET="A2C0 A2C1 A2C2 A2C3"
mkdir -p "$OUT/mmh" "$OUT/stock"
if [ $ONLY = 0 ]; then
  TOP=$(git rev-parse --show-toplevel) || exit 2
  dotnet build "$TOP/src/H5.Tool/H5.Tool.csproj" -c Release -o "$OUT/tool" -v q -nologo >"$OUT/build.log" 2>&1 || { tail -20 "$OUT/build.log"; exit 1; }
  git -C "$TOP" rev-parse HEAD >"$OUT/rev.txt"
  for c in $MMH_SET; do ( H5_GAME_DIR="$MMH_DIR" "$HEAVY" "$OUT/tool/h5tool.exe" campaign-complete $c "${EXTRA[@]}" >"$OUT/mmh/$c.txt" 2>&1 ) & done
  for c in $STOCK_SET; do ( H5_GAME_DIR="$STOCK_DIR" "$HEAVY" "$OUT/tool/h5tool.exe" campaign-complete $c "${EXTRA[@]}" >"$OUT/stock/$c.txt" 2>&1 ) & done
  wait
fi
# One "MISSION<TAB>cell" line per mission and data set. Cell: outcome, day, then the stop reason or the failed primaries.
cells() {
  cat "$1"/*.txt 2>/dev/null | awk '
    /^[AC][0-9C]* +M[0-9]+ / {
      m=$3; o=$4; d=$6; why="";
      if (match($0, / \((action limit|day limit|the scripts keep the game blocked|[a-z][^()]*)\) open/)) { why=substr($0, RSTART+2, RLENGTH-8); }
      if (match($0, /open \[[^]]*\]/)) { s=substr($0, RSTART+6, RLENGTH-7); n=split(s, a, ","); f="";
        for (i=1;i<=n;i++) if (a[i] ~ /=4$/) { sub(/=4$/, "", a[i]); f=f (f==""?"":" ") a[i] } if (f!="") why=why (why==""?"":"; ") "failed " f }
      if ($0 ~ / EXCEPTION /) { o="Exception"; why=$0; sub(/.* EXCEPTION /, "", why); why=substr(why,1,60) }
      if (why ~ /scripts keep the game blocked/) why="blocked by scripts";
      printf "%s\t%s d%s%s\n", m, o, d, (why==""?"":" " why) }' | sort -u
}
cells "$OUT/mmh" >"$OUT/mmh.cells"; cells "$OUT/stock" >"$OUT/stock.cells"
{
  echo "| Mission | MMH55 | stock 3.1 |"; echo "|---|---|---|"
  join -t $'\t' -a1 -a2 -e "—" -o 0,1.2,2.2 "$OUT/mmh.cells" "$OUT/stock.cells" | sort -t $'\t' -k1,1V | awk -F'\t' '{printf "| %s | %s | %s |\n", $1, $2, $3}'
  for s in mmh stock; do printf "\n%s: %s of %s won" "$s" "$(grep -c $'\tWon ' "$OUT/$s.cells")" "$(wc -l <"$OUT/$s.cells")"; done; echo
} >"$OUT/table.md"
cat "$OUT/table.md"
if [ -n "$PREV" ]; then
  [ -f "$PREV/mmh.cells" ] || { cells "$PREV/mmh" >"$PREV/mmh.cells"; cells "$PREV/stock" >"$PREV/stock.cells"; }
  echo; echo "Changed since $PREV:"
  for s in mmh stock; do
    join -t $'\t' "$PREV/$s.cells" "$OUT/$s.cells" | awk -F'\t' -v s=$s '{split($2,a," "); split($3,b," "); if (a[1]!=b[1]) printf "%s %s %-8s %s -> %s\n", (a[1]=="Won"?"REGRESSED":(b[1]=="Won"?"fixed    ":"changed  ")), s, $1, $2, $3}' | sort
  done
fi
