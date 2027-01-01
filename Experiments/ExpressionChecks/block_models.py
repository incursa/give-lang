# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise blocks through independent portable input, both hosts and source archives."""
import importlib.util
import json
import sys
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, ROOT, LIBRARY, TOOL, PREVIEW, check, run, source

HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
FIXTURE = ROOT / "Experiments/ModelLanguage/examples/Seeds.gasm"


def portable(folder, seeds):
    """Encode two carried integers without Give, JSON or a shared opcode table."""
    step = b"\x0bSeeds.Loop0"
    header = b"GML\0\x08\0\x02\x18iteration.locals.int.int\x0elocals.int.int\0\0\0\x02"
    private = step + bytes([0, 2, 7, 0, 6, 7, 84, 0, 0, 1, 1, 84, 0, 1, 1, 1, 0, 0,
                            0, 15, 2, 1, 5, 5, 0, 2, 3, 4, 83, 7, 2, 4, 7, 85, 6, 2, 6, 8, 9, 0])
    public = (b"\x0aSeeds.main" + bytes([1, 1, 0, 0, 5, 0, 0, 0, 0, 0, 2, 83, 7, 2, 2, 3, 80, 7]) +
              step + bytes([0, 2, 1, 4, 84, 0, 0, 1, 5, 6, 0]))
    compact, listing, package, replay = [folder / ("Seeds." + ext) for ext in ("gmb", "gasm", "json", "final.gmb")]
    payload = header + private + public
    compact.write_bytes(payload)
    for before, after in ((compact, listing), (listing, package), (package, replay)):
        run("dotnet", TOOL, "blocks", before, after)
    check(FIXTURE.read_bytes() == listing.read_bytes(), "different handwritten block model")
    check(replay.read_bytes() == payload, "different compact bytes")
    check(package.read_bytes().strip() == run("dotnet", LIBRARY, "package", seeds).strip(), "source disagreement")
    expected = {}
    first, second = 0, 1
    for n in range(48):
        expected[str(n)] = (str(first), None) if n < 47 else (None, "Overflow")
        first, second = second, first + second
    requests = "".join(json.dumps(dict(entry="Seeds.main", args=[n], id=n)) + "\n" for n in expected)
    for options in (["--checked"], []):
        rows = [json.loads(line) for line in run("dotnet", HOST, "--serve", package, "--workers", "3",
                                                *options, data=requests.encode()).splitlines()]
        check(len(rows) == len(expected) and all(not row["calls"] and row["publication"] is None for row in rows)
              and {row["id"]: (row["value"], row["failure"]) for row in rows} == expected, "Fibonacci demand")
    for i, damaged in enumerate((payload[:4] + b"\x07" + payload[5:], payload.replace(b"\x54\0\0", b"\x54\0\x02"),
                                 payload.replace(b"\x55\x06", b"\x52\x06"), payload + b"\0")):
        check(payload != damaged, "missing opcode")
        bad, out = folder / f"bad{i}.gmb", folder / f"bad{i}.gasm"
        bad.write_bytes(damaged)
        run("dotnet", TOOL, "blocks" if i else "loops", bad, out, reject="give model:")
        check(not out.exists(), "published rejected listing")
    run("dotnet", TOOL, "loops", package, folder / "legacy.gmb", reject="blocks profile")
    print("PASS authored Seeds GML 8, both representations, compiler bytes, 48 rows per mode, bad opcodes, old tags")


def suite(folder):
    seeds = source(folder, "Seeds", """
namespace Seeds;
public int main(int n) {
    var first = 0;
    var second = 1;
    for (var i=0; i<n; i++) {
        var next = first + second;
        first = second;
        second = next;
    }
    return first;
}
""", [{"input": "46", "value": "1836311903"}, {"input": "47", "failure": "Overflow"}])
    orders = ROOT / "examples/learn/Orders.gv"
    exits = source(folder, "Outer", """
int main(int n) {
    var hits=0;
    for (var i=0;i<n;i++) {
        for (var j=0;j<2;j++) {
            if (i==1) { { return i*100+hits; } }
            hits=hits+1;
        }
    }
    return hits;
}
""")
    lazy = source(folder, "Lazy", """
int main(int n){
    var a=0;var b=9;
    for(var i=0;i<n;i++){a=a+1;b=b+1/(i-i);}
    if(n==2){return b;}return a;
}
""")
    shared = source(folder, "Common", """
int main(int n){
    var a=Fold(1,0,Step);
    for(var i=0;i<n;i++){a=a+Fold(1,2147483647,Step);}
    return a;
}
int Step(int x,int i) {return x+1;}
""")
    paths = []
    for program in (seeds, orders, exits, lazy, shared):
        file = folder / (program.name + ".plan.json")
        file.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
        check(json.loads(file.read_bytes())["schema"] == "give.scalar.v12", file)
        paths.append(file)
    print(run("node", HERE / "blocks.cjs", *paths).decode(), end="")
    portable(folder,seeds)
    bundles(folder, seeds, orders)


def bundles(folder, seeds, orders):
    identity = [{"input": "5", "value": "5"}]
    dormant = source(folder, "Unused", """
namespace Unused;
private int Hidden(int n) { { var x=n; return x; } }
public int main(int n){return n;}
""", identity)
    disjoint = source(folder, "Sides", """
namespace Sides;
public int main(int n){
    if (n<0) { var x=0; return x; }
    else { var x=n; return x; }
}
""", identity)
    console = source(folder, "Print", """
namespace Print;
import Give.Console;
public int main(int n) {
    var count=0;
    for(var i=0;i<n;i++) {
        for(var j=0;j<2;j++) {
            { Console.WriteLine($"{i},{j}"); }
            if (i==1) {return 1;}
            count=count+1;
        }
    }
    Console.WriteLine("end");
    return 0;
}
""", [{"input": "1", "stdout": "0,0\n0,1\nend\n", "exit": 0},
      {"input": "3", "stdout": "0,0\n0,1\n1,0\n", "exit": 1}])
    spec = importlib.util.spec_from_file_location("preview", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    for program, version in ((seeds, "give.scalar.v12"), (orders, "give.scalar.v12"), (console, "give.entries.v8"),
                             (disjoint, "give.scalar.v1"), (dormant, "give.scalar.v1")):
        dest = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, dest)
        with ZipFile(dest) as z:
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v7", program)
            plan = z.read("plan.json")
            check(json.loads(plan)["schema"] == version, (program, json.loads(plan)["schema"]))
            sources = {name: z.read(name) for name in z.namelist() if name not in ("bundle.json", "plan.json")}
        run(sys.executable, PREVIEW, "verify", dest)
        # Valid archive and file hashes, intentionally wrong source semantics.
        for old in ("give.bundle.v5", "give.bundle.v6"):
            forged = folder / (program.name + old + ".zip")
            forged.write_bytes(tools.bundle(program.name, sources, plan, old))
            run(sys.executable, PREVIEW, "verify", forged, reject="give verify failed")
    for flag in ("--legacy-text", "--rebuild-original"):
        legacy = folder / "old.zip"
        run(sys.executable, PREVIEW, "bundle", flag, seeds, legacy, reject="give bundle failed")
        check(not legacy.exists(), "published old bundle")
    print("PASS block bundle replay, dormant source, disjoint names, status 1, ten forged source markers")


if __name__ == "__main__":
    with TemporaryDirectory() as temporary:
        suite(Path(temporary))
