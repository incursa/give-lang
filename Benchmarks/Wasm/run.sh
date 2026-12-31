#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
out=tmp/wasm
mkdir -p "$out"
dotnet build Experiments/Library -c Release -m:1 --nologo
dotnet build Experiments/PlanWasm -c Release -m:1 --nologo
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan \
    Benchmarks/Wasm/Pair.msproj.json > "$out/pair.json"
dotnet Experiments/PlanWasm/bin/Release/net10.0/Monad.PlanWasm.dll build "$out/pair.json" "$out/pair.wasm"
node Benchmarks/Wasm/run.cjs "$@"
