#!/bin/sh
set -eu
export NUGET_PACKAGES="$PWD/tmp/native-aot-packages" DOTNET_PROCESSOR_COUNT=2
work="$PWD/tmp/score/pipelines"
mkdir -p "$work/feed"
dotnet build Experiments/RecordBcl -c Release -m:2 --source "$work/feed" --artifacts-path "$work/bcl"
for case in frames full take10; do
    pipeline=RecordPipeline
    if [ "$case" = frames ]; then pipeline=SegmentPipeline; fi
    for mode in jit aot; do
        aot=false
        if [ "$mode" = aot ]; then aot=true; fi
        dotnet publish Benchmarks/ScoreCapture/Pipeline/Process.csproj -c Release -r osx-arm64 \
            -m:2 -nr:false --self-contained true --source "$work/feed" \
            -p:RuntimeFrameworkVersion=10.0.16 -p:RuleDir="$work/$case" -p:Pipeline="$pipeline" \
            -p:BclDir="$work/bcl/bin/RecordBcl/release" -p:PublishAot="$aot" \
            -p:UseSharedCompilation=false --artifacts-path "$work/build-$case-$mode" -o "$work/$case-$mode"
    done
done
