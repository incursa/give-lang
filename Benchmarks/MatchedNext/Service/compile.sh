#!/bin/sh
set -eu
here=$(cd "$(dirname "$0")" && pwd)
out=$1
work=$out/Quote
export DOTNET_CLI_HOME="$out/home" TMPDIR="$out/temp/" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_NOLOGO=true DOTNET_PROCESSOR_COUNT=2 MSBUILDDISABLENODEREUSE=1
mkdir -p "$out/feed" "$out/home" "$out/temp"
dotnet "$2" build "$here/Quote.msproj.json" "$work/lib"
for runtime in jit aot; do
    aot=false
    if [ "$runtime" = aot ]; then aot=true; fi
    dotnet publish "$here/Driver.csproj" -c Release -m:2 -nr:false -v:q --source "$out/feed" \
      -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false -p:NuGetAudit=false \
      --artifacts-path "$out/build-$runtime" -o "$work/$runtime" -p:RuleDir="$work/lib" \
      -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$aot"
done
