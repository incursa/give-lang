# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build and check the optional, framework-dependent tools for saved Give Run and Replay."""
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

EDITOR = Path(__file__).resolve().parent
ROOT = EDITOR.parents[1]
CLIENT = EDITOR / "client"
# Checked against the project references and linked sources in tests/run_tools.py.
PROJECTS = ["Compiler", "Experiments/Editor/HttpDebug", "Experiments/LocalRequests", "Experiments/Fulfillment/Host", "Experiments/Computation", "Experiments/Library", "Experiments/MapExecution",
            "Experiments/RecordBcl", "Experiments/RecordRunner", "Experiments/Runtime"]
LINKED = ["Experiments/Web/Loopback.cs", "Experiments/Library/ReplayFiles.cs",
          "Experiments/Library/ComponentValues.cs", "Experiments/Library/ComponentCases.cs",
          "Experiments/Editor/client/localRequests.json", "Contracts.cs", "Format.cs", "Frontend.cs",
          "Experiments/ConsolePortable/unicode17.json", "Experiments/ConsolePortable/Unicode-LICENSE.txt"]
TOOLS = {"GiveHttpDebug.dll", "GiveHttpDebug.deps.json", "GiveHttpDebug.runtimeconfig.json",
         "GiveLocalRequests.dll", "GiveLocalRequests.deps.json", "GiveLocalRequests.runtimeconfig.json",
         "FulfillmentHost.dll", "Unicode-LICENSE.txt", "Monad.Compiler.dll", "Monad.Computation.dll", "Monad.MapExecution.dll", "Monad.Runtime.dll",
         "RecordBcl.dll", "RecordRunner.dll", "RecordRunner.deps.json", "RecordRunner.runtimeconfig.json",
         "Monad.Library.dll", "Monad.Library.deps.json", "Monad.Library.runtimeconfig.json", "give.cpu.json"}
STAMP = "give-tools.json"


def read(file, limit):
    if file.resolve(strict=True) != file or not file.is_file() or file.stat().st_size > limit:
        raise ValueError(f"Expected an ordinary local file: {file}")
    return file.read_bytes()


def digest(root, files):
    entries = []
    for name in sorted(files):
        data = read(root / name, 16 << 20)
        entries.append((name, hashlib.sha256(data).hexdigest()))
    return hashlib.sha256(json.dumps(entries, separators=(",", ":")).encode()).hexdigest()


def inputs():
    files = [*LINKED, "give", "Experiments/Editor/run_tools.py"]
    for parent in (ROOT, ROOT / "Experiments"):
        for file in parent.iterdir():
            if file.suffix.lower() in {".props", ".targets", ".rsp"} or file.name.lower() in {
                    "nuget.config", "global.json", ".editorconfig", ".globalconfig"}:
                files.append(file.relative_to(ROOT).as_posix())

    def fail(error):
        raise error

    for folder in PROJECTS:
        project = ROOT / folder
        if project.resolve(strict=True) != project or not project.is_dir():
            raise ValueError("Expected a local Give project")
        for path, dirs, names in os.walk(project, onerror=fail):
            if Path(path) == project:
                dirs[:] = [d for d in dirs if d not in ("bin", "obj")]
            if any((Path(path) / d).is_symlink() for d in dirs):
                raise ValueError("Unexpected linked project directory")
            files.extend((Path(path) / n).relative_to(ROOT).as_posix() for n in names if n != ".DS_Store")
    return digest(ROOT, set(files))


def version(extension):
    info = json.loads(read(extension / "package.json", 1 << 20))
    if info["name"] != "monadsharp-research" or info["publisher"] != "incursa" or not info["version"]:
        raise ValueError("Expected the Give editor")
    return info["version"]


def stamp(tools, source):
    data = {"schema": "give.editor-tools.v1", "version": version(CLIENT),
            "source": source, "payload": digest(tools, TOOLS)}
    return json.dumps(data, separators=(",", ":")).encode() + b"\n"


def matches(extension):
    # No paths or commands come from the stamp. The editor supplies its own
    # installation directory after checking workspace trust and the saved pair.
    tools = extension / "server" / "tools"
    return (extension.is_absolute() and version(extension) == version(CLIENT)
            and {p.name for p in tools.iterdir()} == TOOLS | {STAMP}
            and read(tools / STAMP, 1024) == stamp(tools, inputs()))


def publish():
    before = inputs()
    tools = CLIENT / "server" / "tools"
    tools.mkdir(exist_ok=True)
    if tools.resolve() != tools or {p.name for p in tools.iterdir()} - TOOLS - {STAMP}:
        raise ValueError(f"Unexpected files in {tools}. Check the editor build directory.")
    # Fresh intermediates prevent stale build products receiving a new source
    # stamp. Publish the stamp last, only for the complete tool set.
    with tempfile.TemporaryDirectory(dir=tools.parent) as tmp:
        out = Path(tmp) / "out"
        for project in ("Library", "RecordRunner", "LocalRequests", "Editor/HttpDebug"):
            subprocess.run(["dotnet", "publish", ROOT / "Experiments" / project, "-c", "Release",
                            "-m:2", "-nr:false", "-v:q", "--no-self-contained", "-p:UseAppHost=false",
                            "-p:DebugType=None", "--artifacts-path", Path(tmp) / "build", "-o", out], check=True)
        files = {p.name for p in out.iterdir()}
        if files != TOOLS:
            raise ValueError(f"Unexpected Give tool set. Missing {sorted(TOOLS - files)}, extra {sorted(files - TOOLS)}.")
        if inputs() != before:
            raise ValueError("Give tool inputs changed during publication.")
        (out / STAMP).write_bytes(stamp(out, before))
        for name in [*sorted(TOOLS), STAMP]:
            (out / name).replace(tools / name)


if __name__ == "__main__":
    if sys.argv[1:] == ["publish"]:
        publish()
    elif sys.argv[1:] == ["check"]:
        try:
            sys.exit(0 if matches(Path(os.environ["GIVE_EDITOR_ROOT"])) else 1)
        except (KeyError, OSError, TypeError, ValueError, RuntimeError):
            sys.exit(1)
    else:
        sys.exit("Expected publish or check.")
