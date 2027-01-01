# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compile a fresh library, then call it from an isolated .NET consumer."""

from hashlib import sha256
from itertools import product
import json
from pathlib import Path
import re
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PROJECT = HERE.parent / "Library" / "Library.csproj"
CLI = ["dotnet", PROJECT.parent / "bin" / "Release" / "net10.0" / "Monad.Library.dll"]
IDENTITY = {"assembly": "Parcel", "type": "Acme.Parcel.Rules"}


def require(ok, message):
    if not ok:
        raise AssertionError(message)


def run(args, status=0, cwd=ROOT, *, stderr=False):
    result = subprocess.run(args, cwd=cwd, capture_output=True, timeout=120)
    require(result.returncode == status,
            f"{args} exited {result.returncode}, expected {status}\n"
            f"{result.stdout[-2000:]!r}\n{result.stderr[-2000:]!r}")
    return result.stderr if stderr else result.stdout


def i32(value):
    return (value + 2**31) % 2**32 - 2**31


def vectors():
    # Python // rounds down. Divide magnitudes and restore the sign before
    # computing the remainder, including the one overflowing quotient.
    endpoints = [-2**31, -2**31 + 1, -65537, -7, -2, -1, 0, 1, 2, 7, 65537, 2**31 - 1]
    for a, b in product(endpoints, repeat=2):
        q = r = None
        if b:
            q = (abs(a) // abs(b)) * (-1 if (a < 0) != (b < 0) else 1)
            r = a - b * q
        yield [a, b, i32((a - b) * b + a), None if q is None else i32(q), r]


def wide(arity):
    params = ", ".join(f"int p{i}" for i in range(arity))
    return f"int Wide({params}) {{ return p0 * 100 + p{arity - 1}; }}"


def deep(steps):
    body = "".join(f"var x{i+1} = Trim(x{i});\n" for i in range(steps))
    return f"text Deep(text x0) {{\n{body}return x{steps}; }}"


def signatures(source):
    # Only the fixture's simple one-line declarations, before compilation.
    for kind, name, params in re.findall(r"^(?:serial )?(\w+) (\w+)\(([^)]*)\)", source, re.M):
        args = [arg.split() for arg in params.split(",") if arg]
        yield {"name": name, "returnKind": kind,
               "parameters": [{"kind": k, "name": n} for k, n in args]}


def write_project(folder, sources, exports, imports=(), name="Parcel"):
    path = folder / f"{name}.msproj.json"
    manifest = {"assembly": name, "type": f"Acme.{name}.Rules", "sources": sources,
                "exports": exports, "imports": imports}
    path.write_text(json.dumps(manifest), encoding="utf-8")
    return path


def location(folder, file, token):
    # Read bytes to preserve CR and CRLF. Compiler offsets exclude the file BOM.
    source = (folder / file).read_bytes().decode("utf-8-sig")
    require(source.count(token) == 1, f"Expected exactly one {token!r} in {file}")
    before = source[:source.index(token)]
    lines = re.split(r"\r\n|\r|\n", before)

    def units(value):
        return len(value.encode("utf-16-le")) // 2

    return {"file": file, "start": units(before), "length": units(token),
            "line": len(lines), "column": units(lines[-1]) + 1}


def check_callers(folder, exports):
    required = next(e for e in exports if e["name"] == "Required")
    require(required["location"] == location(folder, "Exports.msf", "Required"), "Wrong export location")
    nodes = [n for n in required["graph"]["nodes"] if n["op"] == "ParseInt"]
    require(len(nodes) == 1, f"Expected one imported ParseInt, got {len(nodes)}")
    require(nodes[0]["location"] == location(folder, "helpers/core/Validation.msf", "ParseInt(raw)"),
            f"Wrong operation location: {nodes[0]['location']}")
    expected = [location(folder, "Exports.msf", "Wrapper(raw)"),
                location(folder, "helpers/Helpers.msf", "ValidateNumber(raw)")]
    require(nodes[0]["callSites"] == expected, f"Wrong caller chain: {nodes[0]['callSites']}")


def build_library(folder):
    limits = wide(32) + "\n" + deep(255)
    (folder / "Limits.msf").write_text(limits, encoding="utf-8")
    helpers = folder / "helpers"
    core = helpers / "core"
    core.mkdir(parents=True)
    shutil.copyfile(HERE / "Exports.msf", folder / "Exports.msf")
    shutil.copyfile(HERE / "Helpers.msf", helpers / "Helpers.msf")
    shutil.copyfile(HERE / "Validation.msf", core / "Validation.msf")
    public = (folder / "Exports.msf").read_text(encoding="utf-8") + "\n" + limits
    expected = {e["name"]: e for e in signatures(public)}

    # A second route to the same project must not duplicate its declarations.
    write_project(core, ["Validation.msf"], ["ValidateNumber"], name="Core")
    write_project(helpers, ["Helpers.msf"], ["Pick", "Wrapper"], ["core/Core.msproj.json"], "Helpers")
    project = write_project(folder, ["Exports.msf", "Limits.msf"], list(expected),
                            ["helpers/Helpers.msproj.json", "helpers/core/Core.msproj.json"])
    out = folder / "published"
    checked = json.loads(run([*CLI, "check", project, "--json"]))
    require(checked["success"] is True and checked["diagnostics"] == [], "Valid library rejected")
    run([*CLI, "build", project, out])
    files = {path.name: path.read_bytes() for path in out.iterdir()}
    require(files.keys() == {"Parcel.dll", "Monad.Runtime.dll", "api.json"}, "Unexpected package contents")
    api = json.loads(files["api.json"])
    for key, path in (("assemblySha256", "Parcel.dll"), ("runtimeSha256", "Monad.Runtime.dll")):
        require(api[key].lower() == sha256(files[path]).hexdigest(), f"Wrong digest for {path}")
    run([*CLI, "build", project, out], status=1)
    require(files == {path.name: path.read_bytes() for path in out.iterdir()}, "Overwrote a published library")
    for key, value in {**IDENTITY, "schema": "monadsharp.library.v1"}.items():
        require(api[key] == value, f"Wrong {key} in api.json")
    require(sorted(e["name"] for e in api["exports"]) == sorted(expected), "Wrong API surface")
    for entry in api["exports"]:
        name = entry["name"]
        require({k: entry[k] for k in expected[name]} == expected[name], f"Wrong API for {name}")
    check_callers(folder, api["exports"])
    return out, list(expected.values())


def run_consumer(folder):
    deployment = folder / "deployed"
    deployment.mkdir()
    with tempfile.TemporaryDirectory(dir=folder) as temporary:
        build = Path(temporary)
        published, exports = build_library(build)
        app = build / "consumer"
        lib = app / "lib"
        lib.mkdir(parents=True)
        for assembly in ("Parcel.dll", "Monad.Runtime.dll"):
            shutil.copyfile(published / assembly, lib / assembly)
        shutil.copyfile(HERE / "Consumer.csproj.in", app / "Consumer.csproj")
        shutil.copyfile(HERE / "Program.cs", app / "Program.cs")
        run(["dotnet", "build", "Consumer.csproj", "-c", "Release", "-m:1"], cwd=app)
        for file in ("Consumer.dll", "Consumer.deps.json", "Consumer.runtimeconfig.json",
                     "Parcel.dll", "Monad.Runtime.dll"):
            shutil.copyfile(app / "bin" / "Release" / "net10.0" / file, deployment / file)

    # The source, published package and all consumer build inputs are gone.
    (deployment / "cases.json").write_text(json.dumps({"exports": exports, "numbers": list(vectors())}),
                                           encoding="utf-8")
    output = run(["dotnet", "Consumer.dll"], cwd=deployment)
    require(output.startswith(b"PASS "), f"Consumer did not finish: {output!r}")
    print(output.decode().strip())


def diagnostic_locations(folder):
    root = folder / "locations"
    imported = root / "shared"
    imported.mkdir(parents=True)
    (imported / "Prelude.msf").write_bytes("int Prelude() { return 1; } // 🌐 padding".encode())
    cases = [("shared/First.msf", "First", "\r\n"),
             ("shared/Second.msf", "Second", "\r"),
             ("Last.msf", "Last", "\n")]
    expected = []
    for file, name, newline in cases:
        token = "missing" + name
        source = newline.join(["// 🧭", f"int {name}() {{", f"\t/* é 😀 */ return {token};", "}"])
        (root / file).write_bytes(source.encode("utf-8-sig"))
        expected.append(location(root, file, token))
    write_project(imported, ["Prelude.msf", "First.msf", "Second.msf"], ["First"], name="Shared")
    project = write_project(root, ["Last.msf"], ["Last"], ["shared/Shared.msproj.json"])
    report = json.loads(run([*CLI, "check", project, "--json"], status=1))
    errors = report["diagnostics"]
    require(report["success"] is False and len(errors) == len(expected), f"Unexpected errors: {report}")
    plain = run([*CLI, "check", project], status=1, stderr=True).decode().splitlines()
    for loc in expected:
        require(any(d["code"] == "MS5105" and d["location"] == loc for d in errors),
                f"Missing MS5105 at {loc}, got {errors}")
        prefix = f"{loc['file']}({loc['line']},{loc['column']}) MS5105 "
        require(any(line.startswith(prefix) for line in plain), f"Missing {prefix!r} in {plain}")
    return len(expected)


def negative_controls(folder):
    invalid = [
        ("missing-export", "MS5206", "int Other(int a) { return a; }"),
        ("read", "MS5200", "text Bad() { var r = ReadText(input.rate); return r; }"),
        ("unused-read", "MS5200", "int Bad() { return 1; } text Other() { var r = ReadText(input.rate); return r; }"),
        ("return-type", "MS5109", "int Bad(text a) { return a; }"),
        ("unused-arm", "MS5105", "int Bad(int a) { if (a) { return a; } else { return unknown; } }"),
        ("recursive", "MS5110", "int Bad(int a) { var b = Bad(a); return b; }"),
        ("duplicate", "MS5104", "int Bad(int a, int a) { return a; }"),
        ("too-wide", "MS5201", wide(33).replace("Wide", "Bad")),
        ("too-deep", "MS5111", deep(256).replace("Deep", "Bad")),
    ]
    for name, code, source in invalid:
        root = folder / name
        root.mkdir()
        (root / "Bad.msf").write_text(source, encoding="utf-8")
        path = write_project(root, ["Bad.msf"], ["Bad"])
        report = json.loads(run([*CLI, "check", path, "--json"], status=1))
        require(report["success"] is False and report["diagnostics"], f"Missing diagnostic for {name}")
        require(any(d["code"] == code and d["message"] for d in report["diagnostics"]),
                f"Expected {code} for {name}, got {report}")
        out = root / "out"
        run([*CLI, "build", path, out], status=1)
        require(not list(out.rglob("*.dll")) and not (out / "api.json").exists(),
                f"Published invalid library for {name}")
    return len(invalid)


def main():
    run(["dotnet", "build", PROJECT, "-c", "Release", "-m:1"])
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="library-checks-", dir=scratch) as directory:
        root = Path(directory)
        run_consumer(root)
        locations = diagnostic_locations(root)
        print(f"PASS file-relative MS5105 locations={locations} (JSON and stderr)")
        count = negative_controls(root)
        print(f"PASS rejected projects={count} (check and build)")


if __name__ == "__main__":
    main()
