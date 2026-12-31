#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
out=$(cd "$1" && pwd)
guard() { if test -e /private/tmp/give-next.MXkuG1tV/HOLD; then echo "HOLD" >&2; exit 77; fi; }
guard
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
cmp "$out/Quote/lib/Monad.Runtime.dll" "$out/controls/lib/Monad.Runtime.dll"
# Keep the historical Job and reference verbatim. Omit the top-level timer entirely.
sed -n '/^using /p; /^record struct Work/,$p' Benchmarks/MatchedNext/Service/Driver.cs > "$out/Job.cs"
dotnet publish Benchmarks/ServiceFollowup/Controls.csproj -c Release -m:2 -nr:false -v:q --source "$out/feed" \
  -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false \
  --artifacts-path "$out/build-controls" -o "$out/checks" -p:Lab="$out" -r osx-arm64 --self-contained true \
  -p:RuntimeFrameworkVersion=10.0.16
guard
python3 -B Benchmarks/ServiceFollowup/check.py "$out"
