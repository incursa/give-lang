#!/bin/sh
# Offline Apple Silicon replay. Supply a new output directory with feed/ containing the pinned packs.
set -eu
cd "$(dirname "$0")/../.."
out=$(cd "$1" && pwd)
hold=/private/tmp/give-next.MXkuG1tV/HOLD
guard() { if test -e "$hold"; then echo "HOLD" >&2; exit 77; fi; }
guard
mkdir -p "$out/temp" "$out/home" "$out/packages"
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
export NuGetAudit=false UseSharedCompilation=false EnableSourceControlManagerQueries=false RestoreSources="$out/feed"
svc=Benchmarks/MatchedNext/Service
tool="$out/build/bin/Library/release/Monad.Library.dll"
lab() {
    guard
    dotnet "$@" -c Release -m:2 -nr:false -v:q --source "$out/feed" -p:NuGetAudit=false -p:UseSharedCompilation=false -p:EnableSourceControlManagerQueries=false
}
python3 -B - "$out/feed" <<'PY'
import hashlib,json,sys
from pathlib import Path
feed=Path(sys.argv[1])
if {p.name:hashlib.sha256(p.read_bytes()).hexdigest() for p in feed.glob("*.nupkg")} != json.loads(Path("Benchmarks/ScoreCapture/packages.json").read_text()):
    sys.exit("Expected only the seven pinned .NET 10.0.16 packs in feed/")
PY
if test ! -f "$tool"; then lab build Experiments/Library --artifacts-path "$out/build"; fi
for key in Quote controls; do
    guard
    if test "$key" = Quote; then project=$svc/Quote.msproj.json; else project=Experiments/ClrInterop/Quotes/Quotes.msproj.json; fi
    mkdir -p "$out/$key"
    dotnet "$tool" inspect "$project" > "$out/$key/inspect.json"
    guard
    if test ! -e "$out/$key/lib"; then dotnet "$tool" build "$project" "$out/$key/lib"; fi
done
for deployment in jit aot; do
    aot=false
    if test "$deployment" = aot; then aot=true; fi
    lab publish "$svc/Driver.csproj" --artifacts-path "$out/build-$deployment" -o "$out/Quote/$deployment" \
        -p:RuleDir="$out/Quote/lib" -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$aot"
done
