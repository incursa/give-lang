#!/bin/sh
set -eu
root=$(cd "$(dirname "$0")/../.." && pwd)
out="$root/tmp/dedup"
mkdir -p "$out/feed"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
dotnet build "$root/Benchmarks/Dedup/Dedup.csproj" -m:2 -c Release --nologo -v:q \
  --source "$out/feed" -p:NuGetAudit=false --artifacts-path "$out/artifacts" -o "$out/bin" >&2
if [ "${1:-}" = build ]; then exit 0; fi
if [ "$#" = 0 ]; then set -- check; fi
exec dotnet "$out/bin/Dedup.dll" "$@"
