#!/bin/sh
# Run after run.sh. Four fresh-process controls via the shared harness.
set -eu
cd "$(dirname "$0")/../.."
harness="${HARNESS:-Benchmarks/Harness/run.py}"
source_id="${1:?Pass a source revision for provenance}"
for variant in raw request; do
    track=A
    if [ "$variant" = request ]; then track=B; fi
    for mode in inline auto; do
        python3 "$harness" --name wasm-xorshift32 --track "$track" --variant "$variant-$mode" \
            --source "$source_id" --input synthetic-xorshift32-v1 --units 5 --unit pairs \
            --warmup 1 --repeat 5 --version-cmd 'node --version' --version-cmd 'dotnet --version' \
            --expect-json '{"pair":2918781402,"rounds":8000000,"reps":5}' --metrics-key metrics \
            --artifact Benchmarks/Wasm/bench.js --artifact Benchmarks/Wasm/kernel.js \
            --artifact Benchmarks/Wasm/worker.js --artifact Benchmarks/Wasm/run.cjs \
            --artifact Experiments/PlanBrowser/browser.js --artifact Experiments/Text/browser.js \
            --artifact tmp/wasm/pair.json --artifact tmp/wasm/pair.wasm \
            --out "tmp/wasm/cold-$variant-$mode.json" \
            -- node Benchmarks/Wasm/run.cjs --one "$variant" "$mode"
    done
done
