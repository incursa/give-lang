#!/bin/sh
set -eu
cd "$(dirname "$0")/../.."
out=$(cd "$1" && pwd)
guard() { if test -e /private/tmp/give-next.MXkuG1tV/HOLD; then echo "HOLD" >&2; exit 77; fi; }
guard
export TMPDIR="$out/temp/" DOTNET_CLI_HOME="$out/home" NUGET_PACKAGES="$out/packages"
export DOTNET_PROCESSOR_COUNT=2 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=true DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true MSBUILDDISABLENODEREUSE=1
dest="$out/directory"
mkdir "$dest"
python3 -B - "$dest" <<'PY'
from pathlib import Path
import sys
dest = Path(sys.argv[1])
old = Path("Benchmarks/ServiceLatency")
source = (old / "Program.cs").read_text()
def change(before, after):
    global source
    if source.count(before) != 1:
        raise ValueError(before)
    source = source.replace(before, after)
change("var data = ", 'if (args[0] == "controls") { Job.Check(); return; }\nvar data = ')
change('args[1] switch { "give" => true, "cs" => false, _ => throw new ArgumentException() }', 'args[1]')
change("public Job(bool give,", "public Job(string arm,")
change("if (quote) triple = give ? Quoting.Service.Quote : Reference;\n        else triple = give ? Matched.Flows.Directory : ChainReference;\n        pair = give ? Matched.Flows.Balance : PairReference;",
       'if (mode is not ("directory-held" or "directory-cached")) throw new ArgumentException(mode);\n        triple = Select(arm);')
change("    private delegate Task<int> Double(int id, Provider a, Provider b, CancellationToken ct);\n", "")
change("    private readonly Double pair;\n", "")
change("independent ? pair(id, first, second, default) : ", "")
(dest / "Program.cs").write_text(source)
driver = Path("Benchmarks/MatchedMore/Driver.cs").read_text()
method = driver[driver.index("    private static async Task<int> ChainReference("):driver.index("    private static async Task<int> PairReference(")]
alias = next(s for s in driver.splitlines() if s.startswith("using Read ="))
(dest / "Direct.cs").write_text(alias + "\nsealed partial class Job\n{\n" + method + "}\n")
isolated = Path("Benchmarks/ServiceAttribution/Matched.cs").read_text()
body = isolated[isolated.index("    private static async ValueTask<int> Isolated"):isolated.index("    private static Triple Select")]
(dest / "Isolated.cs").write_text(isolated[:isolated.index("    // The comparison")] + body.replace('"Quote"', '"Directory"') + "}\n")
trace = Path("Experiments/Runtime/CallbackTrace.cs").read_text()
(dest / "ControlTrace.cs").write_text("namespace Monad.Runtime;\n\n" + trace[trace.index("public sealed class CallbackTrace"):].replace("CallbackTrace", "ControlTrace"))
PY
for mode in jit aot; do
    guard
    native=false
    if [ "$mode" = "aot" ]; then native=true; fi
    dotnet publish Benchmarks/ServiceDirectory/Directory.csproj -c Release -m:2 -nr:false -v:q --source "$out/feed" \
      -p:NuGetAudit=false -p:EnableSourceControlManagerQueries=false -p:UseSharedCompilation=false \
      --artifacts-path "$dest/build-$mode" -o "$dest/$mode" -p:Lab="$out" -r osx-arm64 \
      --self-contained true -p:RuntimeFrameworkVersion=10.0.16 -p:PublishAot="$native"
done
