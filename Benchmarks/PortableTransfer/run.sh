#!/bin/sh
# Use fresh verified trees in W/src and W/phase29. Never call an elapsed clock.
set -eu
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
gate() { guard; "$@"; }
guard
W=$(cd "${1:?absolute lab root}" && pwd)
H=$(cd "$(dirname "$0")" && pwd)
export W H DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
export DOTNET_CLI_HOME="$W/home" TMPDIR="$W/temp/" NUGET_PACKAGES="$W/packages"
export RestoreSources="$W/feed" NuGetAudit=false UseSharedCompilation=false EnableSourceControlManagerQueries=false
gate mkdir -p "$W/home" "$W/temp" "$W/packages"
gate mkdir "$W/parity1"
gate python3 -B "$H/audit.py" inputs "$W"
for k in src phase29; do
    gate test ! -e "$W/bin-$k"
    gate dotnet publish "$H/Transfer.csproj" --source "$W/feed" -c Release -m:2 -nr:false -v:q \
      --artifacts-path "$W/build-$k" -p:Tree="$W/$k" -p:UseSharedCompilation=false \
      -p:EnableSourceControlManagerQueries=false -p:NuGetAudit=false -p:RuntimeFrameworkVersion=10.0.16 \
      -p:PublishAot=false -r osx-arm64 --self-contained true -o "$W/bin-$k"
done
cd "$W/parity1"
export DOTNET_PROCESSOR_COUNT=1 DOTNET_TieredCompilation=0
for k in src phase29; do
    label="$k"
    if test "$k" = src; then label=stage27; fi
    gate mkdir "plans-$k"
    guard
    "$W/bin-$k/Transfer" check "$label" "$PWD/plans-$k" > "$k.jsonl" 2> "$k.err"
done
gate python3 -B "$H/audit.py" check "$W"
for arm in A-src A-phase29 B-phase29 B-src; do
    k=${arm#*-}
    guard
    "$W/bin-$k/Transfer" alloc "$PWD/plans-src" > "$arm.jsonl" 2> "$arm.err"
done
gate python3 -B "$H/audit.py" pack "$W"
