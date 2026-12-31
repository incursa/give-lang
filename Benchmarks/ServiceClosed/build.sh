#!/bin/sh
# build.sh WORK SEQ_LIB BOUND_LIB
set -eu
cd "$(dirname "$0")/../.."
work=$(cd "$1" && pwd)
orig=$(cd "$2" && pwd)
bound=$(cd "$3" && pwd)
guard() { test ! -e /private/tmp/give-next.MXkuG1tV/HOLD; }
guard
export TMPDIR="$work/temp/" DOTNET_CLI_HOME="$work/home" NUGET_PACKAGES="$work/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
mkdir "$work/sources"
python3 -B - "$work" <<'PY'
from pathlib import Path
import sys, struct
root=Path(sys.argv[1])
dest=root/'sources'
(root/'ids.bin').write_bytes(struct.pack("<2048i", *range(1,2049)))
source = Path("Benchmarks/ServiceLatency/Program.cs").read_text()
head = source[:source.index("    private delegate Task<int> Triple")]
before = 'args[1] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() }'
if head.count(before) != 1: raise ValueError("review arm selection")
head = head.replace(before, "args[1]").replace("var data = ", 'if (args[0] == "controls") { Job.Check(args[1]); return; }\nvar data = ')
(dest/'Program.cs').write_text(head + source[source.index("    // Darwin arm64"):])
matched = Path("Benchmarks/ServiceAttribution/Matched.cs").read_text()
(dest/'Dynamic.cs').write_text(matched[:matched.index("    private static Triple Select")] + "}\n")
trace = Path("Experiments/Runtime/CallbackTrace.cs").read_text()
(dest/'ControlTrace.cs').write_text("namespace Monad.Runtime;\n\n" + trace[trace.index("public sealed class CallbackTrace"):].replace("CallbackTrace", "ControlTrace"))
PY
for image in companion original; do
    rules=$bound
    isorig=false
    if [ "$image" = original ]; then rules=$orig; isorig=true; fi
    for mode in jit aot; do
        guard
        native=false
        if [ "$mode" = aot ]; then native=true; fi
        dotnet publish Benchmarks/ServiceClosed/Closed.csproj -c Release -m:2 -nr:false -v:q --source "$work/feed" \
          -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false \
          --artifacts-path "$work/build-$image-$mode" -o "$work/$image/$mode" -p:Lab="$work" -p:Rules="$rules" \
          -p:Original="$isorig" -r osx-arm64 --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$native"
    done
done
