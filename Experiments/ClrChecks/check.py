# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise published CLR imports from a detached .NET consumer."""

from itertools import product
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PROJECT = HERE.parent / "Library" / "Library.csproj"
CLI = ["dotnet", PROJECT.parent / "bin" / "Release" / "net10.0" / "Monad.Library.dll"]
# Expected expanded call sites in source order, including dead and repeated calls.
SITES = {
    "Plain": [], "Show": ["Stamp", "Print", "Mirror"],
    "Conditional": ["Left", "Lift"], "Pending": ["Left", "Lift", "Probe"],
    "Together": ["Left", "Right", "Lift"], "Ordered": ["Left", "Right", "Lift"],
    "Freeze": ["Blend", "Inspect"], "FreezeRows": ["Collect", "InspectRows"],
    "Paired": ["GetData", "GetRows", "Collect"],
    "Shared": ["Probe"], "Repeated": ["Probe", "Probe"], "Dead": ["Probe"], "Echoed": ["Echo"],
}


def declaration(name, arg="int", result="int", effect="pure", second=None):
    spec = {"name": name, "input": arg, "output": result, "effect": effect}
    if second is not None:
        spec["secondInput"] = second
    return spec


# Deliberately differ from both lexical ordering and source encounter order.
IMPORTS = [
    declaration("Right", "text", "int", "read"),
    declaration("Print", "int", "text"),
    declaration("Echo", "text", "text", "read"),
    declaration("Probe", "int", "int", "read"),
    declaration("Mirror", "text", "text"),
    declaration("Lift", "text", "int"),
    declaration("Left", "int", "text", "read"),
    declaration("Stamp"),
    declaration("stamp"),
    declaration("X" * 200),
    declaration("InspectRows", "lines", "int", "read", "lines"),
    declaration("Collect", "lines", "lines", "read", "bytes"),
    declaration("GetData", "int", "bytes", "read"),
    declaration("GetRows", "text", "lines", "read"),
    declaration("Inspect", "bytes", "int", "pure", "bytes"),
    declaration("Blend", "bytes", "bytes", "pure", "lines"),
]


def run(args, status=0, cwd=ROOT):
    proc = subprocess.run(args, cwd=cwd, capture_output=True, timeout=90)
    if proc.returncode != status:
        raise AssertionError(f"{args} exited {proc.returncode}, expected {status}\n"
                             f"{proc.stdout[-2000:]!r}\n{proc.stderr[-2000:]!r}")
    return proc.stdout


def build(project, feed):
    run(["dotnet", "build", project, "-c", "Release", "-m:1", "--source", feed],
        cwd=project.parent)


def write_project(folder, source, exports, imports, *, child=False, assembly="Callbacks"):
    folder.mkdir(exist_ok=True)
    (folder / "Source.msf").write_text(source, encoding="utf-8")
    type_name = "Calls" if assembly == "Callbacks" else assembly
    manifest = {"assembly": assembly, "type": f"Acme.{type_name}",
                "sources": ["Source.msf"], "exports": exports, "clrImports": imports}
    if child:
        write_project(folder / "child", "int Other() { return 0; }", ["Other"], imports)
        manifest.pop("clrImports")
        manifest["imports"] = ["child/Api.msproj.json"]
    project = folder / "Api.msproj.json"
    project.write_text(json.dumps(manifest), encoding="utf-8")
    return project


def check_metadata(package):
    api = json.loads((package / "api.json").read_bytes())
    if sorted(e["name"] for e in api["exports"]) != sorted(SITES):
        raise AssertionError("Unexpected public API")
    for entry in api["exports"]:
        name = entry["name"]
        sites = [n["resource"] for n in entry["graph"]["nodes"] if n["op"] == "ClrCall"]
        required = [d for d in IMPORTS if d["name"] in SITES[name]]
        asynchronous = any(d["effect"] == "read" for d in required)
        if sites != SITES[name] or entry["clrImports"] != required or entry["isAsync"] is not asynchronous:
            raise AssertionError(f"{name}: inconsistent CLR metadata or call sites {sites}")


# A distinct value per position detects swapping operands of the same kind.
KINDS = ("int", "text", "bytes", "lines")


def sample(kind, index):
    return {
        "int": str(index), "text": f'"item{index}"',
        "bytes": f"new byte[] {{ {index} }}", "lines": f'new string[] {{ "item{index}" }}',
    }[kind]


def equal(kind, actual, index):
    expected = sample(kind, index)
    if kind in ("bytes", "lines"):
        return f"{actual}.SequenceEqual({expected})"
    return f"{actual} == {expected}"


def shape_case(assembly, i, args, result, effect):
    name = f"Case{i}"
    callback = f"Provider{i}"
    parameters = ", ".join(f"{kind} p{j}" for j, kind in enumerate(args))
    values = [sample(kind, j + 1) for j, kind in enumerate(args)]
    names = [f"p{j}" for j in range(len(args))]
    source = f"{result} {name}({parameters}) {{ var x = {callback}({', '.join(names)}); return x; }}"
    expected = sample(result, 3)
    checks = [equal(kind, names[j], j + 1) for j, kind in enumerate(args)]
    prefix = ""
    if effect == "read":
        prefix = "await "
        names.append("token")
        checks.append("token == stop.Token")
        expected = f"Task.FromResult({expected})"
    values.append(f"({', '.join(names)}) => ({' && '.join(checks)}) ? {expected} "
                  f': throw new Exception("{assembly}.{name} inputs")')
    if effect == "read":
        values.append("stop.Token")
    call = f"{prefix}Acme.{assembly}.{name}({', '.join(values)})"
    matches = equal(result, f"result{i}", 3)
    verify = (f"var result{i} = {call};\n"
              f'if (!({matches})) throw new Exception("{assembly}.{name} output");')
    spec = declaration(callback, args[0], result, effect, args[1] if len(args) == 2 else None)
    return name, spec, source, verify


def build_matrix(folder, consumer, deployed):
    # One import per export. Split at the real 16-import project limit.
    code = ["static class Matrix { public static async Task Run() { using var stop = new CancellationTokenSource();"]
    cases = [(args, result, effect) for arity in (1, 2) for args in product(KINDS, repeat=arity)
             for result in KINDS for effect in ("pure", "read")]
    matrix = consumer / "matrix"
    matrix.mkdir()
    for start in range(0, len(cases), 16):
        assembly = f"Shapes{start // 16}"
        group = [shape_case(assembly, i, *case) for i, case in enumerate(cases[start:start + 16], start)]
        exports, imports, sources, checks = zip(*group)
        path = folder / assembly
        project = write_project(path, "\n".join(sources), exports, imports, assembly=assembly)
        run([*CLI, "build", project, path / "out"])
        api = json.loads((path / "out" / "api.json").read_bytes())
        actual = {entry["name"]: entry["clrImports"] for entry in api["exports"]}
        expected = {name: [spec] for name, spec in zip(exports, imports)}
        if actual != expected:
            raise AssertionError(f"{assembly}: incorrect published callback signatures")
        dll = assembly + ".dll"
        shutil.copyfile(path / "out" / dll, matrix / dll)
        shutil.copyfile(matrix / dll, deployed / dll)
        code.extend(checks)
    code.append(f'Console.WriteLine("PASS CLR signatures={len(cases)}"); }} }}')
    (consumer / "Matrix.cs").write_text("\n".join(code), encoding="utf-8")


def consume(root, feed):
    deployed = root / "deployed"
    deployed.mkdir()
    with tempfile.TemporaryDirectory(dir=root) as temp:
        folder = Path(temp)
        project = write_project(folder, (HERE / "Callbacks.msf").read_text(encoding="utf-8"), list(SITES), IMPORTS)
        package = folder / "published"
        report = json.loads(run([*CLI, "check", project, "--json"]))
        if report["success"] is not True or report["diagnostics"]:
            raise AssertionError(f"Valid project rejected: {report}")
        run([*CLI, "build", project, package])
        check_metadata(package)
        consumer = folder / "consumer"
        consumer.mkdir()
        for dll in ("Callbacks.dll", "Monad.Runtime.dll"):
            shutil.copyfile(package / dll, consumer / dll)
        shutil.copyfile(HERE / "Program.cs", consumer / "Program.cs")
        shutil.copyfile(HERE / "Consumer.csproj.in", consumer / "Consumer.csproj")
        build_matrix(folder, consumer, deployed)
        build(consumer / "Consumer.csproj", feed)
        for name in ("Callbacks.dll", "Monad.Runtime.dll", "Consumer.dll",
                     "Consumer.runtimeconfig.json", "Consumer.deps.json"):
            shutil.copyfile(consumer / "bin" / "Release" / "net10.0" / name, deployed / name)
    # Remove generated sources, build paths and published package before use.
    output = run(["dotnet", "Consumer.dll"], cwd=deployed).decode().strip()
    if not output.startswith("PASS "):
        raise AssertionError(f"Missing consumer success report: {output}")
    print(output)


def malformed():
    identity = "int Test(int n) { return n; }"
    binding = declaration("Callback")
    for name in ("Test", "n", "Length", "int", "cancellationToken", "X" * 201, "Bad.Name", ""):
        yield f"name-{name[:12]}", identity, [declaration(name)]
    for field, value in (("effect", "Read"), ("effect", "write"), ("output", "Text"),
                         ("input", "byte"), ("output", "line"), ("input", None),
                         ("secondInput", None), ("secondInput", "Bytes"), ("secondInput", "json"),
                         ("secondInput", 3), ("thirdInput", "int"),
                         ("effect", 0), ("method", "Other")):
        yield f"{field}-{value}", identity, [{**binding, field: value}]
    yield "missing-effect", identity, [{k: v for k, v in binding.items() if k != "effect"}]
    yield "null-list", identity, None
    yield "null-item", identity, [None]
    yield "duplicate", identity, [binding, binding]
    yield "too-many", identity, IMPORTS + [binding]
    yield "child", identity, [binding]
    yield "child-empty", identity, []
    yield "unknown", "int Test(int n) { var x = Mystery(n); return x; }", []
    yield "local", "int Test(int n) { var Callback = n; return n; }", [binding]
    yield "arity", "int Test(int n) { var x = Callback(n,n); return x; }", [binding]
    binary = [declaration("Callback", second="bytes")]
    yield "missing-second", "int Test(int n) { var x = Callback(n); return x; }", binary
    yield "extra-argument", "int Test(int n, bytes b) { var x = Callback(n,b,b); return x; }", binary
    yield "wrong-second", "int Test(int n) { var x = Callback(n,n); return x; }", binary
    yield "wrong-first", "int Test(bytes b) { var x = Callback(b,b); return x; }", binary
    yield "argument", "int Test(text n) { var x = Callback(n); return x; }", [binding]
    yield "result", "text Test(int n) { var x = Callback(n); return x; }", [binding]
    yield "token", "int Test(int cancellationToken) { var x = Probe(cancellationToken); return x; }", IMPORTS
    yield "host-read", "text Test(int n) { var x = ReadText(input.rate); return x; }", [binding]


def reject(root):
    count = 0
    for name, source, imports in malformed():
        folder = root / name
        project = write_project(folder, source, ["Test"], imports, child=name.startswith("child"))
        report = json.loads(run([*CLI, "check", project, "--json"], status=1))
        if report["success"] is not False or not report["diagnostics"]:
            raise AssertionError(f"{name}: expected diagnostics, got {report}")
        output = folder / "out"
        run([*CLI, "build", project, output], status=1)
        if list(output.rglob("*.dll")) or (output / "api.json").exists():
            raise AssertionError(f"{name}: published invalid library")
        count += 1
    print(f"PASS invalid projects={count} (check and build)")


def main():
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="clr-checks-", dir=scratch) as temp:
        root = Path(temp)
        feed = root / "empty-feed"
        feed.mkdir()
        build(PROJECT, feed)
        consume(root, feed)
        reject(root)


if __name__ == "__main__":
    main()
