#!/bin/sh
# The caller owns the shared timing lock for this entire script.
set -eu
cd "$(dirname "$0")/../.."
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/period-pair.XXXXXXXX")
echo "Period measurements in $work"
export MSBUILDDISABLENODEREUSE=1
driver=Benchmarks/Preview/Domain/measure.py

prepare_period() {
    mkdir "$work/$1"
    git archive -o "$work/$1.tar" "$2"
    test "$(git get-tar-commit-id < "$work/$1.tar")" = "$2"
    tar -xf "$work/$1.tar" -C "$work/$1"
    for f in "$driver" Benchmarks/Preview/Domain/measure.cjs Benchmarks/Preview/resources.py; do
        cmp "$f" "$work/$1/$f"
    done
}
prepare_period baseline 82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d
prepare_period preview a31816c69d1979dd9f97f5bef69b7f4a972c8f0a
prepare_period combined b43f9c77455ed04cdb80e77116e45f7b960ef5ac
for arm in baseline preview; do
    # Use the same absolute paths for both compilations. A project's
    # object directory is embedded in its C# reference DLL as a PDB path.
    mv "$work/$arm" "$work/source"
    (cd "$work/source" && python3 -Bu "$driver" "$work/bin" --build)
    mv "$work/source" "$work/$arm"
    mv "$work/bin" "$work/$arm-bin"
done
for f in period.json time.json valid.csv mixed.csv handwritten/GiveNumeric.dll handwritten/GiveNumeric.wasm; do
    cmp "$work/baseline-bin/$f" "$work/preview-bin/$f"
done
(cd "$work/combined" && ./give build-plan "$work/preview-bin/period.json" "$work/combined-kernel")
for f in GiveNumeric.dll GiveNumeric.wasm api.json; do
    cmp "$work/combined-kernel/$f" "$work/preview-bin/kernel/$f"
done
(cd "$work/preview" && ./give explain-plan "$work/preview-bin/period.json") > "$work/lowering.json"

for name in baseline-a preview-a preview-b baseline-b; do
    arm=${name%-*}
    echo "$name"
    (cd "$work/$arm" && python3 -Bu "$driver" "$work/$arm-bin" --out "$work/$name.json")
done
python3 -B Benchmarks/Preview/period_pair.py --collect "$work" --file "$work/period.json.gz" > "$work/summary.json"
echo "PASS Period comparison at $work/period.json.gz"
