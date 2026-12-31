#!/bin/sh
set -eu
root=$(cd "$(dirname "$0")/../.." && pwd)
out="$root/tmp/dedup-profile"
mkdir -p "$out/feed"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
dotnet build "$root/Benchmarks/DedupProfile/DedupProfile.csproj" -m:2 -c Release --nologo -v:q \
  --source "$out/feed" -p:NuGetAudit=false --artifacts-path "$out/artifacts" -o "$out/bin" >&2
if [ "${1:-}" = build ]; then exit 0; fi
if [ "${1:-}" = check ]; then exec python3 -B "$root/Benchmarks/DedupProfile/check.py"; fi
exec python3 -B "$root/Benchmarks/DedupProfile/profile_cases.py" "$@"
