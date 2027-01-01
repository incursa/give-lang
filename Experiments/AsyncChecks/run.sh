#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/async-checks.XXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/local"
dotnet run -c Release --artifacts-path "$work/build" --project Experiments/Library --property:RestoreSources="$work/local" -- \
    build Experiments/AsyncChecks/Checks.msproj.json "$work/lib"
dotnet run -c Release --artifacts-path "$work/build" --project Experiments/Library --property:RestoreSources="$work/local" -- \
    build Benchmarks/MatchedNext/Service/Quote.msproj.json "$work/quote"
dotnet run -c Release --artifacts-path "$work/build" --project Experiments/Library --property:RestoreSources="$work/local" -- \
    build Benchmarks/MatchedMore/Flows.msproj.json "$work/balance"
dotnet run -c Release --artifacts-path "$work/build" --project Experiments/Library --property:RestoreSources="$work/local" -- \
    inspect Experiments/AsyncChecks/PairShapes.msproj.json > "$work/shapes.json"
python3 -B Experiments/AsyncChecks/strategies.py "$work/shapes.json"
dotnet run -c Release --artifacts-path "$work/build" --project Experiments/AsyncChecks --property:RestoreSources="$work/local" \
    --property:ChecksDir="$work/lib" --property:QuoteDir="$work/quote" --property:BalanceDir="$work/balance"
