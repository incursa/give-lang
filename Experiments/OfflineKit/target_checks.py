# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Give source and independent documents through the explicit compiler routes."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
GIVE = ROOT / "give"
TOOL = ("dotnet", HERE / "Tool/bin/Release/net10.0/give.dll")
DRIVER = ("dotnet", HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll")
PRICES = b"0\n4\n-1\n2147483647\n-2147483648\n4\n"
RESULTS = b"0,0\n0,100\n4,0\n1,0\n4,0\n0,100\n"


def require(condition, detail):
    if not condition:
        raise AssertionError(detail)


def run(*args, data=b"", fail=None, cwd=None):
    p = subprocess.run(args, cwd=cwd, input=data, capture_output=True, timeout=180)
    if fail:
        require(p.returncode in (1, 2) and not p.stdout and fail in p.stderr.decode(),
                (args, p.returncode, p.stdout[:160], p.stderr[-500:]))
    else:
        require(p.returncode == 0, (args, p.returncode, p.stderr[-700:]))
    return p.stdout


def independent():
    # No Give source or compiler output as input. Reverse the operands of
    # the comparison and the multiply to distinguish it from the starter.
    def step(number, op, inputs=(), kind="int", literal=None):
        form = {"Parameter": "argument", "Const": "constant"}.get(op, "apply")
        return dict(activity=dict(id=number, form=form, name=op, type=kind,
                    inputs=list(inputs), guards=[], after=[], effect="pure",
                    resource=None, literal=literal), previous=None)

    steps = [step(1, "Parameter", literal=0), step(2, "Const", literal=25),
             step(3, "Const", literal=0), step(4, "AtMost", [3, 1], "bool"),
             step(5, "Flag", [4]), step(6, "Mul", [2, 1]), step(7, "Require", [5, 6])]
    body = dict(name="main", plan=dict(steps=steps, result=7, roots=[7]))
    return dict(schema="give.scalar.v7", body=dict(schema="monad.computation.v1", exports=[body]))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def contents(path):
    return {item.name: digest(item) for item in path.iterdir()}


def rows(folder, command):
    result = run(*command, data=PRICES, cwd=folder)
    require(result == RESULTS, (command, result))


def numeric(work, models, programs, native):
    host = HERE.parent / "NumericHost"
    reference = work / "reference"
    reference.mkdir()
    (reference / "PublishedCells.g.cs").write_text(
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n')
    # Build one consumer of the ABI. Reuse the same consumer with both DLLs.
    app = work / "consumer"
    for index, plan in enumerate(models):
        pair = work / f"pair{index}"
        run(*TOOL, "compile-plan", "--target", "cil,wasm", plan, pair, cwd=plan.parent)
        require(set(contents(pair)) == {"GiveNumeric.dll", "GiveNumeric.wasm", "api.json"}, pair)
        api = json.loads((pair / "api.json").read_bytes())
        require(api["planSha256"] == digest(plan) and api["assemblySha256"] == digest(pair / "GiveNumeric.dll")
                and api["wasmSha256"] == digest(pair / "GiveNumeric.wasm") and api["method"] == "Run"
                and api["wasmExport"] == "run" and api["type"] == "Give.Generated.Numeric", api)
        require(api == json.loads(run(*DRIVER, "explain-plan", plan))["api"], "inspection mismatch")
        if index == 0:
            require(contents(pair) == contents(programs["cil,wasm"]), "paired API or binary drift")
            shutil.copy2(pair / "GiveNumeric.dll", reference)
            run("dotnet", "build", host / "NumericHost.csproj", "--artifacts-path", work / "obj",
                "-c", "Release", "-m:1", "-nr:false", "-p:NuGetAudit=false",
                "-p:KernelDir=" + str(reference), "-o", app)
        shutil.copyfile(pair / "GiveNumeric.dll", app / "GiveNumeric.dll")
        rows(app, ["dotnet", "GiveApp.dll"])
        web = work / f"node{index}"
        shutil.copytree(pair, web)
        shutil.copyfile(host / "run.cjs", web / "run.cjs")
        rows(web, ["node", "run.cjs"])
        for target, file in [("cil", "GiveNumeric.dll"), ("wasm", "GiveNumeric.wasm")]:
            folder = work / f"one{index}{target}"
            run(*DRIVER, "compile-plan", "--target", target, plan, folder)
            require(set(contents(folder)) == {file, "api.json"} and digest(folder / file) == digest(pair / file),
                    "single selection produced different or extra images")
            if index == 0:
                require(contents(folder) == contents(programs[target]), target)
        if native:
            output = work / f"native{index}"
            run(GIVE, "compile-plan", "--target", "aot", plan, output, cwd=plan.parent)
            api = json.loads((output / "api.json").read_bytes())
            require(api["cilSha256"] == digest(pair / "GiveNumeric.dll") and api["target"] == "aot"
                    and api["imageSha256"] == digest(output / api["file"]), api)
            rows(output, [output / api["file"]])
    print("PASS two independent numeric models, source parity, both numeric ABIs and fault recovery")


def refusal_cases(work, model):
    missing = work / "missing"
    for action, operand, replacement in [
        ("build", "test.gv", "compile"), ("build-plan", model, "compile-plan"),
        ("compile", "test.gv", "compile"), ("compile-plan", model, "compile-plan")
    ]:
        run(GIVE, action, operand, missing, fail=f"give {replacement} --target")
        run(GIVE, action, operand, missing, fail="cil,wasm")
        require(not missing.exists(), action)
    for args in [(GIVE,), TOOL, DRIVER]:
        for choice in ("auto", "c", "gpu", "aot,wasm", "cil,cil", "wasm,cil"):
            run(*args, "compile-plan", "--target", choice, model, missing, fail="compile-plan")
    run(*DRIVER, "build-pipeline", model, missing, fail="cil,wasm")
    occupied = work / "existing"
    occupied.mkdir()
    (occupied / "owned").write_bytes(b"unchanged")
    before = contents(occupied)
    for pick in ("cil,wasm", "cil", "wasm", "aot"):
        run(*TOOL, "compile-plan", "--target", pick, model, occupied, fail="new directory")
        require(contents(occupied) == before, pick)
    pipeline = work / "records.json"
    pipeline.write_bytes(run(*DRIVER, "project-plan", ROOT / "examples/records/Total.gv.json"))
    run(GIVE, "compile-plan", "--target", "cil,wasm", pipeline, missing, fail="numeric scalar plan")
    run(*TOOL, "compile-plan", "--target", "wasm", pipeline, missing, fail="cil only")
    run(*TOOL, "compile-plan", "--target", "aot", pipeline, missing, fail="cil only")
    legacy = work / "record API"
    run(*TOOL, "compile-plan", "--target", "cil", pipeline, legacy)
    require(contents(legacy).keys() == {"RecordPipeline.dll", "api.json", "Monad.Runtime.dll"},
            "wrong pipeline deployment")
    require(json.loads((legacy / "api.json").read_bytes()) ==
            json.loads(run(*DRIVER, "explain-plan", pipeline))["api"], "changed pipeline ABI")
    bad = work / "invalid.json"
    for key, value in [("inputs", [2, 99]), ("type", "bool")]:
        changed = independent()
        changed["body"]["exports"][0]["plan"]["steps"][5]["activity"][key] = value
        bad.write_text(json.dumps(changed))
        run(*TOOL, "compile-plan", "--target", "cil,wasm", bad, missing, fail="cil,wasm")
    require(not missing.exists() and not list(work.glob(".give-compile-*")), "partial publication")
    print("PASS migration, invalid selections, malformed models, CIL-only pipeline, occupied output")


def expect(work, *command, data=b"", code=0, out=b"", err=b""):
    # Compare bytes so stream swaps, a BOM or platform newline changes fail.
    p = subprocess.run(command, cwd=work, input=data, capture_output=True, timeout=180)
    require((p.returncode, p.stdout, p.stderr) == (code, out, err),
            (command, p.returncode, p.stdout[:300], p.stderr[:500], code, out, err))


def console_streams(work, *command):
    prompt = "Quantit\u00e9? ".encode()
    label = "\u03bb\u00e9".encode()
    expect(work, *command, data=b"41\r\n" + label + b"\r\n", code=7, out=prompt + b"42\n" + label + b"\n")
    expect(work, *command, "extra", code=1, err=b"This program takes no arguments.\n")
    expect(work, *command, data=b"x\n", code=1, out=prompt, err=b"InvalidValue\n")
    expect(work, *command, data=b"0\r", code=1, out=prompt + b"1\n", err=b"InvalidValue\n")
    expect(work, *command, data=b"41\n\xff\n", code=1, out=prompt + b"42\n", err=b"InvalidValue\n")
    expect(work, *command, data=b"2147483647\n", code=1, out=prompt, err=b"Overflow\n")
    if os.name == "nt":
        # Give each command its own console, separate from the caller's.
        probe = subprocess.run([sys.executable, "-IB", HERE / "windows_terminal.py", *command],
                               cwd=work, capture_output=True, timeout=300,
                               creationflags=subprocess.CREATE_NO_WINDOW)
        require(probe.returncode == 0 and not probe.stdout and not probe.stderr,
                (command, probe.returncode, probe.stdout, probe.stderr))


def launcher(work, native):
    # Exercise the Release launcher that feeds both CIL and SDK Native AOT.
    price = work / "Price.gv"
    shutil.copyfile(HERE / "Starter/Price.gv", price)
    expect(work, *TOOL, "check", price, out=f"PASS {price}\n".encode())
    expect(work, *TOOL, "run", price, "-", data=b"4\r\n", out=b"100\n")
    expect(work, *TOOL, "run", price, "-1", code=1, err=b"Contract\n")
    expect(work, *TOOL, "run", price, "-", data=b"1" * 257, code=1,
           err=b"Expected at most 256 bytes of integer input.\n")

    # Disposing one message stream must leave the inherited handle usable.
    invalid = work / "Issues-\u03bb.gv"
    line = "namespace Office; public int main() { return missing + unknown; }"
    invalid.write_text(line, encoding="utf-8")

    def diagnostic(name):
        index = line.index(name)
        return (f"{invalid.name}(1,{index + 1}): error MS5105: Unknown or not yet declared variable '{name}'.\n"
                f"{line}\n{' ' * index}^{'~' * (len(name) - 1)}\n").encode()

    errors = diagnostic("missing") + diagnostic("unknown")
    expect(work, *TOOL, "check", invalid, code=1, err=errors)

    # Check a shared file offset as well as pipes. Each new writer must
    # append after the previous one and leave the position for the caller.
    log = work / "messages.log"
    with log.open("wb", buffering=0) as stream:
        stream.write(b"before\n")
        for path, code in [(price, 0), (invalid, 1)]:
            p = subprocess.run([*TOOL, "check", path], cwd=work, stdin=subprocess.DEVNULL,
                               stdout=stream, stderr=subprocess.STDOUT, timeout=180)
            require(p.returncode == code, (path, p.returncode, code))
        stream.write(b"after\n")
    messages = log.read_bytes()
    require(messages == f"before\nPASS {price}\n".encode() + errors + b"after\n", messages)

    plan = work / "independent.json"
    plan.write_text(json.dumps(independent()))
    target = work / "CIL \u03bb"
    compile_plan = (*TOOL, "compile-plan", "--target", "cil", plan, target)
    expect(work, *compile_plan, out=f"Built cil in {target}.\n".encode())
    before = contents(target)
    api = json.loads((target / "api.json").read_bytes())
    require(api["planSha256"] == digest(plan) and api["cilSha256"] == before["GiveNumeric.dll"],
            "launcher published a different model or CIL image")
    expect(work, *compile_plan, code=1,
           err=b"Target 'cil': MS5299: Choose a new directory inside an existing folder.\n")
    require(contents(target) == before, "refused compilation changed the previous output")

    missing = work / "missing"
    help_text = run(*TOOL, "--help", cwd=work)
    require(b"give compile-plan --target" in help_text and help_text.endswith(b"\n"), "missing launcher help")
    expect(work, *TOOL, "compile-plan", "--target", "auto", plan, missing, code=2, err=help_text)

    # An error in the CIL child must reach the SDK caller, even with stdout
    # redirected to the null device. Neither invocation may leave an image.
    bad = work / "bad.json"
    bad.write_bytes(b"{}")
    sdk = (sys.executable, "-IB", HERE / "sdk_aot.py", TOOL[1])
    failure = b"Target 'cil': Expected a Give plan with a schema.\n"
    expect(work, *TOOL, "compile-plan", "--target", "cil", bad, missing, code=1, err=failure)
    expect(work, *sdk, "compile-plan", bad, missing, code=1, err=b"Target 'aot' requires CIL. " + failure)

    # After CIL succeeds, the Python publisher reports its own ABI refusal
    # in text mode, using the platform line ending.
    toggle = HERE.parent / "NumericHost/examples/Toggle.gv"
    refusal = "Target 'aot' requires a closed Console main or a numeric int main(int)."
    expect(work, *sdk, "compile", toggle, missing, code=1, err=(refusal + os.linesep).encode())
    require(not missing.exists() and not list(work.glob(".give-compile-*")), "partial publication")

    source = work / "Counter.gv"
    source.write_text('''namespace Counter;
import Give.Console;
public serial int main() {
    Console.Write("Quantit\u00e9? ");
    int n = ParseInt(Console.ReadLine());
    Console.WriteLine(n + 1);
    Console.WriteLine(Console.ReadLine());
    return 7;
}
''', encoding="utf-8")

    # Isolate the real launcher from any installed native-tools directory.
    # A missing linker after CIL emission must leave no fallback or staging files.
    bare = work / "tool"
    bare.mkdir()
    for file in TOOL[1].parent.iterdir():
        if file.is_file() and file.suffix in (".dll", ".json"):
            shutil.copyfile(file, bare / file.name)
    for action, operand in [("compile-plan", plan), ("compile", source)]:
        expect(work, "dotnet", bare / TOOL[1].name, action, "--target", "aot", operand, missing, code=1,
               err=b"Target 'aot': Native AOT tools are missing from this kit. No image was published.\n")
        require(not missing.exists() and not list(work.glob(".give-compile-*")), (action, "partial publication"))

    managed = work / "Counter app"
    expect(work, *TOOL, "compile", "--target", "cil", source, managed, out=f"Built cil in {managed}.\n".encode())
    require(contents(managed).keys() == {"GiveConsole.dll", "GiveConsole.runtimeconfig.json",
                                        "Monad.Runtime.dll", "api.json"}, "unexpected CIL deployment")
    console_streams(work, *TOOL, "run", source)
    if native:
        linked = work / "Counter native"
        run(*sdk, "compile", source, linked, cwd=work)
        api = json.loads((linked / "api.json").read_bytes())
        require(api["target"] == "aot" and api["cilSha256"] == digest(managed / "GiveConsole.dll")
                and api["imageSha256"] == digest(linked / api["file"]), "unexpected native image")
        require(contents(linked).keys() == {api["file"], "api.json"}, "unexpected native deployment")
    source.unlink()
    console_streams(managed, "dotnet", managed / "GiveConsole.dll")
    if native:
        console_streams(linked, linked / api["file"])
    print("PASS offline launcher UTF-8 streams, status codes, CIL and SDK handoff")


def main(native, launcher_only=False):
    with TemporaryDirectory(prefix="give-targets-") as folder:
        work = Path(folder)
        launch_dir = work / "launcher"
        launch_dir.mkdir()
        launcher(launch_dir, native)
        if launcher_only:
            return
        repo = work / "saved models"
        repo.mkdir()
        price = work / "Price.gv"
        shutil.copyfile(HERE / "Starter/Price.gv", price)
        project = work / "Price.gv.json"
        project.write_text(json.dumps(dict(schema="give.project.v3", source=price.name)))
        original = repo / "price.json"
        original.write_bytes(run(*DRIVER, "project-plan", price))
        programs = {}
        for choice in ("cil", "wasm", "cil,wasm"):
            out = work / ("source " + choice)
            run(*((GIVE,) if choice == "cil,wasm" else TOOL), "compile", "--target", choice, price, out)
            programs[choice] = out
        price.unlink()
        project.unlink()
        authored = repo / "other.json"
        authored.write_text(json.dumps(independent()))
        require(json.loads(original.read_bytes()) != independent(), "control no longer independent")
        refusal_cases(work, original)
        numeric(work, (original, authored), programs, native)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aot", action="store_true", help="Also link and execute the selected Native AOT cases")
    parser.add_argument("--launcher-only", action="store_true",
                        help="Run the Release launcher checks without the shell wrapper")
    options = parser.parse_args()
    main(options.aot, options.launcher_only)
