#!/bin/sh
# Run a command on the hidden "H5Test" desktop (README.md). Builds the launcher on first use into
# %LOCALAPPDATA%/H5Reborn/hidden-desktop/<source hash>/ (outside the repo, shared by all checkouts).
#   tools/hidden-desktop/run.sh [--desktop NAME] [--timeout SECONDS] [--] COMMAND [ARGS...]
# A Godot COMMAND gets its own scratch user data folder (user://), never the user's real profile; see README.md
# ("Test profile"). H5_USERDATA=DIR picks the folder, H5_REAL_PROFILE=1 keeps the real profile.
D=$(cd "$(dirname "$0")" && pwd)

# --- test profile: point Godot's user:// (APPDATA on Windows, XDG_DATA_HOME on Linux) at a scratch folder ---
cmd=""; skip=0
for a in "$@"; do
  if [ "$skip" = 1 ]; then skip=0; continue; fi
  case "$a" in
    --desktop|--timeout) skip=1 ;;
    --) ;;
    --*) ;;
    *) cmd=$a; break ;;
  esac
done
case "$(basename "$cmd" | tr 'A-Z' 'a-z')" in
  *godot*) godot=1 ;;
  *) godot=0 ;;
esac
win=0; case "$(uname -s)" in MINGW*|MSYS*|CYGWIN*) win=1 ;; esac
if [ "$godot" = 1 ] && [ "${H5_REAL_PROFILE:-0}" != 1 ]; then
  if [ "$win" = 1 ]; then TBASE="${LOCALAPPDATA:-$HOME/AppData/Local}/H5Reborn/test-userdata"
  else TBASE="${XDG_CACHE_HOME:-$HOME/.cache}/h5reborn/test-userdata"; fi
  mkdir -p "$TBASE/cache/shader_cache" "$TBASE/cache/vulkan"
  # Drop run folders older than a day (links to the shared caches first, so their targets are never touched).
  find "$TBASE" -mindepth 1 -maxdepth 1 -name 'run-*' -mmin +1440 2>/dev/null | while IFS= read -r old; do
    for l in "$old"/*/app_userdata/H5Reborn/shader_cache "$old"/*/app_userdata/H5Reborn/vulkan; do
      [ -e "$l" ] || [ -L "$l" ] || continue
      if [ "$win" = 1 ]; then MSYS_NO_PATHCONV=1 cmd.exe /c rmdir "$(cygpath -w "$l")" >/dev/null 2>&1; else rm -f "$l"; fi
    done
    rm -rf "$old"
  done
  ROOT=${H5_USERDATA:-$TBASE/run-$(date +%Y%m%d-%H%M%S)-$$}
  mkdir -p "$ROOT" && ROOT=$(cd "$ROOT" && pwd)
  if [ "$win" = 1 ]; then UD="$ROOT/Godot/app_userdata/H5Reborn"; export APPDATA="$(cygpath -w "$ROOT")"
  else UD="$ROOT/godot/app_userdata/H5Reborn"; export XDG_DATA_HOME="$ROOT"; fi
  mkdir -p "$UD"
  # Godot's shader and pipeline caches (user://shader_cache, user://vulkan) are shared by all runs: start-up stays fast.
  for c in shader_cache vulkan; do
    [ -e "$UD/$c" ] && continue
    if [ "$win" = 1 ]; then
      MSYS_NO_PATHCONV=1 cmd.exe /c mklink /J "$(cygpath -w "$UD/$c")" "$(cygpath -w "$TBASE/cache/$c")" >/dev/null
    else ln -s "$TBASE/cache/$c" "$UD/$c"; fi
  done
  echo "hidden-desktop: user:// = $UD" >&2
fi

if [ "$win" != 1 ]; then
  # No hidden desktop off Windows: run the command directly (headless or under Xvfb), honouring --timeout.
  t=""
  while [ $# -gt 0 ]; do
    case "$1" in
      --desktop) shift 2 ;;
      --timeout) t=$2; shift 2 ;;
      --) shift; break ;;
      *) break ;;
    esac
  done
  if [ -n "$t" ]; then exec timeout -k 5 "$t" "$@"; else exec "$@"; fi
fi

HASH=$(cat "$D/Program.cs" "$D/HiddenDesktop.csproj" | tr -d '\r' | sha1sum | cut -c1-12)
BASE="${LOCALAPPDATA:-$HOME/AppData/Local}/H5Reborn/hidden-desktop"
EXE="$BASE/$HASH/hidden-desktop.exe"
if [ ! -f "$EXE" ]; then
  TMP="$BASE/tmp-$$"
  dotnet build "$D/HiddenDesktop.csproj" -c Release -nologo -v q -o "$TMP" \
    "-p:BaseIntermediateOutputPath=$TMP/obj/" >&2 || { echo "hidden-desktop: build failed" >&2; exit 125; }
  # Another run may have finished the same build meanwhile; either copy is fine.
  mv "$TMP" "$BASE/$HASH" 2>/dev/null || rm -rf "$TMP"
fi
exec "$EXE" "$@"
