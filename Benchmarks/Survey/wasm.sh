set -eu
out=tmp/wasm
mkdir -p "$out"
for target in Library PlanWasm; do
  dotnet build "Experiments/$target" -c Release -m:1 --artifacts-path "$out/build"
done
dotnet "$out/build/bin/Library/release/Give.Library.dll" plan Benchmarks/Wasm/Pair.msproj.json > "$out/pair.json"
dotnet "$out/build/bin/PlanWasm/release/Give.PlanWasm.dll" build "$out/pair.json" "$out/pair.wasm"
node Benchmarks/Wasm/run.cjs
