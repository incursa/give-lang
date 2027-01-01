#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Offline managed and Wasm gates. Native AOT and desktop tests are separate.
set -eu
cd "$(dirname "$0")/../.."
base=Experiments/Fulfillment
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/fulfillment.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed"
for project in Library RecordRunner RequestHost NumericHost LocalRequests Fulfillment/Checks
do
    dotnet build "Experiments/$project" -c Release -m:2 -nr:false -v:q \
        --source "$work/feed" -p:NuGetAudit=false
done
plans="$work/plans"
python3 -B "$base/check.py" --out "$plans"
dotnet "$base/Checks/bin/Release/net10.0/FulfillmentChecks.dll" "$plans"
python3 -B "$base/local.py" --plans "$plans"
python3 -B "$base/targets.py" --plans "$plans"
