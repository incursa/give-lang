# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build an isolated loopback service for one linked Give integer program."""
import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
COMPILER = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"


def compile_step(*args):
    run = subprocess.run(["dotnet", COMPILER, *args], stdin=subprocess.DEVNULL, stdout=subprocess.PIPE)
    if run.returncode:
        raise SystemExit(run.returncode)
    return run.stdout


def publish(binding, caller, destination):
    # Verify the module, call signature and full link before staging a deployment.
    plan = compile_step("http-plan", *binding, caller)
    # Keep the user's destination out of MSBuild properties and item lists.
    # Only the final file copy and rename need its filesystem.
    with TemporaryDirectory(prefix="give-http-") as temp:
        work = Path(temp)
        saved, kernel, stage = work / "plan.json", work / "kernel", work / "app"
        saved.write_bytes(plan)
        # The existing host promises a joint numeric manifest. Stage both
        # images privately and distribute only the declared CIL deployment.
        compile_step("compile-plan", "--target", "cil,wasm", saved, kernel)
        api = json.loads((kernel / "api.json").read_bytes())
        if not (api.get("schema") == "give.numeric.v1" and api.get("input") == "int"
                and api.get("leaves") == ["int"] and api.get("output") == "int"
                and api.get("planSha256") == sha256(plan).hexdigest()):
            raise ValueError("Give HTTP requires a checked numeric int main(int) plan.")
        options = []
        if source := os.environ.get("GIVE_NUGET_SOURCE"):
            options.extend(["--source", source])
        build = subprocess.run([
            "dotnet", "publish", HERE / "Web.csproj", "-c", "Release", "-m:1", "-nr:false",
            "--artifacts-path", work / "obj", "-o", stage, "--no-self-contained",
            "-p:UseAppHost=false", "-p:NuGetAudit=false", "-p:DebugType=None",
            "-p:IsTransformWebConfigDisabled=true", "-p:KernelDir=" + str(kernel), *options],
            stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        if build.returncode:
            sys.stderr.buffer.write(build.stdout)
            raise SystemExit(build.returncode)
        if sha256((stage / "GiveNumeric.dll").read_bytes()).hexdigest() != api["assemblySha256"]:
            raise ValueError("Published Give code differs from the selected program.")
        destination.parent.mkdir(parents=True, exist_ok=True)
        with TemporaryDirectory(prefix=".give-http-", dir=destination.parent) as near:
            package = Path(near) / "app"
            package.mkdir()
            for name in ("GiveHttp.dll", "GiveHttp.deps.json", "GiveHttp.runtimeconfig.json", "GiveNumeric.dll"):
                shutil.copyfile(stage / name, package / name)
            shutil.copyfile(kernel / "api.json", package / "api.json")
            if destination.exists() or destination.is_symlink():
                raise ValueError("Choose a new destination.")
            package.rename(destination)
    print("Published Give HTTP", destination)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    library = parser.add_mutually_exclusive_group(required=True)
    library.add_argument("--source", metavar="LIBRARY.gv")
    library.add_argument("--module", nargs=2, metavar=("FILE", "SHA256"))
    parser.add_argument("caller", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    out = args.destination.absolute()
    if out.exists() or out.is_symlink():
        parser.error("Choose a new destination.")
    binding = ["--module", *args.module] if args.module else ["--source", args.source]
    try:
        publish(binding, args.caller, out)
    except (OSError, ValueError) as error:
        parser.exit(1, f"Cannot publish Give HTTP: {error}\n")


if __name__ == "__main__":
    main()
