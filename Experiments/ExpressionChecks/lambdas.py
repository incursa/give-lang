# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check local function lowering at the public package, model, JS and archive boundaries."""
import importlib.util
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from block_models import HOST
from indexing import HERE, ROOT, LIBRARY, TOOL, PREVIEW, check, run, source


def models(folder, program, profile, result):
    public = program.stem + ".main"
    plan, package, listing, compact, rebuilt, replay = (
        folder / (program.stem + "." + ext) for ext in
        ("plan.json", "json", "gasm", "gmb", "model.json", "final.gasm"))
    plan.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
    package.write_bytes(run("dotnet", LIBRARY, "package", program))
    check(json.loads(package.read_bytes())["exports"] == [public], "unexpected route")
    for before, after in ((package, listing), (listing, compact), (compact, rebuilt), (rebuilt, replay)):
        run("dotnet", TOOL, profile, before, after)
    check(listing.read_bytes() == replay.read_bytes(), "noncanonical listing")
    check(package.read_bytes().strip() == rebuilt.read_bytes().strip(), "model changed the retained body")
    check(b"private " + program.stem.encode() + b".Lambda" in listing.read_bytes(), "missing private lifted body")
    numbers = [-2147483648, -1, *range(101), 143165576, 143165577, 2147483647]
    expected = {}
    for n in numbers:
        value = result(n)
        expected[str(n)] = (None, "Overflow") if value > 2147483647 else (str(value), None)
    batch = "".join(json.dumps(dict(entry=public, args=[n], id=n)) + "\n" for n in expected)
    for options in (["--checked"], []):
        rows = [json.loads(line) for line in run("dotnet", HOST, "--serve", rebuilt, "--workers", "3",
                                                *options, data=batch.encode()).splitlines()]
        check(len(rows) == len(expected) and all(not row["calls"] and row["publication"] is None for row in rows)
              and {row["id"]: (row["value"], row["failure"]) for row in rows} == expected, program)
    print("PASS", program.name, profile, len(numbers), "requests per mode, private calls, text and compact models")
    return plan


def archives(folder, tickets):
    test = [{"input": "5", "value": "5"}]
    unused = source(folder, "Unused", """
namespace Unused;
public int main(int n){var latent=()=>1/(n-n); return n;}
""", test)
    plain = source(folder, "Plain", "namespace Plain; public int main(int n){return n;}", test)
    base = run("dotnet", LIBRARY, "project-plan", plain)
    check(base == run("dotnet", LIBRARY, "project-plan", unused) ==
          run("dotnet", LIBRARY, "project-plan", "--rebuild-original", plain), "unused closure changed plan")
    console = source(folder, "Counter", """
namespace Counter;
import Give.Console;
public int main(int n){
    var emit=(int i)=>{Console.WriteLine($"item {i}");return i;};
    var count=0;
    for (var i=0;i<n;i++){
        if(i==2){break;}
        var seen=emit(i);
        count=count+1;
    }
    if(count==0){return 1;}
    return 0;
}
""", [{"input": "0", "stdout": "", "exit": 1}, {"input": "3", "stdout": "item 0\nitem 1\n", "exit": 0}])
    foreign = source(folder, "Wrong", """
namespace Wrong;
import Give.Console;
int Helper(int n){var write=()=>{Console.WriteLine("no");return n;};return write();}
public int main(int n){return Helper(n);}
""")
    run("dotnet", LIBRARY, "project-plan", foreign, reject="GV4003")
    foreign.write_text(foreign.read_text().replace("return Helper(n);", "return n;"))
    run("dotnet", LIBRARY, "project-plan", foreign, reject="GV2023")
    spec = importlib.util.spec_from_file_location("preview", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    for program in (tickets, unused, console, plain):
        dest = folder / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, dest)
        run(sys.executable, PREVIEW, "verify", dest)
        with ZipFile(dest) as archive:
            schema = json.loads(archive.read("bundle.json"))["schema"]
            check(schema == ("give.bundle.v1" if program == plain else "give.bundle.v8"), (schema, program))
            plan = archive.read("plan.json")
            sources = {name: archive.read(name) for name in archive.namelist() if name not in ("bundle.json", "plan.json")}
        # Rebuild valid hashes under a source contract that does not match this program.
        for tag in (["give.bundle.v8"] if program == plain else ["give.bundle.v6", "give.bundle.v7"]):
            forged = folder / (program.name + tag + ".zip")
            forged.write_bytes(tools.bundle(program.name, sources, plan, tag))
            run(sys.executable, PREVIEW, "verify", forged, reject="give verify failed")
    for flag in ("--legacy-text", "--rebuild-original"):
        old = folder / "old.zip"
        run(sys.executable, PREVIEW, "bundle", flag, tickets, old, reject="give bundle failed")
        check(not old.exists(), "published legacy bundle")
    print("PASS lambda bundle replay, dormant identity, ordered output, helper rejected, seven forged markers")


def suite(folder):
    tickets = ROOT / "examples/learn/Tickets.gv"
    find = source(folder, "Find", """
namespace Find;
public int main(int n){
    var search=(int limit)=>{
        var total=0;
        for(var i=0;i<limit;i++){
            for(var j=0;j<i;j++){
                if (j==1) {return total;}
                total=total+1;
            }
        }
        return total;
    };
    return search(n)+1;
}
""")
    pick = source(folder, "Pick", """
namespace Pick;
record Pair {int first;int unused;}
public int main(int n){
    var p=Pair(n,1/0);
    var get=()=>p.first;
    return get();
}
""")
    plans = [
        models(folder, tickets, "numeric", lambda n: max(0, 12*n if n <= 2 else 15*n-6)),
        models(folder, find, "blocks", lambda n: max(1, min(n, 3))),
        models(folder, pick, "owned", lambda n: n)
    ]
    print(run("node", HERE / "lambdas.cjs", *plans).decode(), end="")
    archives(folder, tickets)


if __name__ == "__main__":
    with TemporaryDirectory() as temporary:
        suite(Path(temporary))
