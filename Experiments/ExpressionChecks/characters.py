# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Unicode scalar iteration and ordinal equality across authoring, transport and execution."""
import importlib.util
import json
import sys
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import HERE, LIBRARY, PREVIEW, TOOL, check, run, source
from primitives import HOST, call, rejected


def direct(folder):
    listing = HERE.parent / "ModelLanguage/examples/Letters.gasm"
    # Assemble the model without a source compiler or serializer. The compact
    # table numbers the text iterator after the primitive operations.
    raw = (b"GML\0\x0b\0\x01\riteration.int\0\0\0\x03"
           b"\x0fLetters.Advance\0" + bytes([2,0,13,14,7,0,13,66,18,2,2,2,3,16,0,1,4,
           128,0,2,1,1,9,133,0,2,1,6,1,1,9,1,0,3,5,1,7,82,14,2,4,8,9,0]) +
           b"\rLetters.Count\x01" + bytes([1,3,0,2,0,0,0,94,0]) + b"\x0fLetters.Advance" +
           bytes([0,2,1,2,3,0]) + b"\rLetters.Equal\x01" + bytes([2,3,3,2,1,18,2,2,1,2,3,0]))
    compact, package, saved = (folder / ("Direct." + ext) for ext in ("gmb","json","gasm"))
    for a,b in ((listing,compact),(compact,package),(package,saved)):
        run("dotnet", TOOL, "characters", a, b)
    check(raw == compact.read_bytes() and listing.read_bytes() == saved.read_bytes(), "independent character model")
    values = ["", "a", "A🎸!x", "é", "e\u0301", "!\0", "🎸", "A\0🎸", "\U0010ffff"]
    rows = [("Letters.Count",[s],str(len(s.split("!")[0])),None) for s in values]
    rows += [("Letters.Equal",[a,b],a == b,None) for a in values for b in values]
    call(package, rows)
    bad, out = folder / "bad.gmb", folder / "rejected.json"
    for data in (raw.replace(b"GML\0\x0b", b"GML\0\x0a"), raw.replace(b"\x5e\0\x0f", b"\x51\0\x0f"),
                 raw.replace(b"\x02\x00\x0d\x0e",b"\x02\x00\x00\x0e"), raw[:-1], raw + b"\0"):
        check(raw != data, "missing corruption")
        bad.write_bytes(data)
        rejected("dotnet", TOOL, "characters", bad, out)
    bad.write_bytes(raw.replace(b"GML\0\x0b",b"GML\0\x0a"))
    rejected("dotnet", TOOL, "primitives", bad, out)
    rejected("dotnet", TOOL, "primitives", package, out)
    for left,right in (("iterate.text","iterate.bytes"),("iterate.text","iterate.count"),
                       ("%2: char","%2: i32"),("same(%1, %2)","less(%1, %2)")):
        data = listing.read_text().replace(left,right)
        check(data != listing.read_text(), "missing listing mutation")
        saved.write_text(data)
        rejected("dotnet", TOOL, "characters", saved, out)
    check(not out.exists(), "invalid model left output")
    print("PASS handwritten characters model, exact binary and text, 90 results per mode, malformed and retired tags")


def programs(folder):
    paths = []
    for name,body in [
        ("Walk","var n=0; foreach(var c in s){if(c=='!'){break;} n=n+(int)c;}return n;"),
        ("Nested","var n=0; foreach(var c in s){if(c=='!'){return n;} for(var i=0;i<2;i++){n=n+(int)c;}}return n;"),
        ("Equal",'return s == "é";')
    ]:
        result = "bool" if name == "Equal" else "int"
        src = source(folder,name,f"namespace Demo; public {result} main(string s){{{body}}}")
        values = ["", "a", "A🎸!x", "é", "e\u0301", "!\0", "🎸", "A\0🎸", "\U0010ffff"]
        rows = [("Demo.main",[s],s == "é" if result == "bool" else
                 str(sum(map(ord,s.split("!")[0]))*(2 if name == "Nested" else 1)),None) for s in values]
        for scalar in (True, False):
            path = folder / (name + (".scalar.json" if scalar else ".entry.json"))
            path.write_bytes(run("dotnet",LIBRARY,"project-plan" if scalar else "package",src))
            high,low = ("give.scalar.v14","give.scalar.v13") if scalar else ("give.entries.v11","give.entries.v10")
            check(json.loads(path.read_bytes())["schema"] == high, path)
            call(path, rows, scalar)
            bad = folder / "bad.json"
            bad.write_bytes(path.read_bytes().replace(high.encode(),low.encode()))
            rejected("dotnet",HOST,"--serve",bad,*(["--scalar","Demo.main"] if scalar else []))
            if scalar:
                paths.append(path)
            else:
                dest = folder / (name + ".gmb")
                run("dotnet",TOOL,"characters",path,dest)
                rejected("dotnet",TOOL,"primitives",bad,folder / "bad-out.gmb")
        for mode in ("--legacy-text","--rebuild-original"):
            run("dotnet",LIBRARY,"project-plan",mode,src,reject="GV2077")
    print(run("node",HERE / "characters.cjs",*paths).decode(),end="")


def authoring(folder):
    spec = importlib.util.spec_from_file_location("tools",PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    for name,body in [("Count","int Test(string s){var n=0;foreach(var c in s){n=n+1;}return n;}"),
                      ("Same",'bool Test(string s){return s != "é";}')]:
        src = source(folder,name,"int main(int n){return n;}"+body,[dict(input="2",value="2")])
        archive = folder / (name + ".zip")
        run(sys.executable,PREVIEW,"bundle",src,archive)
        run(sys.executable,PREVIEW,"verify",archive)
        with ZipFile(archive) as z:
            files = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
            check(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v15", name)
            plan = z.read("plan.json")
            check(json.loads(plan)["schema"] == "give.scalar.v1", "dead source changed plan")
        bad = folder / "bad.zip"
        bad.write_bytes(tools.bundle(src.name,files,plan,"give.bundle.v14"))
        run(sys.executable,PREVIEW,"verify",bad,reject="give verify failed")
        for scoped in (False,True):
            prefix = "namespace Lib; public " if scoped else ""
            lib = source(folder,"Lib",prefix+body)
            module = folder / "module.json"
            module.write_bytes(run("dotnet",LIBRARY,"pack","Lib",lib))
            check(json.loads(module.read_bytes())["schema"] == "give.module.v7", name)
            client = source(folder,"Client",("namespace App; import Lib; public " if scoped else "") +
                            ("int" if name=="Count" else "bool") + " main(string s){return Test(s);}")
            pin = sha256(module.read_bytes()).hexdigest()
            run("dotnet",LIBRARY,"link",module,pin,client)
            module.write_bytes(module.read_bytes().replace(b"give.module.v7",b"give.module.v6"))
            run("dotnet",LIBRARY,"link",module,pin,client,reject="pin")
            run("dotnet",LIBRARY,"link",module,sha256(module.read_bytes()).hexdigest(),
                client,reject="metadata does not match")
    console = source(folder, "Emit", """namespace Emit; import Give.Console;
public int main(string text) {
    if (text == "quiet") {return 0;}
    foreach (var c in text) {
        if (c == '!') { break; }
        Console.WriteLine($"{c}");
    }
    return 1;
}""", [dict(input="quiet", stdout="", exit=0), dict(input="a🎸!x", stdout="a\n🎸\n", exit=1)])
    archive = folder / "Emit.zip"
    run(sys.executable, PREVIEW, "bundle", console, archive)
    run(sys.executable, PREVIEW, "verify", archive)
    print("PASS console loop, dormant character helpers, old executable bytes, both module forms and stale pins")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        path = Path(work)
        direct(path)
        programs(path)
        authoring(path)
