#!/bin/sh
set -eu
here=$(cd "$(dirname "$0")" && pwd)
out=$1
export DOTNET_CLI_HOME="$out/home" TMPDIR="$out/temp/" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_NOLOGO=true DOTNET_PROCESSOR_COUNT=2 MSBUILDDISABLENODEREUSE=1
mkdir -p "$out/feed" "$out/home" "$out/temp"
lab() {
    dotnet "$@" -c Release -m:2 -nr:false -v:q --source "$out/feed" -p:NuGetAudit=false \
        -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false
}
if [ "$2" = generate ]; then
    lab build "$out/src/Experiments/Library" --artifacts-path "$out/build"
    dotnet "$out/build/bin/Library/release/Monad.Library.dll" build "$here/Flows.msproj.json" "$out/Flows/lib"
    exit
fi
for runtime in jit aot; do
    aot=false
    if [ "$runtime" = aot ]; then aot=true; fi
    lab publish "$here/Driver.csproj" --artifacts-path "$out/build-$runtime" -o "$out/Flows/$runtime" \
        -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:RuleDir="$out/Flows/lib" \
        -p:PublishAot="$aot"
done
