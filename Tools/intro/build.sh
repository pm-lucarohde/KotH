#!/usr/bin/env bash
# Renders the studio intro (pulsar.py, Blender Flatpak) and encodes it as H.264 for Stride.Video:
#   Tools/intro/build.sh            -> KotH.Game/Resources/Intro/AstroSphere.mp4 (frames in .work/intro/frames)
# 1440p, 60 fps, fastdecode (the game decodes on its main thread). Light grain keeps the glows on black free of bands.
# taskset: CPUs 10/22 and 20/8 are faulty.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
frames=$root/.work/intro/frames
rm -rf "$frames" && mkdir -p "$frames" "$root/KotH.Game/Resources/Intro"
taskset -c 0-7,9,11-19,21,23 flatpak run org.blender.Blender -b --python "$root/Tools/intro/pulsar.py" -- "$frames" 2>&1 | grep -E "Error|Traceback" || true
taskset -c 0-7,9,11-19,21,23 ffmpeg -y -loglevel error -framerate 60 -i "$frames/%04d.png" -vf "noise=alls=2:allf=t" -c:v libx264 -profile:v high \
  -preset slow -crf 18 -tune fastdecode -pix_fmt yuv420p -movflags +faststart -an "$root/KotH.Game/Resources/Intro/AstroSphere.mp4"
ls -l "$root/KotH.Game/Resources/Intro/AstroSphere.mp4"
