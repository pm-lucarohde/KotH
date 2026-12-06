#!/bin/bash
# NativeAOT builds linked in the distrobox "aot" -> Bin/{Linux,Server,Probes}/aot. Builds with
# the RID first (publish alone finds no assembly for the asset compiler), never incrementally
# (old scene bundle); ILC sometimes crashes, run again. Windows on request (lld-link + xwin).
#   Tools/publish_aot.sh [linux|server|probes|windows|probes-windows ...]   (default: the first three)
set -e
# DLSS SDK files (not in the repo) for the clients.
case " ${*:-linux} " in *" linux "*) "$(dirname "$0")/dlss/fetch.sh" linux ;; esac
case " $* " in *" windows "*) "$(dirname "$0")/dlss/fetch.sh" windows ;; esac
cd "$(dirname "$0")/.."
# Stride rebuilt with KotH's allocation patches (ThirdParty/StridePatched), once.
[ -f ThirdParty/StridePatched/lib/Stride.Engine.dll ] || ThirdParty/StridePatched/build.sh
targets=${*:-linux server probes}
for t in $targets; do
  rid=linux-x64; exe=
  case $t in
    linux)  proj=KotH.Linux;  out=Bin/Linux/aot ;;
    server) proj=KotH.Server; out=Bin/Server/aot ;;
    probes) proj=KotH.Probes; out=Bin/Probes/aot ;;
    windows) proj=KotH.Windows; out=Bin/Windows/aot; rid=win-x64; exe=.exe ;;
    probes-windows) proj=KotH.Probes; out=Bin/Probes/aot-win; rid=win-x64; exe=.exe ;;
    *) echo "unknown: $t" >&2; exit 64 ;;
  esac
  echo "== $proj -> $out"
  # The effect cache outlives the build: Stride compiles shaders on first use
  # and keys them by content, so a fresh build need not compile them all again.
  if [ -d "$out/cache" ]; then rm -rf "$out.cache"; mv "$out/cache" "$out.cache"; fi
  rm -rf "$out"
  build="cd '$PWD' && dotnet build $proj -c Release -r $rid -p:PublishAot=true --no-incremental -v q -nologo \
      && dotnet publish $proj -c Release -r $rid -p:PublishAot=true -o $out -v q -nologo"
  # On Windows (Git Bash) natively with the MSVC linker, on Linux in the distrobox.
  case $(uname -s) in
    MINGW*|MSYS*) DOTNET_CLI_TELEMETRY_OPTOUT=1 bash -c "$build" ;;
    *) distrobox enter aot -- bash -c "export DOTNET_ROOT=\$HOME/.dotnet PATH=\$HOME/.dotnet:\$PATH DOTNET_CLI_TELEMETRY_OPTOUT=1; $build" ;;
  esac | grep -E 'error|warning (IL|AOT)|->' || true
  name=${proj/KotH.Linux/KotH}
  bin=${name/KotH.Windows/KotH}
  test -x "$out/$bin$exe" || { echo "$proj: no binary" >&2; exit 1; }
  # Cross-compiling win-x64 on Linux: .NET 11 looks for .exe.pdb and skips copying .pdb.
  if [ "$rid" = win-x64 ] && [ ! -f "$out/$bin.pdb" ]; then
    for pdb in "$(dirname "$out")/Release/native/$bin.pdb" "$proj/obj/Release/$rid/native/$bin.pdb"; do
      [ -f "$pdb" ] && { cp "$pdb" "$out/"; break; }
    done
  fi
  # Stride bug: the effects of EffectCompileLog.sdeffectlog get compiled, but their index
  # entries stay in the first command's database, so the bundle lacks them. The game also
  # finds them without the index: a 16-byte object named by the input hash holds the
  # bytecode's id. Both go as loose objects into data/db.
  db=KotH.Game/obj/stride/assetbuild/data/db; effects=0
  if [ "$t" = linux ] || [ "$t" = windows ]; then
    for f in $(cd $db && find . -type f -size 16c -path "./??/*"); do
      id=$(od -An -tx1 -N16 "$db/$f" | tr -d ' \n'); code=${id:0:2}/${id:2}
      [ -f "$db/$code" ] || continue
      mkdir -p "$out/data/db/${f:2:2}" "$out/data/db/${id:0:2}"
      cp "$db/$f" "$out/data/db/$f"; cp "$db/$code" "$out/data/db/$code"; effects=$((effects + 1))
    done
    echo "   $effects precompiled effects"
  fi
  if [ -d "$out.cache" ]; then mv "$out.cache" "$out/cache"; fi
  # A development build: the KOTH_* test switches work (DevSwitches). A shipped build leaves it out.
  if [ "$t" = linux ] || [ "$t" = windows ]; then touch "$out/koth.dev"; fi
done
