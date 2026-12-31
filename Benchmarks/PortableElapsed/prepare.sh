#!/bin/sh
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
guard
W=$(cd "${1:?private allocation lab}" && pwd)
T=$(cd "$(dirname "$0")" && pwd)
L="$W/elapsed"
export DOTNET_CLI_HOME="$W/home" TMPDIR="$W/temp/" NUGET_PACKAGES="$W/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
export RestoreSources="$W/feed" NuGetAudit=false UseSharedCompilation=false EnableSourceControlManagerQueries=false
gate python3 -B "$T/lab.py" inputs "$L"
gate mkdir "$L"
gate dotnet publish "$T/Elapsed.csproj" -c Release -m:2 -nr:false -v:q --source "$W/feed" \
    -p:UseSharedCompilation=false -p:EnableSourceControlManagerQueries=false -p:NuGetAudit=false \
    -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot=false -r osx-arm64 --self-contained true \
    -p:Pinned="$W/bin-src" --artifacts-path "$L/build" -o "$L/stage27"
# Keep reference symbols out of both deployments.
gate mkdir "$L/symbols"
for name in Monad.Computation Monad.MapExecution Monad.Runtime; do
    gate mv "$L/stage27/$name.pdb" "$L/symbols/"
done
gate cp -R "$L/stage27" "$L/phase29"
for module in Monad.Computation Monad.MapExecution; do
    gate cp "$W/bin-phase29/$module.dll" "$L/phase29/"
done
gate python3 -B "$T/lab.py" admit "$L"
