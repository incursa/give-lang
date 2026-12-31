#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
out=$(cd "$1" && pwd)
guard() { if test -e /private/tmp/give-next.MXkuG1tV/HOLD; then echo "HOLD" >&2; exit 77; fi; }
guard
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
cmp "$out/Quote/lib/Monad.Runtime.dll" "$out/extra/lib/Monad.Runtime.dll"
mkdir "$out/latency"
# Reuse the exact three historical reference methods. No top-level benchmark loop imported.
python3 -B - "$out/latency/References.cs" <<'PY'
from pathlib import Path
import sys
quote=Path("Benchmarks/MatchedNext/Service/Driver.cs").read_text()
flow=Path("Benchmarks/MatchedMore/Driver.cs").read_text()
header=quote[:quote.index("var data =")] + next(s for s in flow.splitlines() if s.startswith("using Read ="))
methods=quote[quote.index("    private static async Task<int> Reference("):quote.index("    private void Event(")]
methods+=flow[flow.index("    private static async Task<int> ChainReference("):flow.index("    private static byte[] LabelsReference(")]
Path(sys.argv[1]).write_text(header+"\nsealed partial class Job\n{\n"+methods+"}\n")
PY
for mode in jit aot; do
    guard
    native=false
    if [ "$mode" = "aot" ]; then native=true; fi
    dotnet publish Benchmarks/ServiceLatency/Latency.csproj -c Release -m:2 -nr:false -v:q --source "$out/feed" \
      -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false \
      --artifacts-path "$out/latency/build-$mode" -o "$out/latency/$mode" -p:Lab="$out" -r osx-arm64 \
      --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$native"
done
