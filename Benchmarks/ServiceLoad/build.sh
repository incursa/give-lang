#!/bin/sh
# OUT must be a fresh absolute path with the seven pinned offline packages in feed/.
set -eu
cd "$(dirname "$0")/../.."
lab=$(cd "$1" && pwd)
out=$(cd "$2" && pwd)
guard() { test -n "${GIVE_LAB_HOLD:-}" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
guard
mkdir -p "$out/temp" "$out/home" "$out/packages"
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages" RestoreSources="$out/feed"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
export MSBUILDDISABLENODEREUSE=1 DOTNET_NOLOGO=true
guard
python3 -B - "$out/feed" <<'PY'
import hashlib,json,sys
from pathlib import Path
files = {p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in Path(sys.argv[1]).glob("*.nupkg")}
if files != json.loads(Path("Benchmarks/ScoreCapture/packages.json").read_text()):
    raise ValueError("pinned local .NET 10.0.16 feed required")
PY
for mode in jit aot; do
    native=false
    if [ "$mode" = aot ]; then native=true; fi
    test ! -e "$out/$mode" || exit 1
    guard
    dotnet publish Benchmarks/ServiceLoad/ServiceLoad.csproj -c Release -m:2 -nr:false -v:q --source "$out/feed" \
      -p:NuGetAudit=false -p:UseSharedCompilation=false -p:EnableSourceControlManagerQueries=false \
      --artifacts-path "$out/build-$mode" -o "$out/$mode" -p:Lab="$lab" -r osx-arm64 \
      --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$native"
done
