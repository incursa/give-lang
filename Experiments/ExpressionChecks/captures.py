# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Replay projected loop inputs through the public model and source contracts."""
import importlib.util
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from block_models import HOST
from indexing import LIBRARY, PREVIEW, ROOT, TOOL, check, run, source

FREIGHT = ROOT / "examples/learn/Freight.gv"
PROBE = """
namespace Quote;
record Price { int cost; int unused; requires Valid; }
bool Valid(int cost, int unused) { return cost >= 0; }
record Envelope { Price offer; }
int ReadCost(Envelope e) { return e.offer.cost; }
public int main(int n) {
    var box=Envelope(Price(n-2,1/0));
    var add=(int i)=>i+ReadCost(box);
    var total=0;
    for (var i=0;i<n;i++) {
        for (var j=0;j<2;j++) {
            if (i==2) {break;}
            total=add(total)+box.offer.cost;
        }
        if (i==2) {break;}
    }
    return total;
}
"""


def replay(folder, path, profile, oracle):
    name = path.stem
    package, text, binary, rebuilt, repeated = (folder / (name + "." + ext)
        for ext in ("json", "gasm", "gmb", "final.json", "final.gmb"))
    package.write_bytes(run("dotnet", LIBRARY, "package", path))
    for before, after in ((package, text), (text, binary), (binary, rebuilt), (rebuilt, repeated)):
        run("dotnet", TOOL, profile, before, after)
    check(rebuilt.read_bytes().strip() == package.read_bytes().strip() and
          repeated.read_bytes() == binary.read_bytes(), "capture model changed")
    check(json.loads(package.read_bytes())["exports"] == [name + ".main"], "private step escaped")
    if name == "Freight":
        listing = text.read_text()
        check(listing.count("field rates(") == 1 and listing.count("field first(") == 1 and
              listing.count("field extra(") == 1 and
              "private Freight.Loop0(%1: i32, %2: i32, %3: i32, %4: i32)" in listing, "duplicate projection")
    else:
        check("call Quote.ReadCost" in text.read_text(), "lost helper call")
    numbers = range(-8, 65)
    batch = "".join(json.dumps(dict(id=str(n), entry=name + ".main", args=[str(n)])) + "\n" for n in numbers)
    for options in (["--checked"], []):
        rows = [json.loads(line) for line in run("dotnet", HOST, "--serve", rebuilt, "--workers", "3",
                                                *options, data=batch.encode()).splitlines()]
        check(len(rows) == len(numbers) and all(not row["calls"] and row["publication"] is None for row in rows)
              and {r["id"]: (r["value"], r["failure"]) for r in rows} ==
              {str(n): oracle(n) for n in numbers}, (name, rows[:12]))
    model = run("dotnet", LIBRARY, "project-plan", path)
    run("node", "-e", """
const assert = require('node:assert/strict');
require('./Experiments/PipelineJS/scalar.js');
const model = require('node:fs').readFileSync(0);
for (const proof of [false, true]) {
    const run = GiveScalar.read(model, {proof});
    for (let n=-8n;n<=64n;n++) {
        if (process.argv[1]==='Freight') assert.equal(run(n), n>0n ? 4n*n+3n : 0n);
        else if (n===1n) assert.throws(()=>run(n), e=>e.code===4n);
        else assert.equal(run(n), n>1n ? 8n*(n-2n) : 0n);
    }
}
""", name, data=model)
    print("PASS", name, "projected inputs, readable and compact model, 73 requests per mode in CLR and JS")


def archives(folder):
    spec = importlib.util.spec_from_file_location("preview", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    plain = "namespace Same; public int main(int n){return n;}"
    original = source(folder, "Original", plain)
    dormant = source(folder, "Unused", plain + """
record Rate { int value; }
int Never(Rate a){var x=0;for(var i=0;i<1;i++){x=x+a.value;}return x;}
""", [{"input": "3", "value": "3"}])
    console = source(folder, "Printed", """
namespace Printed;
import Give.Console;
record Label {string name;}
public int main(int n){
    var item=Label("box");
    for(var i=0;i<n;i++){Console.WriteLine(item.name);}
    return 0;
}
""", [{"input": "0", "stdout": "", "exit": 0}, {"input": "2", "stdout": "box\nbox\n", "exit": 0}])
    base = run("dotnet", LIBRARY, "project-plan", original)
    check(base == run("dotnet", LIBRARY, "project-plan", dormant), "uncalled loop changed the plan")
    for program in (FREIGHT, dormant, console):
        dest = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, dest)
        run(sys.executable, PREVIEW, "verify", dest)
        with ZipFile(dest) as archive:
            check(json.loads(archive.read("bundle.json"))["schema"] == "give.bundle.v10", program)
            plan = archive.read("plan.json")
            files = {name: archive.read(name) for name in archive.namelist() if name not in ("plan.json","bundle.json")}
        for tag in ("give.bundle.v5", "give.bundle.v6", "give.bundle.v9"):
            bad = folder / (program.name + tag + ".zip")
            bad.write_bytes(tools.bundle(program.name, files, plan, tag))
            run(sys.executable, PREVIEW, "verify", bad, reject="give verify failed")
        for flag in ("--rebuild-original", "--legacy-text"):
            run("dotnet", LIBRARY, "project-plan", flag, program, reject="GV2054")
    print("PASS v10 fields, unused helper, ordered console, nine forged source tags and both historical modes")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        folder = Path(temp)
        replay(folder, FREIGHT, "loops", lambda n: (str(4*n+3 if n>0 else 0), None))
        replay(folder, source(folder, "Quote", PROBE), "blocks",
               lambda n: (None,"Contract") if n==1 else (str(8*(n-2) if n>1 else 0), None))
        archives(folder)
