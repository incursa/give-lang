#!/bin/sh
# Stage only verified package archives. NuGet writes to a private package directory.
set -eu
cd "$(dirname "$0")/../.."
work="$PWD/tmp/ripgrep"
mkdir -p "$work/feed"
python3 - "$1" "$work/feed" <<'PY'
import hashlib, json, shutil, sys
from pathlib import Path
for name, pin in json.loads(Path("Benchmarks/ScoreCapture/packages.json").read_bytes()).items():
    package = name.removesuffix(".10.0.16.nupkg")
    src = Path(sys.argv[1]) / package / "10.0.16" / name
    if hashlib.sha256(src.read_bytes()).hexdigest() != pin:
        raise ValueError(f"Unexpected package: {name}")
    shutil.copyfile(src, Path(sys.argv[2]) / name)
PY
export NUGET_PACKAGES="$work/packages" DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1
dotnet build Experiments/Library -c Release -m:2 --source "$work/feed" --artifacts-path "$work/compiler"
tool="$work/compiler/bin/Library/release/Monad.Library.dll"
project=Benchmarks/Ripgrep/Exists.msproj.json
dotnet "$tool" plan "$project" > "$work/plan.json"
generation=$(mktemp -d "$work/emit.XXXXXX")
dotnet "$tool" build "$project" "$generation"
mkdir -p "$work/rules"
cp "$generation/ExistsRules.dll" "$generation/Monad.Runtime.dll" "$generation/api.json" "$work/rules/"
for mode in jit aot; do
    aot=false
    if [ "$mode" = aot ]; then aot=true; fi
    dotnet publish Benchmarks/Ripgrep/ExistsHost.csproj -c Release -r osx-arm64 -m:2 -nr:false \
        --self-contained true --source "$work/feed" -p:RuntimeFrameworkVersion=10.0.16 \
        -p:RuleDir="$work/rules" -p:PublishAot="$aot" -p:UseSharedCompilation=false \
        --artifacts-path "$work/build-$mode" -o "$work/$mode"
done
