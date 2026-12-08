#!/bin/bash
# A shipped build from a finished AOT build: Bin/Release/{linux,windows} without koth.dev (no KOTH_* test switches)
# and without debug symbols, which go to .work/symbols/PLATFORM-COMMIT to resolve players' crash stack traces.
#   Tools/release.sh [linux|windows ...]   (default: linux; build first with Tools/publish_aot.sh)
set -e
cd "$(dirname "$0")/.."
MapKit/Unity/sync.sh --check   # the Unity kit ships its own copy of KotH.MapFormat
commit=$(git rev-parse --short HEAD)$(git diff --quiet HEAD -- . ':!Bin' || echo -dirty)
for t in ${*:-linux}; do
  case $t in
    linux) from=Bin/Linux/aot ;;
    windows) from=Bin/Windows/aot ;;
    *) echo "unknown: $t (linux or windows)" >&2; exit 64 ;;
  esac
  [ -d "$from" ] || { echo "$from missing: Tools/publish_aot.sh $t first" >&2; exit 1; }
  to=Bin/Release/$t; symbols=.work/symbols/$t-$commit
  rm -rf "$to"; mkdir -p "$to" "$symbols"
  cp -a "$from/." "$to/"
  rm -rf "$to/koth.dev" "$to/cache" "$to/local" "$to/roaming"
  find "$to" -type f \( -name '*.dbg' -o -name '*.pdb' \) -exec mv -t "$symbols" {} +
  sym=$(find "$symbols" -type f \( -name '*.dbg' -o -name '*.pdb' \) | wc -l)
  [ "$sym" -gt 0 ] || { echo "$t: no debug symbols archived in $symbols" >&2; exit 1; }
  # The executable belongs with its symbols: a stack trace's addresses only fit this very build.
  cp "$to/KotH"* "$symbols/" 2>/dev/null || true
  left=$(find "$to" -type f \( -name '*.dbg' -o -name '*.pdb' -o -name koth.dev \) | wc -l)
  [ "$left" = 0 ] || { echo "$to still holds symbols or koth.dev" >&2; exit 1; }
  echo "== $to ($(du -sh "$to" | cut -f1)), symbols in $symbols"
done
