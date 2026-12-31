#!/bin/sh
set -eu
here=$(cd "$(dirname "$0")" && pwd)
out=$1
src=$out/src
compiler=$out/build/bin/Library/release/Monad.Library.dll
export DOTNET_CLI_HOME="$out/home" TMPDIR="$out/temp/" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_NOLOGO=true DOTNET_PROCESSOR_COUNT=2 MSBUILDDISABLENODEREUSE=1
mkdir -p "$out/feed" "$out/home" "$out/temp"
lab() {
    dotnet "$@" -c Release -m:2 -nr:false -v:q --source "$out/feed" -p:NuGetAudit=false \
      -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false
}
if [ "$2" = generate ]; then
    lab build "$src/Experiments/Library" --artifacts-path "$out/build"
    lab build "$src/Experiments/RecordBcl" --artifacts-path "$out/build" -o "$out/bcl"
    for family in Http Settlement Alerts; do
        mkdir -p "$out/$family"
        dotnet "$compiler" project-plan "$here/$family.gv.json" > "$out/$family/plan.json"
        dotnet "$compiler" build-pipeline "$out/$family/plan.json" "$out/$family/lib"
    done
    dotnet "$compiler" build "$src/Benchmarks/StreamPilot/Rules/Latency.msproj.json" "$out/Dispatch/lib" --stream Route
    exit
fi
for family in Http Settlement Alerts Dispatch; do
    case "$family" in
        Dispatch) pipeline=LatencyRules;;
        Alerts) pipeline=SegmentPipeline;;
        *) pipeline=RecordPipeline;;
    esac
    for runtime in jit aot; do
        aot=false
        if [ "$runtime" = aot ]; then aot=true; fi
        work=$out/$family
        lab publish "$here/Driver.csproj" --artifacts-path "$work/build-$runtime" -o "$work/$runtime" \
          -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$aot" \
          -p:Family="$family" -p:Pipeline="$pipeline" -p:FamilyDir="$work"
    done
done
