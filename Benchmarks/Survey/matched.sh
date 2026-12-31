#!/bin/sh
# Use only the .16 runtime from the already restored NativeAot packages.
set -eu
version=10.0.16
runtime="$PWD/tmp/native-aot-packages/microsoft.netcore.app.runtime.osx-arm64/$version/runtimes/osx-arm64"
host="$PWD/tmp/runtime-$version"
app="$host/shared/Microsoft.NETCore.App/$version"
mkdir -p "$app" "$host/host/fxr/$version"
sdk=$(dotnet --list-sdks | head -1 | sed 's/^.*\[//;s/\]$//')
cp -fL "$sdk/../dotnet" "$host/dotnet"
test -e "$host/sdk" || ln -s "$sdk" "$host/sdk"
cp "$runtime/native/libhostfxr.dylib" "$host/host/fxr/$version/"
cp -R "$runtime/lib/net10.0/." "$app/"
cp "$runtime"/native/* "$app/"
export DOTNET_ROOT="$host" PATH="$host:$PATH"
unset DOTNET_PROCESSOR_COUNT
dotnet --info >tmp/survey/matched-info.txt
dotnet tmp/dedup/bin/Dedup.dll check >tmp/survey/matched-check.json
python3 -c 'import json; row=json.load(open("tmp/survey/matched-check.json")); assert row["ok"] and row["runtime"]=="10.0.16"'
python3 Benchmarks/DedupReference/compare_roi.py --cases simdev mixed --repeat "${SERIES_ROI_REPEAT:-5}" --variants native cil-window cil-cooperative cs-cooperative aot-window aot-cooperative
