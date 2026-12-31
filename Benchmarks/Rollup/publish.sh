#!/bin/sh
# Read pinned packages from a staged global-packages tree. Extract into scratch.
set -eu
cd "$(dirname "$0")/../.."
packages=${1:-tmp/native-aot-packages}
work="$PWD/tmp/rollup"
mkdir -p "$work/feed"
python3 - "$packages" "$work/feed" <<'PY'
import hashlib, json, shutil, sys
from pathlib import Path
for name, digest in json.loads(Path("Benchmarks/ScoreCapture/packages.json").read_text()).items():
    package = Path(sys.argv[1]) / name.removesuffix(".10.0.16.nupkg") / "10.0.16" / name
    if hashlib.sha256(package.read_bytes()).hexdigest() != digest:
        raise ValueError("unexpected package: " + name)
    shutil.copyfile(package, Path(sys.argv[2]) / name)
PY
export DOTNET_PROCESSOR_COUNT=2 NUGET_PACKAGES="$work/packages"
dotnet build Experiments/Library -c Release -m:2 -nr:false --source "$work/feed" \
    -p:UseSharedCompilation=false --artifacts-path "$work/compiler"
rules=$(mktemp -d "$work/rules.XXXXXXXX")
dotnet "$work/compiler/bin/Library/release/Monad.Library.dll" build Benchmarks/Rollup/Orders.msproj.json "$rules"
for mode in jit aot; do
    aot=false
    if [ "$mode" = aot ]; then aot=true; fi
    dotnet publish Benchmarks/Rollup/Rollup.csproj -c Release -r osx-arm64 \
        -m:2 -nr:false --self-contained true --source "$work/feed" \
        -p:RuntimeFrameworkVersion=10.0.16 -p:RuleDir="$rules" -p:PublishAot="$aot" \
        -p:UseSharedCompilation=false --artifacts-path "$work/build-$mode" -o "$work/$mode"
done
cp "$rules/api.json" "$work/api.json"
