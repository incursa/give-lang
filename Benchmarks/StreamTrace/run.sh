#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
out=${1:-tmp/stream-trace}
mkdir -p "$out" tmp
work=$(mktemp -d "$PWD/tmp/trace.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP INT TERM
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir "$work/feed"
build_project() {
    project=$1
    output=$2
    shift 2
    dotnet build "$project" -c Release -m:2 --nologo -v:q --source "$work/feed" \
        -p:NuGetAudit=false --artifacts-path "$work/artifacts" -o "$output" "$@" >&2
}
build_project Experiments/Library "$work/tool"
cli="$work/tool/Monad.Library.dll"
project=Benchmarks/Dedup/Rules.msproj.json
dotnet "$cli" plan "$project" > "$work/plan.json"
dotnet "$cli" inspect "$project" --stream Encode > "$work/inspect.json"
dotnet "$cli" build "$project" "$work/lib" --stream Encode >&2
build_project Benchmarks/StreamTrace "$work/app" -p:RulesDir="$work/lib"
dotnet "$work/app/StreamTrace.dll" "$work"
cp "$work/plan.json" "$work/inspect.json" "$work/trace.json" "$work/truncated.json" \
    "$work/failed.json" "$work/canceled.json" "$out/"
