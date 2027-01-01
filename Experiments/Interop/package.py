# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build and run the portable C# sample in isolation before publishing its ZIP."""

import argparse
import json
import subprocess
import tempfile
import xml.etree.ElementTree as ET
from hashlib import sha256
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo

HERE = Path(__file__).resolve().parent
SCRATCH = HERE.parents[1] / "tmp"
NOTICES = {
    "LICENSE": HERE.parents[1] / "LICENSE",
    "NOTICE": HERE.parents[1] / "NOTICE",
    "Unicode-LICENSE.txt": HERE.parent / "ConsolePortable/Unicode-LICENSE.txt",
}
GUIDE = """# Shipping · MonadSharp from C#

Run from this folder with the .NET 10 SDK.

```sh
dotnet run -c Release
dotnet run -c Release -- 4 pending Oslo
dotnet run -c Release -- 10 13 Oslo Tokyo
```

The first command runs checks and prints two orders. The next commands demonstrate
retail (48) and bulk pricing (140). Try 10 pending Oslo to see an expected error.

Open Dispatch.csproj and Program.cs to see the C# side. The compiled library and
its runtime are in lib alongside XML documentation and the machine-readable API
and dependency graphs. The Shipping folder contains the original MonadSharp
source for inspection. Recompile changes in the MonadSharp research checkout
using the instructions in Experiments/Library/README.md.
"""


QUOTES_GUIDE = """# Quotes · C# and MonadSharp

Run from this folder with the .NET 10 SDK, including ASP.NET Core.

```sh
dotnet run -c Release -- demo
dotnet run -c Release -- test
```

The C# app starts its own local supplier on a temporary loopback port.
Four units cost 48 with zero requests. Ten cost 140 with one request.
Two orders share a response and cost 294 together.

Start with Program.cs and Quotes/Quotes.msf. The Fetch call appears before
the branch inside PriceJson. The branch decides whether the request happens.
Compare Pair and SerialPair in Quotes/Comparisons.msf and Checks.cs.
RateClient.cs and RateJson.cs are the C# implementations passed at each call.
Try changing the C# parser and running demo again.

The precompiled DLLs, XML documentation and api.json are in lib.
The .msf files are included for inspection. Recompile MonadSharp changes
in the research checkout using Experiments/Library/README.md.
"""


def build(folder, quotes):
    root = HERE.parent / "ClrInterop" if quotes else HERE
    assembly = "Quotes" if quotes else "Shipping"
    project = assembly + ".msproj.json"
    callers = (("Consumer.csproj", "LoopbackSupplier.cs", "RateClient.cs", "RateJson.cs")
               if quotes else ("Dispatch.csproj",))
    sources = (("Quotes.msf", "Comparisons.msf") if quotes
               else ("Quote.msf", "Rates.msf", "Manifest.msf"))
    out = folder / "lib"
    subprocess.run(["dotnet", "run", "-c", "Release", "--project", HERE.parent / "Library",
                    "--", "build", root / assembly / project, out], check=True)
    api = json.loads((out / "api.json").read_bytes())
    for key, name in [("assembly", assembly), ("runtime", "Monad.Runtime")]:
        if api[key + "Sha256"].lower() != sha256((out / (name + ".dll")).read_bytes()).hexdigest():
            raise ValueError(f"Wrong package digest for {name}")
    docs = ET.parse(out / (assembly + ".xml")).findall("./members/member")
    summaries = {m.attrib["name"].split("(")[0]: m.findtext("summary") for m in docs}
    if len(summaries) != 5 or any(not f["summary"] or
            summaries.get(f"M:Acme.{assembly}." + f["name"]) != f["summary"] for f in api["exports"]):
        raise ValueError("Documentation and API disagree")
    files = {name: (root / "Consumer" / name).read_bytes()
             for name in ("Checks.cs", "Program.cs", *callers)}
    for name in (assembly + ".dll", assembly + ".xml", "Monad.Runtime.dll", "api.json"):
        files["lib/" + name] = (out / name).read_bytes()
    for name in (project, *sources):
        files[assembly + "/" + name] = (root / assembly / name).read_bytes()
    guide = QUOTES_GUIDE if quotes else GUIDE
    files["README.md"] = (guide + "\nKeep `LICENSE`, `NOTICE` and `Unicode-LICENSE.txt` with `lib/Monad.Runtime.dll`.\n").encode()
    files.update({name: source.read_bytes() for name, source in NOTICES.items()})
    archive = folder / (assembly + ".zip")
    with ZipFile(archive, "w") as package:
        for name, data in sorted(files.items()):
            package.writestr(ZipInfo(name), data, compress_type=ZIP_DEFLATED)
    sample = folder / "standalone sample"
    with ZipFile(archive) as package:
        for name, source in NOTICES.items():
            if package.namelist().count(name) != 1 or package.read(name) != source.read_bytes():
                raise ValueError(f"Missing or incorrect {assembly} notice: {name}")
        package.extractall(sample)
    subprocess.run(["dotnet", "run", "-c", "Release"], cwd=sample, check=True)
    output = SCRATCH / archive.name
    archive.replace(output)
    print(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--quotes", action="store_true", help="Package the two-way HTTP and JSON example")
    args = parser.parse_args()
    SCRATCH.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=SCRATCH) as folder:
        build(Path(folder), args.quotes)
