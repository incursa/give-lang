#!/bin/sh
set -eu
root=$(CDPATH= cd "$(dirname "$0")/../.." && pwd)
out="$root/tmp/streaming"
mkdir -p "$out/feed"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
dotnet build "$root/Benchmarks/Streaming/Streaming.csproj" -c Release -m:2 \
    --source "$out/feed" -p:NuGetAudit=false --artifacts-path "$out/artifacts" \
    -o "$out/app" --nologo -v:q >&2
if [ "${1-}" = build ]; then exit 0; fi
exec dotnet "$out/app/Streaming.dll" "$@"
