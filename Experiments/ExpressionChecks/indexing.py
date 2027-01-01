# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run from the repository root. Check real source, portable models, JS and bundles."""
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile
import hashlib
import json
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIBRARY = ROOT / "Experiments/Library/bin/Release/net10.0/Give.Library.dll"
TOOL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
PREVIEW = ROOT / "Experiments/DeveloperPreview/tools.py"


def check(ok, why):
    if not ok:
        raise AssertionError(why)


def run(*args, data=b"", reject=None):
    proc = subprocess.run(args, cwd=ROOT, input=data, capture_output=True, timeout=120)
    if reject:
        check(proc.returncode == 1 and not proc.stdout and reject.encode() in proc.stderr,
              (args, proc.returncode, proc.stderr[:512], proc.stdout[:128]))
    else:
        check(proc.returncode == 0 and not proc.stderr, (args, proc.stderr[:512], proc.stdout[:512]))
    return proc.stdout


def source(folder, name, code, cases=None):
    path = folder / (name + ".gv")
    # Source bytes contribute to module and bundle pins on every platform.
    path.write_bytes(code.encode("utf-8"))
    Path(str(path) + ".json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
    if cases is not None:
        Path(str(path) + ".tests.json").write_text(json.dumps({"schema": "give.tests.v1", "cases": cases}))
    return path


def suite(folder):
    def plan(program):
        out = folder / (program.name + ".plan.json")
        out.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
        return out

    # Build every byte independently, including a descriptor without a linked library.
    header = b"GML\0\x06\0\x01\x04view\0\0\0"
    body = b"\x01\x0eBuffers.Window" + bytes([1, 3, 4, 0, 0, 4, 2])
    operations = bytes([72, 6, 3, 1, 2, 3, 73, 4, 1, 4, 5, 0])
    payload = header + body + operations
    program = source(folder, "Window", "namespace Buffers; public bytes Window(bytes data, int i, int n) "
                     "{return Retain(Slice(data,i,n));}")
    compiled = run("dotnet", LIBRARY, "package", program).rstrip(b"\r\n")
    compact, listing, package, replay = [folder / ("window." + ext) for ext in ("gmb", "gasm", "json", "final.gmb")]
    compact.write_bytes(payload)
    run("dotnet", TOOL, "views", compact, listing)
    run("dotnet", TOOL, "views", listing, package)
    run("dotnet", TOOL, "views", package, replay)
    check(package.read_bytes() == compiled and replay.read_bytes() == payload and
          listing.read_bytes() == (HERE.parent / "ModelLanguage/examples/Window.gasm").read_bytes(),
          "independent reader, compiler and model disagree")
    rejected = folder / "no-downgrade.gmb"
    run("dotnet", TOOL, "format", package, rejected, reject="views profile")
    check(not rejected.exists(), "published unsupported format")
    print("PASS local view model, independent 50-byte compact writer, assembly, Give and older reader refusal")

    rates = HERE / "Rates.gv"
    run(sys.executable, PREVIEW, "test", rates)
    unwrap = ROOT / "examples/learn/Unwrap.gv"
    element = source(folder, "Element", """
int main(Request item) {
    return if (item.fromEnd) { item.source[^item.distance] } else { item.source[item.distance] };
}
record Request { bytes source; int distance; bool fromEnd; }
""")
    old = source(folder, "Earlier", "int main(bytes b){return ByteAt(b,0);}")
    letters = source(folder, "Letters", """
char main(Request item) {
    return if (item.fromEnd) { item.source[^item.distance] } else { item.source[item.distance] };
}
record Request { string source; int distance; bool fromEnd; }
""")
    search = source(folder, "Search", (ROOT / "examples/text/Search.gv").read_text(encoding="utf-8"))
    module = folder / "search.json"
    module.write_bytes(run("dotnet", LIBRARY, "pack", "Text.Search", search))
    client = source(folder, "Find", """
namespace Find;
import Text.Search;
public int main(char needle) { return IndexOf("A🎸eA", needle); }
""")
    linked = folder / "find.json"
    linked.write_bytes(run("dotnet", LIBRARY, "link", module,
                           hashlib.sha256(module.read_bytes()).hexdigest(), client))
    result = run("node", HERE / "indexing.cjs", plan(element), plan(unwrap), plan(rates), plan(old),
                 plan(letters), linked)
    print(result.decode().strip())
    for name in ("ByteWindow", "BracketWindow"):
        binary = plan(HERE / (name + ".gv"))
        result = run("node", HERE / "ranges.cjs", data=binary.read_bytes())
        check(result.count(b"valid: 660, bounds: 2496") == 2, result)
        print("PASS", name, "JS checked and guided 660 valid and 2496 invalid selections")

    # Even hidden syntax requires a newer reader to rebuild the source.
    dormant = source(folder, "Unused", "int main(){return 7;} int First(bytes b){return b[0];}",
                     [{"input": "", "value": "7"}])
    normal = source(folder, "Normal", "int main(){return 7;}")
    check(plan(dormant).read_bytes() == plan(normal).read_bytes(), "unused syntax changed scalar plan")
    console = source(folder, "ConsoleWindow", """
namespace Shipper; import Give.Console;
public int main(string data){
    var body = Slice(Utf8(data),1,2);
    Console.WriteLine(DecodeUtf8(Retain(body)));
    return 0;
}
""", [{"input": "<ab>", "stdout": "ab\n", "exit": 0}, {"input": "x", "stdout": "", "failure": "Bounds"}])
    both = source(folder, "Show", """
namespace Shipper; import Give.Console;
public int main(long n) {
    Console.WriteLine($"{n}: {Byte(7)[^1]}");
    return 0;
}
""", [{"input": "-9223372036854775808", "stdout": "-9223372036854775808: 7\n", "exit": 0}])
    for program in (unwrap, dormant, console, both):
        destination = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, destination)
        with ZipFile(destination) as z:
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v4", program)
            if program in (console, both):
                check(json.loads(z.read("plan.json"))["schema"] == "give.entries.v6", program)
        run(sys.executable, PREVIEW, "verify", destination)
    failed = folder / "legacy.zip"
    run(sys.executable, PREVIEW, "bundle", "--legacy-text", dormant, failed, reject="give.bundle.v4")
    check(not failed.exists(), "published a bundle that cannot be reproduced by a v1 reader")
    hidden = "private int Hidden(string s){var x=s[^1];return 0;}"
    sample = source(folder, "Hidden", "namespace Letters; public int main(){return 7;} " + hidden,
                    [{"input": "", "value": "7"}])
    check(plan(sample).read_bytes() == plan(normal).read_bytes(), "hidden char changed a pruned plan")
    archive = folder / "hidden.zip"
    run(sys.executable, PREVIEW, "bundle", sample, archive)
    run(sys.executable, PREVIEW, "verify", archive)
    fake = folder / "earlier.zip"
    with ZipFile(archive) as z, ZipFile(fake, "w") as downgraded:
        for item in z.infolist():
            data = z.read(item)
            if item.filename == "bundle.json":
                check(json.loads(data)["schema"] == "give.bundle.v13", sample)
                data = data.replace(b"give.bundle.v13", b"give.bundle.v12")
            downgraded.writestr(item, data)
    run(sys.executable, PREVIEW, "verify", fake, reject="Bundled schema differs")
    helper = source(folder, "Helper", "namespace Letters; public int Seven(){return 7;} " + hidden)
    data = run("dotnet", LIBRARY, "pack", "Letters", helper)
    check(json.loads(data)["schema"] == "give.module.v5", helper)
    module.write_bytes(data.replace(b"give.module.v5", b"give.module.v4"))
    run("dotnet", LIBRARY, "link", module, hashlib.sha256(module.read_bytes()).hexdigest(), client,
        reject="Scoped module metadata does not match")
    print("PASS dormant text indexing selects bundle v13 and module v5, both downgrades rejected")
    print("PASS view lifetime, nested syntax, hidden helper and mixed-profile console bundles")


if __name__ == "__main__":
    for project in ("Library", "RecordRunner", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / project, "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="views.", dir=ROOT / "tmp") as tmp:
        suite(Path(tmp))
