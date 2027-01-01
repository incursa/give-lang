# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build local .NET 10 fixtures, scan metadata, then compile the proposed method groups."""

import argparse
from itertools import product
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
CLI = HERE / "bin/Release/net10.0/Monad.ClrDiscovery.dll"
SCHEMA = "monadsharp.clr-discovery.v1"
KINDS = {"int": "int", "text": "string", "bytes": "byte[]", "lines": "string[]"}


def dotnet(*args, status=0):
    run = subprocess.run(["dotnet", *args], cwd=ROOT, capture_output=True, timeout=90)
    if run.returncode != status:
        raise AssertionError((args, run.returncode, run.stdout[:2500], run.stderr[:2500]))
    return run


def build(project):
    dotnet("build", project, "-c", "Release", "--nologo")


def scan(path):
    original = path.read_bytes()
    output = dotnet(CLI, "scan", path).stdout
    assert output == dotnet(CLI, "scan", path).stdout
    assert original == path.read_bytes()
    report = json.loads(output)
    assert report["schema"] == SCHEMA and report["assembly"] == path.stem
    rows = report["methods"]
    tokens = [m["token"] for m in rows]
    assert tokens == sorted(set(tokens))
    for row in rows:
        assert row["compatible"] == (not row["reasons"]) == ("proposal" in row)
        if not row["compatible"]:
            continue
        proposal = row["proposal"]
        manifest = proposal["manifest"]
        assert set(manifest) in ({"name", "input", "output"}, {"name", "input", "secondInput", "output"})
        assert proposal["requiredEffect"] in ("pure", "read")
        assert manifest["name"].endswith(row["token"][2:])
        assert "effect" not in manifest and "approved" not in proposal
    return rows


def fixture(work):
    project = HERE / "Fixture/Fixture.csproj"
    build(project)
    dll = work / "Fixture.dll"
    shutil.copyfile(project.parent / "bin/Release/net10.0/Fixture.dll", dll)
    rows = scan(dll)
    assert not any(m["name"] == "PrivateMethod" for m in rows)
    excluded = {
        "Native": "native-import", "Unmanaged": "unmanaged-only",
        "Generic": "generic-method", "Open": "generic-type", "Hidden": "inaccessible-type",
        "Reference": "by-ref", "ReturnRef": "by-ref", "Matrix": "unsupported-input",
        "Jagged": "unsupported-input", "TaskInput": "unsupported-input", "NoResult": "unsupported-output",
        "MissingInput": "arity", "Excess": "arity", "TokenOnly": "arity",
        "NoToken": "missing-final-cancellation-token", "WrongOrder": "missing-final-cancellation-token",
        "SynchronousToken": "unexpected-cancellation-token", "NoTaskResult": "unsupported-output",
        "NestedTask": "unsupported-output", "Value": "unsupported-output", "Instance": "instance",
        "get_Counter": "special-name", "set_Counter": "special-name"
    }
    for name, reason in excluded.items():
        row, = [m for m in rows if m["name"] == name]
        assert reason in row["reasons"], row
    assert [m["compatible"] for m in rows if m["name"] == "Convert"] == [True, True, False]
    accepted = [m for m in rows if m["compatible"]]
    assert sorted(m["name"] for m in accepted) == ["Convert", "Convert", "Fetch", "Fetch", "Log", "Slice", "event"]
    return accepted


def matrix(work):
    folder = work / "Matrix"
    folder.mkdir()
    shutil.copyfile(HERE / "Fixture/Fixture.csproj", folder / "Matrix.csproj")
    expected = {}
    lines = ["public static class AllShapes {"]
    for arity in (1, 2):
        for effect in ("pure", "read"):
            for *inputs, output in product(KINDS, repeat=arity + 1):
                name = "Callback" + str(len(expected))
                expected[name] = (effect, inputs, output)
                value = KINDS[output]
                parameters = [f"{KINDS[kind]} p{i}" for i, kind in enumerate(inputs)]
                if effect == "read":
                    value = f"Task<{value}>"
                    parameters.append("CancellationToken token")
                lines.append(f"public static {value} {name}({', '.join(parameters)}) => throw new Exception();")
    lines.append("}")
    (folder / "AllShapes.cs").write_text("\n".join(lines))
    build(folder / "Matrix.csproj")
    dll = work / "Matrix.dll"
    shutil.copyfile(folder / "bin/Release/net10.0/Matrix.dll", dll)
    rows = scan(dll)
    assert len(rows) == len(expected) == 160
    for row in rows:
        effect, inputs, output = expected.pop(row["name"])
        proposal = row["proposal"]
        manifest = proposal["manifest"]
        assert proposal["requiredEffect"] == effect and manifest["output"] == output
        assert [manifest[key] for key in ("input", "secondInput") if key in manifest] == inputs
    return rows


def reviewed_fixture(work, library, rows):
    """Exercise only the two explicitly reviewed test callbacks, never an arbitrary input."""
    declarations = {m["name"]: m["proposal"]["manifest"] for m in rows
                    if m["name"] in ("Fetch", "Slice") and "secondInput" in m["proposal"]["manifest"]}
    fetch, split = declarations["Fetch"], declarations["Slice"]
    source = (f'lines Transform(bytes data, text key, int offset) {{ var rows={fetch["name"]}(data,key); '
              f'var rest={split["name"]}(rows,offset); return rest; }}')
    (work / "Reviewed.msf").write_text(source)
    path = work / "Reviewed.msproj.json"
    project = {"assembly": "Reviewed", "type": "Demo.Reviewed", "sources": ["Reviewed.msf"],
               "exports": ["Transform"], "clrImports": [fetch, split]}
    path.write_text(json.dumps(project))
    invalid = dotnet(library, "check", path, "--json", status=1)
    assert not json.loads(invalid.stdout)["success"]

    project["clrImports"] = [dict(fetch, effect="read"), dict(split, effect="pure")]
    path.write_text(json.dumps(project))
    assert json.loads(dotnet(library, "check", path, "--json").stdout)["success"]
    dotnet(library, "build", path, work / "out")
    return f'_ = Demo.Reviewed.Transform(new byte[0], "key", 0, {fetch["name"]}, {split["name"]}, default);'


def compile_adapters(work, rows, library):
    folder = work / "Consumer"
    folder.mkdir()
    project = folder / "Consumer.csproj"
    project.write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="Fixture"><HintPath>../Fixture.dll</HintPath></Reference>
    <Reference Include="Matrix"><HintPath>../Matrix.dll</HintPath></Reference>
    <Reference Include="Reviewed" Condition="Exists('../out/Reviewed.dll')">
      <HintPath>../out/Reviewed.dll</HintPath>
    </Reference>
  </ItemGroup>
</Project>""")
    statements = [row["proposal"]["adapter"] for row in rows]
    if library:
        statements.append(reviewed_fixture(work, library, rows))
    (folder / "Consumer.cs").write_text("public static class Consumer { public static void Wire() {\n" +
                                        "\n".join(statements) + "\n} }")
    build(project)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path, help="Also check the reviewed fixture against Monad.Library.dll")
    args = parser.parse_args()
    build(HERE / "ClrDiscovery.csproj")
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch) as directory:
        work = Path(directory)
        sentinel = work / "executed.txt"
        os.environ["DISCOVERY_SENTINEL"] = str(sentinel)
        rows = fixture(work) + matrix(work)
        compile_adapters(work, rows, args.library.resolve() if args.library else None)
        broken = work / "broken.dll"
        broken.write_bytes((work / "Fixture.dll").read_bytes()[:128])
        for bad_args in [[], ["scan", broken], ["scan", work / "missing.dll"], ["scan", HERE / "Program.cs"]]:
            failure = dotnet(CLI, *bad_args, status=1)
            assert not failure.stdout
            error = json.loads(failure.stderr)
            assert error["schema"] == SCHEMA and error["error"]
        assert not sentinel.exists(), "fixture code executed"
    if args.library:
        print("PASS unreviewed declarations rejected and reviewed binary adapters compiled against emitted CIL")
    print(f"PASS CLR discovery, 160 callback shapes, {len(rows)} adapters compiled, exclusions and invalid files")


if __name__ == "__main__":
    main()
