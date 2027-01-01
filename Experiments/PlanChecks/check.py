# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the standalone plan wire format and terminal host across CLI boundaries."""

from copy import deepcopy
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
ARGS = {
    "Meet": ["What is your name?", "Which city are you in?", "stdin", "en", " from "],
    "Pause": ["Press Enter to continue.", "stdin", "Ready."],
}


def require(condition, message):
    if not condition:
        raise AssertionError(message)


def dotnet(cwd, *args, stdin="", status=0):
    p = subprocess.run(["dotnet", *args], cwd=cwd, input=stdin.encode(), capture_output=True, timeout=120)
    require(p.returncode == status,
            f"{args} returned {p.returncode}, expected {status}\n{p.stdout[-1500:]!r}\n{p.stderr[-1500:]!r}")
    return p


def extract(work):
    # Keep build products and the source deletion entirely inside our temporary copy.
    src = work / "source"
    exp = src / "Experiments"
    for folder in ["Compiler", "Experiments/Computation", "Experiments/Runtime", "Experiments/Library",
                   "Experiments/PlanRunner", "Experiments/Dialogue"]:
        shutil.copytree(ROOT / folder, src / folder, ignore=shutil.ignore_patterns("bin", "obj"))
    for file in ["Contracts.cs", "Format.cs", "Frontend.cs", "Experiments/BuildIntegration/MonadSharp.targets"]:
        (src / file).parent.mkdir(exist_ok=True)
        shutil.copyfile(ROOT / file, src / file)

    # Dialogue's normal entry point runs Meet. Expose its existing Terminal.Pause
    # with a second test-only entry point using the same project and rules.
    shutil.copytree(exp / "Dialogue", exp / "Pause")
    (exp / "Pause/Program.cs").write_text("""
try { return await new Dialogue.Terminal(Console.In, Console.Out).Pause(default) == 1 ? 0 : 1; }
catch (EndOfStreamException) { return 2; }
""", encoding="utf-8")

    release = Path("bin/Release/net10.0")
    for project, dest in [("Dialogue", "Meet"), ("Pause", "Pause"), ("PlanRunner", "runner")]:
        dotnet(exp, "build", project, "-c", "Release", "-m:1")
        shutil.copytree(exp / project / release, work / dest)
    cli = exp / "Library" / release / "Monad.Library.dll"
    wire = dotnet(exp, cli, "plan", "Dialogue/Rules/Dialogue.msproj.json").stdout
    shutil.rmtree(src)
    runner = work / "runner"
    require(not list(work.rglob("*.msf")) and not list(work.rglob("*.msproj.json")), "Source still present")
    require({p.name for p in runner.glob("*.dll")} == {"PlanRunner.dll", "Monad.Computation.dll"},
            "Unexpected dependencies in the portable reference host")
    (runner / "dialogue.json").write_bytes(wire)
    authored = dotnet(runner, "PlanRunner.dll", "author").stdout
    (runner / "pause.json").write_bytes(authored)
    document = json.loads(wire)
    require(document["schema"] == "monad.computation.v1" and
            [x["name"] for x in document["exports"]] == ["Meet", "Pause"], "Unexpected Dialogue exports")
    require(json.loads(authored) == {"schema": document["schema"], "exports": document["exports"][1:]},
            "The independently authored Pause differs from the compiler plan")
    return runner, document


def compare(runner, name, stdin, expected, status=0):
    reference = runner.parent / name
    cil = dotnet(reference, "Dialogue.dll", stdin=stdin, status=status)
    require(cil.stdout.decode().replace("\r\n", "\n") == expected, f"Unexpected {name} transcript {cil.stdout!r}")
    for file in (["dialogue.json", "pause.json"] if name == "Pause" else ["dialogue.json"]):
        run = dotnet(runner, "PlanRunner.dll", "run", file, name, *ARGS[name], stdin=stdin, status=status)
        require(run.stdout == cil.stdout, f"{name} {file} transcript mismatch: {run.stdout!r} vs {cil.stdout!r}")
        kind = "text" if name == "Meet" else "int"
        message = "Input ended." if status == 2 else f"Returned {kind}."
        require(run.stderr.decode().strip() == message, f"{name} {file} unexpected diagnostic {run.stderr!r}")


def reject_drift(runner, document):
    # The last three mutations preserve structural evidence. Host validation
    # must find the mismatch even though an earlier prompt could already run.
    for name, path, value, error in [
        ("Pause", ("roots",), [7], "Inconsistent roots"),
        ("Pause", ("steps", 5, "previous"), 4, "Inconsistent roots"),
        ("Pause", ("steps", 5, "activity", "inputs"), [4], "Unsupported contract"),
        ("Pause", ("steps", 5, "activity", "name"), "host.Unknown", "Unsupported contract"),
        ("Meet", ("steps", 9, "activity", "effect"), "pure", "Unsupported contract"),
    ]:
        edited = deepcopy(document)
        target = next(e["plan"] for e in edited["exports"] if e["name"] == name)
        for key in path[:-1]:
            target = target[key]
        target[path[-1]] = value
        (runner / "edited.json").write_text(json.dumps(edited), encoding="utf-8")
        p = dotnet(runner, "PlanRunner.dll", "run", "edited.json", name, *ARGS[name],
                   stdin="Ada\nBath\n", status=1)
        require(not p.stdout and error in p.stderr.decode(),
                f"{name} {path} escaped preflight: stdout={p.stdout!r}, stderr={p.stderr!r}")


def main():
    with tempfile.TemporaryDirectory(prefix="plans with spaces ", dir=HERE) as folder:
        runner, document = extract(Path(folder))
        name, city = ARGS["Meet"][:2]
        both = f"{name}\n{city}\n"
        compare(runner, "Meet", "Zoë\r\n東京\r\n", both + "Hello, Zoë from 東京\n")
        compare(runner, "Meet", "\n\n", both + "Hello,  from \n")
        compare(runner, "Meet", "", name + "\n", 2)
        compare(runner, "Meet", "Ada\n", both, 2)
        compare(runner, "Pause", "ignored\n", "Press Enter to continue.\nReady.\n")
        compare(runner, "Pause", "", "Press Enter to continue.\n", 2)
        reject_drift(runner, document)
    print("PASS authored Pause equals compiled Pause, 8 source-free runs vs C# Dialogue, 5 preflight rejections")


if __name__ == "__main__":
    main()
