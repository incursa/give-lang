#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

# Offline replay. The real editor exercises are separate.
set -eu
cd "$(dirname "$0")/../.."
base=Experiments/ShippingQuote
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/shipping-quote.XXXXXXXX")
trap 'rm -rf "$work"' EXIT
mkdir "$work/feed"
for project in Library SuspensionChecks LocalRequests
do
    dotnet build "Experiments/$project" -c Release -m:2 -nr:false -v:q \
        --source "$work/feed" -p:NuGetAudit=false
done
plans="$work/plans"
python3 -IB "$base/check.py" --out "$plans"
dotnet Experiments/SuspensionChecks/bin/Release/net10.0/SuspensionChecks.dll --quote "$plans"
python3 -IB "$base/nested.py"
python3 -IB "$base/local.py" --plans "$plans"
