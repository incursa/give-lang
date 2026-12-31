#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/access.XXXXXXXX")
trap 'rm -r "$work"' EXIT
trap 'exit 1' HUP INT TERM
mkdir "$work/feed" "$work/data"
build_access() {
    dotnet build "$@" -c Release -m:1 --nologo -v:q --source "$work/feed" \
        -p:NuGetAudit=false --artifacts-path "$work/build" >&2
}
build_access Experiments/Library -o "$work/tool"
dotnet "$work/tool/Monad.Library.dll" build Benchmarks/Access/Access.msproj.json "$work/rules" >&2
build_access Benchmarks/Access -o "$work/app" -p:RulesDir="$work/rules"
DOTNET_TieredCompilation=0 dotnet "$work/app/Access.dll" "$work/data" "$@"
