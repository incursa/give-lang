#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."

# Both projects build from the SDK and local files alone.
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir -p tmp/clr-interop
out=$(mktemp -d "$PWD/tmp/clr-interop/quotes.XXXXXX")
dotnet run -c Release --project Experiments/Library --property:RestoreSources="$PWD/tmp/clr-interop" -- build \
    Experiments/ClrInterop/Quotes/Quotes.msproj.json "$out"
dotnet run -c Release --project Experiments/ClrInterop/Consumer \
    --property:RestoreSources="$PWD/tmp/clr-interop" --property:QuotesDir="$out" -- "$@"
