# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Contextual primitive spellings in value bindings, including old bundle controls."""
import importlib.util
import json
import sys
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import LIBRARY, PREVIEW, ROOT, check, run, source

HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"


def suite(folder):
    spec = importlib.util.spec_from_file_location("tools", PREVIEW)
    tools = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(tools)
    checks = [
        ('text main(string text){return text;}', '🎸', '🎸'),
        ('int main(int int){return int;}', '4', '4'),
        ('int main(int n){var bytes=Utf8(FormatInt(n));var view=bytes[1..];return view[0];}', '12', '50'),
        ('long main(long long){return long+1;}', '2147483648', '2147483649'),
        ('int main(int n){var bool=n>0;var lines=SplitLines("hi");return if(bool){Count(lines)}else{0};}', '1', '1'),
        ('int main(int n){var x=0;for(var text=0;text<n;text++){x=x+text;}return x;}', '5', '10'),
        ('int main(int n){var f=(int text)=>text+1;return f(n);}', '2', '3'),
        ('int main(int n){var text=(int x)=>x+1;return text(n);}', '7', '8'),
        ('int main(int n){var text=n;{text=text+1;}return text;}', '8', '9'),
        ('int main(int n){return n;} private int Unused(int text){return text;}', '9', '9'),
    ]
    for i, (body, value, expected) in enumerate(checks):
        path = source(folder, 'Example'+str(i), 'namespace Context; public '+body,
                      [dict(input=value, value=expected)])
        check(run("dotnet", LIBRARY, "project-bundle-schema", path).strip()==b"give.bundle.v12", body)
        model = folder / "package.json"
        model.write_bytes(run("dotnet", LIBRARY, "package", path))
        request = json.dumps(dict(id="case", entry="Context.main", args=[value])).encode()+b"\n"
        for mode in ([], ["--checked"]):
            row = json.loads(run("dotnet", HOST, "--serve", model, *mode, data=request))
            check(row["value"]==expected and row["failure"] is None, (body,row))
        archive = folder / f"{i}.zip"
        run(sys.executable, PREVIEW, "bundle", path, archive)
        run(sys.executable, PREVIEW, "verify", archive)
        if i == 0:
            with ZipFile(archive) as z:
                inputs = {k:z.read(k) for k in z.namelist() if k not in ("plan.json","bundle.json")}
                plan = z.read("plan.json")
            for version in (1, 6, 10, 11):
                bad = folder / f"v{version}.zip"
                bad.write_bytes(tools.bundle(path.name, inputs, plan, f"give.bundle.v{version}"))
                run(sys.executable, PREVIEW, "verify", bad, reject="give verify failed")
            for mode in ("--legacy-text","--rebuild-original"):
                run("dotnet", LIBRARY, "project-plan", mode, path, reject="MS5104")
    console=source(folder,"Log",'namespace Demo; import Give.Console; public int main(string text){Console.WriteLine(text);return 0;}',
                   [dict(input="Hi",stdout="Hi\n",exit=0)])
    run(sys.executable, PREVIEW, "bundle", console, folder / "console.zip")
    run(sys.executable, PREVIEW, "verify", folder / "console.zip")
    lib=source(folder, "Ids","namespace Ids; public int Size(string text){return Length(text);}")
    client=source(folder, "Client","namespace Demo; import Ids; public int main(string text){return Size(text);}")
    module=folder/"ids.json"
    module.write_bytes(run("dotnet",LIBRARY,"pack","Ids",lib))
    pin=sha256(module.read_bytes()).hexdigest()
    run("dotnet",LIBRARY,"link",module,pin,client)
    run("dotnet",LIBRARY,"package","--module",module,pin,client)
    for name in ("true","false","Length","main"):
        bad=source(folder,"Bad",f"int main(int {name}){{return 1;}}")
        run("dotnet",LIBRARY,"project-check",bad,reject="MS5104")
    for code in ('int main(int text){var text=42;return text;}',
                 'int main(int text){var f=(int text)=>text;return f(1);}'):
        run("dotnet",LIBRARY,"project-check",source(folder,"Bad",code),reject="MS5104")
    prior=source(folder,"Prior","int main(int input){return input;}")
    check(run("dotnet", LIBRARY,"project-bundle-schema",prior).strip()==b"give.bundle.v1","prior schema")
    print("PASS contextual variables, console, pinned module, both service modes, conflicts and old bundle checks")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        suite(Path(work))
