#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
pilot=Experiments/RecordPilot
mkdir -p tmp/record-pilot
work=$(mktemp -d "$PWD/tmp/record-pilot/run.XXXXXX")
mkdir "$work/Consumer" "$work/packages"

dotnet run -c Release --project Experiments/Library --property:RestoreSources="$work/packages" -- \
    build "$pilot/Delivery/Delivery.msproj.json" "$work/lib"

# Compile against just the emitted DLLs in a fresh directory on each run.
cp "$pilot"/Consumer/*.cs "$pilot"/Consumer/*.csproj "$work/Consumer/"
dotnet run -c Release --project "$work/Consumer" --property:RestoreSources="$work/packages" -- "$@"
