# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run python3 -IB Experiments/LanguageChecks/linked_build.py after building Library and RecordRunner."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2] / "Experiments"
# Deliberately align the operator expression and Square(50000) in two Exercise.gv files.
HELPER = """namespace MathTools;
//  📐XY
public int Square(int n)
{
                      return n     *     n;
}
"""
SCALAR = """public int main(int input) {
    return Baseline + Square(input);
}
"""
CONSOLE = """public serial int main() {
    Console.Write("Number? ");
    int input = ParseInt(Console.ReadLine());
    Console.WriteLine("Total: " + (Baseline + Square(input)));
    return 0;
}
"""
CHOICE = """private int Select(bool large) {
    if (large) { return Square(50000); }
    return Square(5);
}
"""


def save(folder, text):
    folder.mkdir(exist_ok=True)
    path = folder / "Exercise.gv"
    path.write_bytes(text.replace("\n", "\r\n").encode())
    # Distinct manifest bytes also catch swapped identities.
    manifest(path).write_text(json.dumps({"schema": "give.project.v3", "source": path.name},
                                         indent=2 if folder.name == "helper" else None))
    return path


def manifest(path):
    return path.with_suffix(".gv.json")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def site(path, word, document=0):
    before, match, _ = path.read_bytes().decode().partition(word)
    assert match, word
    start = len(before.encode("utf-16-le")) // 2
    line = before.count("\n") + 1
    column = len(before.split("\n")[-1].encode("utf-16-le")) // 2 + 1
    length = len(word.encode("utf-16-le")) // 2
    return dict(document=document, start=start, length=length, line=line, column=column,
                endLine=line, endColumn=column + length)


def invoke(tool, *args, stale=False, execute=False):
    with tempfile.TemporaryFile() as stream:
        stream.write(b"4\n")
        stream.seek(0)
        result = subprocess.run(["dotnet", tool, *args], stdin=stream, capture_output=True, timeout=30)
        if not execute:
            assert stream.tell() == 0, ("compiler consumed stdin", args)
    if stale:
        assert result.returncode and not result.stdout and b"MS5299" in result.stderr, result
    else:
        assert result.returncode == 0 and not result.stderr, result
    return result.stdout


def verify(trace, caller, helper, expr, op, argument):
    init = site(caller, expr)
    calc = site(helper, f"n     {op}     n", 1)
    if expr == "Square(50000)":
        assert calc == dict(init, document=1) and init["start"] == 90
    fault = op == "*" and argument == 50000
    value = "Overflow" if fault else str(argument * argument if op == "*" else 2 * argument)
    assert trace["schema"] == "give.linked-build.v1" and trace["stage"] == "compiler"
    assert trace["sources"] == [digest(caller), digest(helper)]
    assert trace["sourceSha256"] == digest(caller) and trace["manifestSha256"] == digest(manifest(caller))
    assert trace["success"] is (not fault) and trace["truncated"] is False, trace
    events = trace["events"]
    assert all(e["initializerSite"] == init and e["initializer"] == "Baseline" for e in events)
    step, = [e for e in events if e["function"] == "Square"]
    assert step["site"] == calc and step["operation"] == ("Mul" if op == "*" else "Add"), step
    assert step["operands"] == f"{argument}, {argument}" and step["value"] == value
    assert step["phase"] == ("fault" if fault else "value")
    last = events[-1]
    assert last["site"] == init
    if fault:
        assert trace["diagnostic"] == dict(code="GV2015", line=init["line"], column=init["column"], site=init)
        assert (last["operation"], last["value"]) == ("Diagnostic", "GV2015")
        assert events[-2] == step and not any(e["operation"] == "Freeze" for e in events)
    else:
        assert trace["diagnostic"] is None and all(e["phase"] == "value" for e in events)
        assert (last["operation"], last["value"]) == ("Freeze", value)
    if expr == "Select(false)":
        # Neither the skipped call nor its argument may appear as an evaluation.
        skipped = [site(caller, word) for word in ("Square(50000)", "50000")]
        assert all(e["site"] not in skipped and e["value"] != "50000" for e in events)
        call, = [e for e in events if e["operation"] == "call.MathTools.Square"]
        assert call["site"] == site(caller, "Square(5)")


def test(folder, library, runner):
    def build(*args, stale=False):
        return invoke(library, "project-build-trace", *args, stale=stale)

    helper = folder / "helper" / "Exercise.gv"

    def pack(version, text):
        save(helper.parent, text)
        module = folder / (version + ".json")
        module.write_bytes(invoke(library, "pack", "MathTools", helper))
        return module, digest(module)

    def record(caller, module, pin, expr, op, argument):
        direct = json.loads(build("--source", helper, caller))
        raw = build("--module", module, pin, caller)
        assert direct["librarySha256"] == digest(helper) and direct["moduleSha256"] is None
        assert direct["libraryManifestSha256"] == digest(manifest(helper))
        assert json.loads(raw) == dict(direct, librarySha256=None, libraryManifestSha256=None, moduleSha256=pin)
        verify(direct, caller, helper, expr, op, argument)
        return raw

    for mode, main in (("scalar", SCALAR), ("console", CONSOLE)):
        header = "import Give.Console;" if mode == "console" else "// pure computation."

        def client(expr):
            text = f"namespace Learn;\nimport MathTools;\n{header}\n\nprivate const int Baseline = {expr};\n\n"
            return save(folder / mode, text + main + (CHOICE if expr.startswith("Select") else ""))

        original, old_pin = pack("original", HELPER)
        for expr, argument in (("Square(5)", 5), ("Select(false)", 5), ("Select(true)", 50000)):
            record(client(expr), original, old_pin, expr, "*", argument)

        bad = "Square(50000)"
        caller = client(bad)
        previous, previous_pin = original, old_pin
        failure = record(caller, original, old_pin, bad, "*", 50000)
        for version, op in (("comment", "*"), ("operator", "+")):
            module, pin = pack(version, HELPER.replace("XY", "AB").replace("*", op))
            assert pin != previous_pin
            build("--module", module, previous_pin, caller, stale=True)
            build("--module", previous, pin, caller, stale=True)
            current = record(caller, module, pin, bad, op, 50000)
            if version == "comment":
                assert json.loads(current)["events"] == json.loads(failure)["events"]
            previous, previous_pin = module, pin
        # The original pin still records the fault even after the edited source succeeds.
        assert build("--module", original, old_pin, caller) == failure

        # Only this separate, successful build and explicit run should consume the 4.
        caller = client("Square(5)")
        plan = folder / (mode + ".plan.json")
        command = ["console-plan", "--module"] if mode == "console" else ["link"]
        plan.write_bytes(invoke(library, *command, original, old_pin, caller))
        output = invoke(runner, plan, "-", execute=True)
        if mode == "console":
            assert output == b"Number? Total: 41\n", output
        else:
            assert json.loads(output) == "41", output
        print(f"{mode}: linked build source/pin, selected/skipped, edits, stale pins and explicit run passed")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path, default=ROOT / "Library/bin/Release/net10.0/Monad.Library.dll")
    parser.add_argument("--runner", type=Path, default=ROOT / "RecordRunner/bin/Release/net10.0/RecordRunner.dll")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="give-linked-build-") as directory:
        test(Path(directory), args.library, args.runner)
