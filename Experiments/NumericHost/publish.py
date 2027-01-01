# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Publish a compiled scalar or array CLI, staging beside the destination for atomic installation."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory


here = Path(__file__).resolve().parent
sys.path.insert(0, str(here))
from link_aot import manifest, publish, require_file, standalone, verify_image


def numeric_api(folder, target, plan):
    api = manifest(folder, target, plan)
    if (api.get("schema") not in ("give.numeric.v1", "give.numeric.v2") or
            api.get("assembly") != "GiveNumeric" or api.get("type") != "Give.Generated.Numeric" or
            api.get("method") != "Run" or api.get("wasmExport") != "run"):
        raise SystemExit(f"Target '{target}' requires the joint Give.Generated.Numeric.Run and run manifest.")
    cells = ("int", "long", "bool")
    if api["schema"] == "give.numeric.v2":
        cells += ("sbyte", "byte", "short", "ushort", "uint", "ulong", "bit", "char")
    leaves = api.get("leaves")
    if (not isinstance(leaves, list) or len(leaves) > 64 or any(t not in cells for t in leaves)
            or api.get("output") not in cells):
        raise SystemExit(f"Target '{target}' requires up to 64 numeric input cells and one numeric result.")
    # The historical API identifies both images, even for a single deployment.
    verify_image(folder / "GiveNumeric.dll", api.get("assemblySha256"), target)
    verify_image(folder / "GiveNumeric.wasm", api.get("wasmSha256"), target)
    return api


def verify_host(folder, target, api):
    # Check the staged application as well as the compiler inputs. A stale
    # SDK output can contain the checked player or a different kernel.
    for item in folder.rglob("*"):
        name = item.name.casefold()
        if name.startswith("monad.") or name in ("program.json", "givenumeric.wasm"):
            raise SystemExit(f"Target '{target}' cannot deploy {item.name} with this numeric host.")
    if target == "aot":
        standalone(folder, "GiveApp")
        return
    verify_image(folder / "GiveNumeric.dll", api["assemblySha256"], target)
    for file in ("GiveApp.exe" if os.name == "nt" else "GiveApp", "GiveApp.dll", "GiveApp.runtimeconfig.json"):
        require_file(folder / file, target)
    try:
        libraries = json.loads((folder / "GiveApp.deps.json").read_bytes())["libraries"]
    except (OSError, ValueError, TypeError, KeyError):
        raise SystemExit("Target 'jit' requires the library list in GiveApp.deps.json.") from None
    if not isinstance(libraries, dict) or not any(key.startswith("GiveNumeric/") for key in libraries):
        raise SystemExit("Target 'jit' requires GiveNumeric in GiveApp.deps.json.")
    for library in libraries:
        if library.casefold().startswith("monad."):
            raise SystemExit(f"Target 'jit' cannot depend on {library} in GiveApp.deps.json.")


parser = argparse.ArgumentParser()
parser.add_argument("plan", type=Path)
parser.add_argument("--arrays", action="store_true")
parser.add_argument("--cpu-catalog", type=Path)
parser.add_argument("--reader-pin", help="Approve the exact frozen program and all its table bindings")
parser.add_argument("target", choices=("jit", "aot", "wasm"))
parser.add_argument("destination", type=Path)
args = parser.parse_args()
if args.arrays and (args.target == "wasm" or args.reader_pin is not None):
    parser.error("Array packages support jit and aot only, without a reader pin.")
if args.cpu_catalog is not None and not args.arrays:
    parser.error("--cpu-catalog requires an array package.")
out = args.destination.absolute()
if out.exists() or out.is_symlink():
    parser.error("Choose a new destination.")
out.parent.mkdir(parents=True, exist_ok=True)
with TemporaryDirectory(prefix=".give-", dir=out.parent) as folder:
    work = Path(folder)
    lib, stage = work / "lib", work / "app"
    compiler = here.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
    if args.arrays:
        source = ["build-arrays", args.plan, lib]
        if args.cpu_catalog is not None:
            source.extend(["--cpu-catalog", args.cpu_catalog])
    elif args.reader_pin is not None:
        source = ["build-frozen", args.plan, args.reader_pin, lib]
    else:
        # Preserve both image hashes in the published numeric contract.
        # Only the selected deployment leaves private staging.
        source = ["compile-plan", "--target", "cil,wasm", args.plan, lib]
    built = subprocess.run(["dotnet", compiler, *source])
    if built.returncode:
        raise SystemExit(built.returncode)
    if args.arrays:
        if not (lib / "GiveArrays.dll").is_file():
            parser.error("Expected a compiled array package.")
    else:
        api = numeric_api(lib, args.target, args.plan if args.reader_pin is None else None)
    if args.target == "wasm":
        stage.mkdir()
        shutil.copyfile(lib / "GiveNumeric.wasm", stage / "GiveNumeric.wasm")
        shutil.copyfile(here / "run.cjs", stage / "run.cjs")
    else:
        if args.arrays:
            project = here.parent / "ArrayHost/ArrayHost.fsproj"
        else:
            project = here / "NumericHost.csproj"
            # Carry only the decimal framing into the linked app. The generated
            # kernel still checks the declared width and validity of every cell.
            flags = "".join("1" if t == "ulong" else "0" for t in [*api["leaves"], api["output"]])
            (lib / "PublishedCells.g.cs").write_text(
                'internal static class PublishedCells { internal const string Unsigned = "' + flags + '"; }\n')
        native = args.target == "aot"
        runtime = os.environ.get("GIVE_RUNTIME_VERSION")
        options = ["--use-current-runtime", "--self-contained", str(bool(native or runtime)).lower()]
        if args.arrays:
            api = json.loads((lib / "api.json").read_bytes())
            if api.get("schema") == "give.byte-transform.v1":
                options.append("-p:DefineConstants=BYTE_TRANSFORM")
            elif api.get("scheduling"):
                options.append("-p:DefineConstants=ARRAY_RANGES")
        if runtime:
            options.append("-p:RuntimeFrameworkVersion=" + runtime)
        if feed := os.environ.get("GIVE_NUGET_SOURCE"):
            options.extend(["--source", feed])
        publish(["dotnet", "publish", project, "-c", "Release", "-m:1" if args.arrays else "-m:2",
                 "--artifacts-path", work / "obj", "-o", stage, "-p:KernelDir=" + str(lib),
                 "-p:PublishAot=" + str(native).lower(), "-p:NuGetAudit=false", *options], native)
        if not args.arrays:
            verify_host(stage, args.target, api)
    shutil.copyfile(lib / "api.json", stage / "api.json")
    stage.rename(out)
print("Published", args.target, out)
