# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the public loop readers from a checkout with offline .NET and Node."""
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, ROOT, LIBRARY, TOOL, PREVIEW, check, run, source


def portable(folder, savings):
    # Independent GML 7 body. The first helper has two arguments, a false stop
    # bit and a checked update. Opcodes 80 and 82 encode the call and the pair.
    header = b"GML\0\x07\0\x01\x0diteration.int\0\0\0\x02"
    step = b"\x0dSavings.Loop0"
    private = step + bytes([0, 2, 0, 0, 6, 5, 0, 0, 0, 15, 2, 1, 3,
                            0, 0, 10, 5, 0, 2, 1, 5, 82, 6, 2, 4, 6, 7, 0])
    public = b"\x0cSavings.main" + bytes([1, 1, 0, 0, 2, 0, 0, 0, 80, 0]) + step + bytes([0, 2, 1, 2, 3, 0])
    compact, listing, package, replay = [folder / ("savings." + ext) for ext in ("gmb", "gasm", "json", "final.gmb")]
    compact.write_bytes(header + private + public)
    for left, right in ((compact, listing), (listing, package), (package, replay)):
        run("dotnet", TOOL, "loops", left, right)
    check(compact.read_bytes() == replay.read_bytes(), "independent bytes changed")
    check(package.read_bytes().strip() == run("dotnet", LIBRARY, "package", savings).strip(), "different compiler plan")
    print("PASS Savings independent GML 7, both representations and exact compiler output")


def suite(folder):
    def plan(program):
        dest = folder / (program.name + ".plan.json")
        dest.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
        return dest

    savings = ROOT / "examples/learn/Savings.gv"
    code = savings.read_text(encoding="utf-8")
    near = source(folder, "Near", code.replace("dollars = 0", "dollars = 2147155967"))
    twice = source(folder, "Twice", code.replace("return dollars;",
                   "for (var i=0;i<2;i++) { dollars=dollars+i; } return dollars;"))
    old = source(folder, "Old", "int main(int n) {return Fold(n,0,Step);} int Step(int x,int i) {return x+5;}")
    scan = HERE / "Scan.gv"
    plans = [plan(p) for p in (savings, near, scan, twice, old)]
    for p in plans[:-1]:
        check(json.loads(p.read_bytes())["schema"] == "give.scalar.v11", p)
    check(json.loads(plans[-1].read_bytes())["schema"] == "give.scalar.v2", "old fold changed")
    many = source(folder, "Many", "int main(int n){var x=0;" +
                  "for(var i=0;i<n;i++){x=x+1;}" * 63 + "return x;}")
    print(run("node", HERE / "loops.cjs", *plans, plan(many)).decode(), end="")
    portable(folder, savings)

    dormant = source(folder, "Dormant", """
namespace Dormant;
private int Hidden(int n){var sum=0;for(var i=0;i<n;i++){sum=sum+i;}return sum;}
public int main(int n){return n;}
""", [{"input": "9", "value": "9"}])
    console = source(folder, "Days", """
namespace Days;
import Give.Console;
public int main(int days) {
    var total = 0;
    Console.WriteLine("start");
    for (var day = 0; day < days; day++) {
        if (day == 1) { continue; }
        if (day == 3) { break; }
        Console.WriteLine($"day {day}");
        total = total + 5;
    }
    Console.WriteLine($"total {total}");
    return 0;
}
""", [{"input": "0", "stdout": "start\ntotal 0\n", "exit": 0},
      {"input": "1000000", "stdout": "start\nday 0\nday 2\ntotal 10\n", "exit": 0}])
    for program, version in ((savings, "give.scalar.v11"), (dormant, "give.scalar.v1"), (console, "give.entries.v7")):
        destination = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, destination)
        with ZipFile(destination) as z:
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v5", program)
            check(json.loads(z.read("plan.json"))["schema"] == version, program)
        run(sys.executable, PREVIEW, "verify", destination)
    failed = folder / "legacy.zip"
    run(sys.executable, PREVIEW, "bundle", "--legacy-text", dormant, failed, reject="give.bundle.v5")
    check(not failed.exists(), "published a loop bundle with legacy source metadata")
    print("PASS source-only hidden loop, console order, current bundles and legacy rejection")


if __name__ == "__main__":
    for project in ("Library", "RecordRunner", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / project, "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="loops.", dir=ROOT / "tmp") as tmp:
        suite(Path(tmp))
