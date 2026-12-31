#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."

mkdir -p tmp/interop
out=$(mktemp -d "$PWD/tmp/interop/shipping.XXXXXX")
dotnet run -c Release --project Experiments/Library -- build \
    Experiments/Interop/Shipping/Shipping.msproj.json "$out"
dotnet run -c Release --project Experiments/Interop/Consumer --property:ShippingDir="$out" -- "$@"
