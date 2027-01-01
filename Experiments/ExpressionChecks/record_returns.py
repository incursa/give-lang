# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check newer source capabilities separately from the existing block execution format."""
from hashlib import sha256
from importlib.util import module_from_spec, spec_from_file_location
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

from indexing import LIBRARY, PREVIEW, check, run, source


def suite(folder):
    spec = spec_from_file_location("tools", PREVIEW)
    tools = module_from_spec(spec)
    spec.loader.exec_module(tools)
    # The helper is deliberately unused by main. Old compilers must still be
    # able to bind every declaration in a bundle or source module they accept.
    earlier = "record Pair{int x;int y;}Pair Pick(int n){return Pair(n,1/0);}"
    newer = earlier.replace("return Pair(n,1/0);",
                            "for(var i=0;i<n;i++){return Pair(i,1/0);}return Pair(n,4);")
    for name, version, text in [("Early", 14, newer), ("Plain", 1, earlier),
                                ("Word", 13, earlier.replace("int y", "uint y").replace("1/0", "2U"))]:
        path = source(folder, name, "int main(int n){return n;}" + text, [dict(input="2", value="2")])
        check(run("dotnet", LIBRARY, "project-bundle-schema", path).strip() ==
              f"give.bundle.v{version}".encode(), name)
        archive = folder / (name + ".zip")
        run(sys.executable, PREVIEW, "bundle", path, archive)
        run(sys.executable, PREVIEW, "verify", archive)
        if version == 14:
            with ZipFile(archive) as z:
                files = {k: z.read(k) for k in z.namelist() if k not in ("plan.json", "bundle.json")}
                plan = z.read("plan.json")
            forged = folder / "downgrade.zip"
            forged.write_bytes(tools.bundle(path.name, files, plan, "give.bundle.v13"))
            run(sys.executable, PREVIEW, "verify", forged, reject="give verify failed")
            for mode in ("--legacy-text", "--rebuild-original"):
                run("dotnet", LIBRARY, "project-plan", mode, path, reject="GV2044")
        for scoped in (False, True):
            module_text = text
            if scoped:
                module_text = "namespace Lib; public " + text.replace("}Pair Pick", "}public Pair Pick")
            lib = source(folder, name + "Lib", module_text)
            client = source(folder, "Client", ("namespace App; import Lib; public " if scoped else "") +
                            "int main(int n){return Pick(n).x;}")
            module = folder / "module.json"
            module.write_bytes(run("dotnet", LIBRARY, "pack", "Lib", lib))
            expected = 6 if version == 14 else 5 if version == 13 else 4 if scoped else 1
            check(json.loads(module.read_bytes())["schema"] == f"give.module.v{expected}", module_text)
            run("dotnet", LIBRARY, "link", module, sha256(module.read_bytes()).hexdigest(), client)
            if expected == 6:
                module.write_bytes(module.read_bytes().replace(b"give.module.v6", b"give.module.v5"))
                run("dotnet", LIBRARY, "link", module, sha256(module.read_bytes()).hexdigest(),
                    client, reject="metadata does not match")
    print("PASS record returns, flat and scoped modules, source-only markers, downgrade refusals and old selectors")


if __name__ == "__main__":
    with TemporaryDirectory() as work:
        suite(Path(work))
