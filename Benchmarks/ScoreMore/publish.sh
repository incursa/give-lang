#!/bin/sh
set -eu
name=$1
library=$2
work="$PWD/tmp/more"
export NUGET_PACKAGES="$PWD/tmp/native-aot-packages" DOTNET_PROCESSOR_COUNT=2
mkdir -p "$work/feed"
for mode in jit aot; do
    aot=false
    if [ "$mode" = aot ]; then aot=true; fi
    dotnet publish "Benchmarks/ScoreMore/$name.csproj" -c Release -r osx-arm64 \
        -m:2 -nr:false --self-contained true --source "$work/feed" \
        -p:RuntimeFrameworkVersion=10.0.16 -p:LibraryDir="$library" -p:PublishAot="$aot" \
        -p:UseSharedCompilation=false --artifacts-path "$work/build-$name-$mode" -o "$work/$name-$mode"
done
