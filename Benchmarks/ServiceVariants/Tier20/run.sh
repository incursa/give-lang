#!/bin/sh
set -eu
cd "$(dirname "$0")"
out="$1"
source_file="$2"
dest="$3"
rules="$out/Quote/lib"
guard(){ test ! -e "${GIVE_LAB_HOLD:-$PWD/../../../tmp/give-preview/HOLD}"; }
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
guard
mkdir "$dest" "$dest/source"
cp Route.cs Route.csproj "$dest/source/"
python3 -B stage.py "$source_file" "$dest/source/Program.cs"
for mode in jit aot; do
    guard
    native=false
    if [ "$mode" = aot ]; then native=true; fi
    dotnet publish "$dest/source/Route.csproj" -c Release -m:2 -nr:false -v:q --source "$out/feed" \
      -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false \
      --artifacts-path "$dest/build-$mode" -o "$dest/$mode" -p:Rules="$rules" \
      -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$native"
    guard
    DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0 "$dest/$mode/Route" >"$dest/$mode.txt" 2>&1
    grep -E 'DynamicCodeCompiled|^PASS|ProviderActivation|Await(One|Two)Untraced' "$dest/$mode.txt"|cut -c1-140|head -20
done
for lib in Quoting.dll Monad.Runtime.dll; do cmp "$rules/$lib" "$dest/jit/$lib"; done
python3 -B validate.py "$dest"
