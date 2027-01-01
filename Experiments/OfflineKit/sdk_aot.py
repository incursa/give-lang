# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Publish the same CIL selected by the developer, using the installed SDK."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HOST = Path(__file__).resolve().parents[1] / "NumericHost"
sys.path.insert(0, str(HOST))
from link_aot import manifest, publish, require_file, standalone, verify_image


def link_input(image, plan):
    api = manifest(image, "aot", plan)
    if api.get("program") == "console" and api.get("input", "") in (None, "int", "text") and api.get("output") == "int":
        file = "GiveConsole.dll"
        require_file(image / "Monad.Runtime.dll", "aot")
    elif api.get("program") == "numeric" and api.get("input") == api.get("output") == "int":
        file = "GiveNumeric.dll"
    else:
        raise SystemExit("Target 'aot' requires a closed Console main or a numeric int main(int).")
    if (api.get("schema") != "give.compilation.v1" or api.get("target") != "cil" or
            api.get("file") != file or api.get("cilSha256") != api.get("imageSha256")):
        raise SystemExit(f"Target 'aot' requires a matching CIL manifest for {file}.")
    verify_image(image / file, api.get("cilSha256"), "aot")
    return api


def main(tool, action, *args):
    if action not in ("compile", "compile-plan") or len(args) < 2 or (action == "compile-plan" and len(args) != 2):
        raise SystemExit("Use give compile or compile-plan with --target aot, an input and a new directory.")
    target = Path(args[-1]).absolute()
    if target.exists() or target.is_symlink() or not target.parent.is_dir():
        raise SystemExit("Choose a new directory inside an existing folder.")
    # Keep all user file names out of MSBuild properties and generated files.
    with TemporaryDirectory(prefix=".give-compile-", dir=target.parent) as home:
        stage = Path(home) / "app"
        stage.mkdir()
        with TemporaryDirectory(prefix="give-aot-") as scratch:
            work = Path(scratch)
            image = work / "image"
            compiler = ["dotnet", tool, action, "--target", "cil", *args[:-1], image]
            attempt = subprocess.run(compiler, stdout=subprocess.DEVNULL, stderr=subprocess.PIPE)
            if attempt.returncode:
                sys.stderr.buffer.write(b"Target 'aot' requires CIL. " + attempt.stderr)
                raise SystemExit(attempt.returncode)
            if attempt.stderr:
                sys.stderr.buffer.write(attempt.stderr)
            api = link_input(image, args[0] if action == "compile-plan" else None)
            if api["program"] == "console":
                project = work / "Console.csproj"
                shutil.copyfile(Path(__file__).with_name("ConsoleAot.proj.in"), project)
                executable = "GiveConsole"
            else:
                project = HOST / "NumericHost.csproj"
                executable = "GiveApp"
                (image / "PublishedCells.g.cs").write_text('internal static class PublishedCells { internal const string Unsigned = "00"; }\n')
            options = []
            if version := os.environ.get("GIVE_RUNTIME_VERSION"):
                options.append("-p:RuntimeFrameworkVersion=" + version)
            if feed := os.environ.get("GIVE_NUGET_SOURCE"):
                options.extend(["--source", feed])
            publish(["dotnet", "publish", project, "-c", "Release", "-m:1", "-nr:false",
                     "--artifacts-path", work / "obj", "-o", work / "out", "-p:KernelDir=" + str(image),
                     "-p:PublishAot=true", "-p:NuGetAudit=false", "-p:IlcSingleThreaded=true",
                     "-p:NativeDebugSymbols=false", "--use-current-runtime", "--self-contained", "true", *options], True)
            suffix = ".exe" if os.name == "nt" else ""
            name = "GiveApp" + suffix
            artifact = stage / name
            shutil.copy2(standalone(work / "out", executable), artifact)
            api.update(target="aot", file=name, imageSha256=hashlib.sha256(artifact.read_bytes()).hexdigest())
            (stage / "api.json").write_text(json.dumps(api, separators=(",", ":")))
        stage.rename(target)
    print("Built aot in", target)


if __name__ == "__main__":
    try:
        main(*sys.argv[1:])
    except (OSError, subprocess.CalledProcessError) as exc:
        raise SystemExit(str(exc)) from None
