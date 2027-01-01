#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
root=$(CDPATH= cd "$(dirname "$0")/../.." && pwd)
pilot="$root/Experiments/BatchPilot"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir -p "$root/tmp"
work=$(mktemp -d "$root/tmp/batch-pilot.XXXXXX")
trap 'rm -rf "$work"' EXIT
trap 'exit 1' HUP TERM
mkdir "$work/feed"
dotnet build "$root/Experiments/Library" -c Release --nologo -v:q --source "$work/feed" \
    --artifacts-path "$work/build" -o "$work/tool" >&2
dotnet "$work/tool/Monad.Library.dll" build "$pilot/Rules/Grocery.msproj.json" "$work/lib" >&2
dotnet build "$pilot/Host" -c Release --nologo -v:q --source "$work/feed" \
    --artifacts-path "$work/build" -p:GroceryDir="$work/lib" -o "$work/app" >&2
dotnet "$work/app/BatchPilot.dll" "$@"
