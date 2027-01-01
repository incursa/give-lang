#!/bin/sh
# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

set -eu
cd "$(dirname "$0")/../.."
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/order-checks.XXXXXX")
echo "OrderChecks artifacts in $work"
mkdir "$work/local"
suite=Experiments/OrderChecks
dotnet build Experiments/Library -c Release --artifacts-path "$work/build" -o "$work/tool" \
    --source "$work/local" --nologo -v:q
cli="$work/tool/Monad.Library.dll"
dotnet "$cli" build "$suite/Orders.msproj.json" "$work/lib"
dotnet "$cli" plan "$suite/Orders.msproj.json" >"$work/plan.json"
dotnet run -c Release --project "$suite" --artifacts-path "$work/build" \
    --property:RestoreSources="$work/local" --property:FixtureDir="$work/lib" -- "$work/lib/api.json" "$work/plan.json"

echo 'int Example(int key) { var ignored = Give(key); return key; }' >"$work/Test.msf"
example="$work/Sample.msproj.json"
write_manifest() {
    printf '{"assembly":"Example","type":"Probe.Api","sources":["Test.msf"],"exports":["Example"],"clrImports":[{"name":"Give","input":"int","output":"int",%s}]}\n' "$1" >"$example"
}
# Positive control from the same template. Mutate only the effect declaration.
long=$(printf '%0200d' 0 | tr 0 A)
write_manifest "\"effect\":\"ordered\",\"resource\":\"$long\""
dotnet "$cli" check "$example"
count=0
for invalid in \
    '"effect":"ordered"' \
    '"effect":"ordered","resource":null' \
    '"effect":"ordered","resource":""' \
    '"effect":"ordered","resource":"9input"' \
    '"effect":"ordered","resource":"two names"' \
    '"effect":"ordered","resource":"entrée"' \
    '"effect":"ordered","resource":123' \
    '"effect":"ordered","resource":"one","resource":"two"' \
    '"effect":"read","resource":"one"' \
    '"effect":"pure","resource":"one"' \
    "\"effect\":\"ordered\",\"resource\":\"${long}A\""
do
    write_manifest "$invalid"
    if dotnet "$cli" check "$example" --json >"$work/check.json"; then
        echo "check accepted $invalid" >&2; exit 1
    else
        test "$?" -eq 1
    fi
    grep -q 'MS5299' "$work/check.json"
    if dotnet "$cli" build "$example" "$work/invalid" 2>"$work/build.log"; then
        echo "build accepted $invalid" >&2; exit 1
    else
        test "$?" -eq 1
    fi
    grep -q 'MS5299' "$work/build.log"
    test ! -e "$work/invalid"
    count=$((count + 1))
done
echo "PASS $count malformed resource declarations rejected by check and build"
