#!/usr/bin/env bash
# Copies the shared package code (KotH.MapFormat, without the Stride kit's unwrapper) into the
# Unity package, which cannot reach outside its folder. Run after every change to KotH.MapFormat;
# --check only reports a copy that drifted (exit 1), for release.sh.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
to="$here/com.koth.mapkit/Editor/MapFormat"
check=0
[ "${1:-}" = "--check" ] && check=1
mkdir -p "$to"
stale=0
for f in "$here"/../../KotH.MapFormat/*.cs; do
    name="$(basename "$f")"
    if ! cmp -s "$f" "$to/$name"; then
        stale=1
        [ $check = 1 ] && echo "Unity MapFormat copy differs: $name" || cp "$f" "$to/"
    fi
    [ -f "$to/$name.meta" ] || echo "Unity MapFormat copy lacks $name.meta (Unity ignores it in an immutable package)"
done
if [ $check = 1 ]; then
    [ $stale = 0 ] || { echo "Run MapKit/Unity/sync.sh"; exit 1; }
else
    echo "MapFormat synced into $to"
fi
