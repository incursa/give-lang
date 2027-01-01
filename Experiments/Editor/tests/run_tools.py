# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check actual tool invocations in a private checkout. No timing thresholds."""
from pathlib import Path
import json
import os
import runpy
import shutil
import subprocess
import tempfile
from xml.etree import ElementTree

EDITOR = Path(__file__).resolve().parents[1]
ROOT = EDITOR.parents[1]
SPEC = runpy.run_path(str(EDITOR / "run_tools.py"))
CLIENT = EDITOR / "client"


def check_closure():
    pending = [ROOT / "Experiments" / name for name in ("Library", "RecordRunner", "LocalRequests", "Editor/HttpDebug")]
    projects, linked = set(), set()
    while pending:
        project = pending.pop()
        if project in projects:
            continue
        projects.add(project)
        file, = project.glob("*.csproj")
        tree = ElementTree.parse(file)
        for node in tree.iter("ProjectReference"):
            pending.append((project / node.attrib["Include"]).resolve(strict=True).parent)
        for node in tree.iter():
            if node.tag in ("Compile", "None", "EmbeddedResource", "Content") and "Include" in node.attrib:
                for path in node.attrib["Include"].split(";"):
                    file = (project / path).resolve(strict=True)
                    if not file.is_relative_to(project):
                        linked.add(file)
    assert projects == {ROOT / p for p in SPEC["PROJECTS"]}, projects
    assert linked == {ROOT / p for p in SPEC["LINKED"]}, linked


def copy_checkout(root):
    for name in SPEC["PROJECTS"]:
        shutil.copytree(ROOT / name, root / name, ignore=shutil.ignore_patterns("bin", "obj"))
    for name in [*SPEC["LINKED"], "give", "Monad.csproj", "Experiments/Editor/run_tools.py",
                 "Experiments/Editor/client/package.json"]:
        target = root / name
        target.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / name, target)
    return root


def test(tmp):
    root = copy_checkout(tmp / "Given sources")
    extension = tmp / "Private extension"
    tools = extension / "server/tools"
    shutil.copytree(CLIENT / "server/tools", tools)
    shutil.copy2(CLIENT / "package.json", extension)
    marker = tmp / "commands"
    wrapper = tmp / "dotnet"
    env = dict(os.environ, PATH=str(tmp)+os.pathsep+os.environ["PATH"], DOTNET_PATH=shutil.which("dotnet"),
               GIVE_EDITOR_ROOT=str(extension), LOG=str(marker))
    wrapper.write_text("""#!/bin/sh
printf '%s\\n' "$1" >> "$LOG"
if [ "$1" = build ] && [ "$STOP" = 1 ]; then exit 19; fi
exec "$DOTNET_PATH" "$@"
""")
    wrapper.chmod(0o700)
    app = root / "Trial α.gv"
    project = root / (app.name + ".json")
    project.write_text(json.dumps({"schema": "give.project.v3", "source": app.name}))
    program = 'namespace Demo; import Give.Console; public int main(){ Console.WriteLine("Again"); return 0; }\n'
    app.write_text(program)
    compiler = str(tools / "Monad.Library.dll")
    runner = str(tools / "RecordRunner.dll")

    def invoke(command="run", stop=False, **extra):
        marker.write_text("")
        args = [root / "give", command, app]
        if command != "build-trace":
            args.append("-")
        result = subprocess.run(args, cwd=root, input=b"",
                                env=dict(env, STOP="1" if stop else "0", **extra), capture_output=True, timeout=120)
        calls = marker.read_text().splitlines()
        if stop:
            assert calls == ["build"] and result.returncode == 19 and not result.stdout, (calls, result)
            assert b"Could not build Library" in result.stderr, result
        return result, calls

    for _ in range(2):
        reply, calls = invoke()
        assert calls == [compiler, runner], calls
        assert (reply.returncode, reply.stdout, reply.stderr) == (0, b"Again\n", b""), reply
    app.write_text(program.replace("Again", "Changed").replace("return 0", "return 7"))
    reply, calls = invoke()
    assert calls == [compiler, runner] and reply.returncode == 7 and reply.stdout == b"Changed\n", reply
    app.write_text("int main(){return 42;}")
    reply, calls = invoke("trace")
    assert calls == [compiler, runner] and json.loads(reply.stdout)["events"][-1]["value"] == "42", reply
    app.write_text("const int Baseline = 5 * 5; int main(){return Baseline;}")
    reply, calls = invoke("build-trace")
    trace = json.loads(reply.stdout)
    assert calls == [compiler] and trace["stage"] == "compiler" and trace["success"], (reply, calls)
    assert any(e["operation"] == "Mul" and e["value"] == "25" for e in trace["events"])
    project.write_text("{}")
    reply, calls = invoke()
    assert calls == [compiler] and reply.returncode and not reply.stdout and reply.stderr
    project.write_text(json.dumps({"schema": "give.project.v3", "source": app.name}))
    app.write_text(program)
    invoke(stop=True, GIVE_EDITOR_ROOT="")
    # Match on bytes, even for edits that do not change size or timestamp.
    for file in [root / "Compiler/Parser.cs", root / "Frontend.cs", root / "Experiments/RecordBcl/Records.cs",
                 root / "Experiments/Runtime/Monad.Runtime.csproj", tools / "RecordRunner.dll",
                 root / "Experiments/ConsolePortable/unicode17.json", tools / "Unicode-LICENSE.txt",
                 tools / "Monad.Library.deps.json", tools / "GiveLocalRequests.dll",
                 root / "Experiments/Editor/client/localRequests.json", tools / SPEC["STAMP"]]:
        data, stat = file.read_bytes(), file.stat()
        file.write_bytes(bytes([data[0] ^ 1]) + data[1:])
        os.utime(file, ns=(stat.st_atime_ns, stat.st_mtime_ns))
        invoke(stop=True)
        file.write_bytes(data)
    for file in [root / "Compiler/Addition.cs", root / "Directory.Build.props", tools / "Unexpected.dll"]:
        file.write_text("")
        invoke(stop=True)
        file.unlink()
    original = tools / "Monad.Library.dll"
    moved = tmp / "moved.dll"
    original.rename(moved)
    invoke(stop=True)
    original.symlink_to(moved)
    invoke(stop=True)
    original.unlink()
    moved.rename(original)
    reply, calls = invoke()
    assert calls == [compiler, runner] and reply.stdout == b"Again\n"
    # Exercise an actual checkout build with a different installed version.
    info = json.loads((extension / "package.json").read_bytes())
    info["version"] = "0.14.15"
    (extension / "package.json").write_text(json.dumps(info))
    reply, calls = invoke()
    assert calls == ["build", str(root / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"),
                     "build", str(root / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll")], calls
    assert (reply.returncode, reply.stdout, reply.stderr) == (0, b"Again\n", b""), reply
    print("PASS repeated saved Run and Replay skip builds, preserve fresh plans, reject stale tools and rebuild across versions")


if __name__ == "__main__":
    check_closure()
    with tempfile.TemporaryDirectory() as folder:
        test(Path(folder).resolve())
