#!/bin/sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
guard
W=$(cd "${1:?private ownership workspace}" && pwd)
H=$(cd "$(dirname "$0")" && pwd)
L="$W/${2:?fresh output name}"
export DOTNET_CLI_HOME="$W/home" TMPDIR="$W/temp/" NUGET_PACKAGES="$W/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export DOTNET_PROCESSOR_COUNT=2 MSBUILDDISABLENODEREUSE=1 RestoreSources="$W/feed" NuGetAudit=false
export UseSharedCompilation=false EnableSourceControlManagerQueries=false
gate mkdir "$L"
gate python3 -B "$H/audit.py" inputs "$L"
for k in base candidate; do
    gate dotnet publish "$H/Ownership.csproj" --source "$W/feed" -c Release -m:2 -nr:false -v:q \
      --artifacts-path "$L/build-$k" -p:Tree="$W/$k" -p:UseSharedCompilation=false \
      -p:EnableSourceControlManagerQueries=false -p:NuGetAudit=false -p:RuntimeFrameworkVersion=10.0.16 \
      -p:DebugType=None -p:DebugSymbols=false -p:PublishAot=false -r osx-arm64 --self-contained true -o "$L/bin-$k"
done
gate python3 -B "$H/audit.py" admit "$L"
