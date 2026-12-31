#!/bin/sh
# Called from the archive root with a staged, offline 10.0.16 package cache.
set -eu
export NUGET_PACKAGES="$PWD/tmp/native-aot-packages" DOTNET_PROCESSOR_COUNT=2
work="$PWD/tmp/score"
mkdir -p "$work/lib" "$work/feed"
for dll in Monad.Runtime QueensRules PrefixSearch; do
    cp "tmp/queens/build/bin/Queens/release/$dll.dll" "$work/lib/"
done
for mode in jit aot; do
    aot=false
    if [ "$mode" = aot ]; then aot=true; fi
    dotnet publish Benchmarks/ScoreCapture/SearchHost.csproj -c Release -r osx-arm64 \
        -m:2 -nr:false --self-contained true --source "$work/feed" \
        -p:RuntimeFrameworkVersion=10.0.16 -p:LibraryDir="$work/lib" -p:PublishAot="$aot" \
        -p:UseSharedCompilation=false --artifacts-path "$work/build-$mode" -o "$work/$mode"
done
