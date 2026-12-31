#!/bin/sh
set -eu
here=$(CDPATH= cd "$(dirname "$0")" && pwd)
work="$here/../../tmp/fclones"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true DOTNET_PROCESSOR_COUNT=2
mkdir -p "$work/feed"
dotnet build "$here/Fclones.csproj" -c Release -m:2 --nologo -v:q --source "$work/feed" \
    --artifacts-path "$work/build" -o "$work/app" >&2
if [ "$#" = 1 ] && [ "$1" = build ]; then exit 0; fi
exec dotnet "$work/app/Fclones.dll" "$@"
