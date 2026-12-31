#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/memory.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP INT TERM
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_TieredCompilation=0
MEMORY_SDK=$(dotnet --version)
export MEMORY_SDK
mkdir "$work/feed"
build_project() {
    project=$1
    output=$2
    shift 2
    dotnet build "$project" -c Release -m:1 --nologo -v:q --source "$work/feed" -p:NuGetAudit=false \
        --artifacts-path "$work/artifacts" -o "$output" "$@" >&2
}
build_project Experiments/Library "$work/tool"
dotnet "$work/tool/Monad.Library.dll" build Benchmarks/Memory/Memory.msproj.json "$work/lib" >&2
build_project Benchmarks/Memory "$work/bin" -p:RulesDir="$work/lib"
dotnet "$work/bin/Memory.dll" "$@"
