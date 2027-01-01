#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
src=Experiments/Adapters
mkdir -p tmp/adapters
work=$(mktemp -d "$PWD/tmp/adapters/run.XXXXXX")
mkdir "$work/Consumer" "$work/packages"
restore="-p:RestoreSources=$work/packages"
dotnet run -c Release --project Experiments/Library "$restore" -- \
    build "$src/Delivery/Delivery.msproj.json" "$work/lib"
dotnet build -c Release "$src/Generator" "$restore" -v quiet
generator="$src/Generator/bin/Release/net10.0/Generator.dll"
api="$work/lib/api.json"
schema="$src/Delivery/adapter.json"
generated="$work/Consumer/Delivery.g.cs"
dotnet "$generator" test "$api" "$schema"
dotnet "$generator" generate "$api" "$schema" "$generated"
dotnet "$generator" verify "$api" "$schema" "$generated"
dotnet "$generator" generate "$api" "$src/Delivery/pickup.json" "$work/Consumer/Pickup.g.cs"

# Stale and invalid files must be detected without replacing the caller's file.
printf 'stale\n' > "$work/stale.cs"
if dotnet "$generator" verify "$api" "$schema" "$work/stale.cs" 2>"$work/stale.log"; then exit 1; fi
grep -q 'stale' "$work/stale.log"
if dotnet "$generator" generate "$api" "$schema" "$work/stale.cs" 2>"$work/existing.log"; then exit 1; fi
test "$(cat "$work/stale.cs")" = stale
cp "$src"/Consumer/*.cs "$src"/Consumer/*.csproj "$work/Consumer/"
dotnet run -c Release --project "$work/Consumer" "$restore"
if dotnet build -c Release "$work/Consumer" --no-restore -p:DefineConstants=SWAP_IDS > "$work/swap.log" 2>&1; then
    echo "Unexpectedly compiled a swapped OrderId and CustomerId." >&2
    exit 1
fi
grep -q 'CS1503.*CustomerId.*OrderId' "$work/swap.log" || { cat "$work/swap.log" >&2; exit 1; }
echo "C# rejected swapped nominal IDs. Generated code and receipts tested in $work"
