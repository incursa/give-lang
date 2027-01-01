#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
test "$#" -eq 2 || { echo "usage: sh check.sh NEW_DIRECTORY STRATEGY" >&2; exit 1; }
case "$2" in async-frame|async-independent) ;; *) exit 1 ;; esac
mkdir "$1"
work=$(cd "$1" && pwd)
mkdir "$work/feed"
cd "$(dirname "$0")/../../.."
export DOTNET_PROCESSOR_COUNT=2
project=Experiments/ServiceParity/Dual
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
emit() {
    dotnet "$cli" inspect "$1" > "$work/$2.json"
    dotnet "$cli" build "$1" "$work/$2"
}
emit Benchmarks/MatchedMore/Flows.msproj.json flows
emit "$project/Reads.msproj.json" reads
cmp "$work/flows/Monad.Runtime.dll" "$work/reads/Monad.Runtime.dll"
dotnet build "$project" -c Release -m:2 -nr:false --source "$work/feed" -p:NuGetAudit=false \
    -p:Evidence="$work" --artifacts-path "$work/build" -v:q
dotnet "$work/build/bin/Dual/release/Dual.dll" "$work" "$2" > "$work/results.txt"
