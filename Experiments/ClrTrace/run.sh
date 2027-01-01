#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true DOTNET_NOLOGO=1
mkdir -p tmp/clr-trace
work=$(mktemp -d "$PWD/tmp/clr-trace/run.XXXXXX")
trap 'rm -rf "$work"' EXIT

# Compile and map the same source snapshot. Keep build chatter out of JSON stdout.
mkdir "$work/source"
cp Experiments/ClrInterop/Quotes/*.msf Experiments/ClrInterop/Quotes/Quotes.msproj.json "$work/source/"
build() {
    dotnet build "$1" -m:1 -c Release --artifacts-path "$work/build" -o "$work/$2" \
        --property:RestoreSources="$work" --property:QuotesDir="$work/lib" >"$work/build.log" 2>&1 ||
        { cat "$work/build.log" >&2; exit 1; }
}
build Experiments/Library compiler
dotnet "$work/compiler/Monad.Library.dll" build "$work/source/Quotes.msproj.json" "$work/lib" >/dev/null
build Experiments/ClrTrace cli
dotnet "$work/cli/ClrTrace.dll" "$@"
