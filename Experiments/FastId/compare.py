# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the Give port with the real library. No writes to the C# checkout."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
SOURCE = ROOT / "examples/fastid"
REV = "d6ce1c8392aa76149374b08d9cdb97c66d5f2084"
PARTS = ("Codec", "Parse", "Generation")
GIVE = ROOT / "give"


def run(*args, data=b""):
    return subprocess.run(args, cwd=ROOT, input=data, stdout=subprocess.PIPE,
                          timeout=180, check=True).stdout


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def project(path, source):
    path.write_text(source)
    Path(str(path) + ".json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}) + "\n")


def playground(directory):
    # Editor Run takes one source. Keep every function body from the library.
    directory.mkdir(parents=True, exist_ok=False)
    target = directory / "FastId.gv"
    code = "namespace Incursa.Ids;\n\n"
    for name in ("Inspect", "Codec", "Parse"):
        src = (SOURCE / (name + ".gv")).read_text()
        prefix = "namespace Viewer;\nimport Incursa.Ids;\n\n" if name == "Inspect" else "namespace Incursa.Ids;\n\n"
        require(src.startswith(prefix), f"Review the playground imports for {name}")
        code += src[len(prefix):] + "\n"
    project(target, code.rstrip() + "\n")
    shutil.copyfile(SOURCE / "Inspect.cases.json", str(target) + ".tests.json")
    print(run(GIVE, "test", target).decode().strip(), target, flush=True)
    return target


def oracle(directory, types):
    directory.mkdir()
    for name in ("FastId", "INumberBackedType", "INumberBackedType`2", "IDecimalBackedType`1"):
        source = run("git", "-C", types, "show", f"{REV}:Incursa.Types/{name}.cs")
        (directory / (name + ".cs")).write_bytes(source)
    shutil.copyfile(HERE / "Oracle.cs", directory / "Oracle.cs")
    (directory / "Oracle.csproj").write_text("""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
</Project>
""")
    subprocess.run(["dotnet", "build", directory, "-c", "Release", "-v:q"], check=True, timeout=120)
    return [json.loads(x) for x in run("dotnet", directory / "bin/Release/net10.0/Oracle.dll").splitlines()]


def serve(path, cases, checked, *, command=(GIVE, "serve")):
    requests = {str(i): c for i, c in enumerate(cases)}
    payload = "".join(json.dumps(dict(id=i, entry=c["entry"], args=c["args"])) + "\n"
                      for i, c in requests.items()).encode()
    options = ["--checked"] if checked else ["--workers", "4"]
    for line in run(*command, path, *options, data=payload).splitlines():
        row = json.loads(line)
        c = requests.pop(row["id"])
        failure = "Contract" if c["value"] is None else None
        require(row == dict(id=row["id"], value=c["value"], failure=failure, calls=[], publication=None),
                (path.name, c, row))
    require(not requests, f"{len(requests)} omitted replies")
    print("PASS", path.name, *options, len(cases), "replies", flush=True)


def compare(d, opts):
    cases = oracle(d / "oracle", opts.types)
    live = d / "live.json"
    parts = [SOURCE / (name + ".gv") for name in PARTS]
    client = SOURCE / "Api.gv"
    live.write_bytes(run(GIVE, "package", *parts, client))
    # Execute the compact round trip as a fresh service without a compiler.
    listing, compact, restored = (d / name for name in ("model.gasm", "model.gmb", "restored.json"))
    for a, b in ((live, listing), (listing, compact), (compact, restored)):
        run(GIVE, "model", "blocks", a, b)
    require(live.read_bytes() == restored.read_bytes(), "Restored plan changed")
    print("PASS JSON / listing / compact bytes", *(p.stat().st_size for p in (live, listing, compact)))
    for checked in (True, False):
        serve(restored, cases, checked)

    # Reuse the C# expectations without weakening either the length or the
    # timestamp contract. Exercise library bits and word reads in ordinary Give.
    binary = ROOT / "Experiments/TypesBcl/Binary"
    words = d / "words.json"
    words.write_bytes(run(GIVE, "package", SOURCE / "Generation.gv", HERE / "Binary.gv",
                          binary / "Words.gv", binary / "Endian.gv", binary / "Flags.gv"))
    entries = {"Incursa.Ids.Shuffle": "Flags.Transpose",
               "Incursa.Ids.FromGuid": "Incursa.Ids.GuidWithWords",
               "Incursa.Ids.FromDigest": "Incursa.Ids.DigestWithWords"}
    binary_cases = [dict(c, entry=entries[c["entry"]]) for c in cases if c["entry"] in entries]
    require({c["entry"] for c in binary_cases} == set(entries.values()), "Missing binary comparisons")
    for checked in (True, False):
        serve(words, binary_cases, checked)

    # Pinned library clients. Leave the real sources without sidecars so that
    # Bind Open Package works in the ordinary VS Code workspace.
    for name in (*PARTS, "Inspect", "Bits"):
        project(d / (name + ".gv"), (SOURCE / (name + ".gv")).read_text())
    module = d / "ids.json"
    module.write_bytes(run(GIVE, "pack", "Incursa.Ids", *(d / p.name for p in parts)))
    pin = sha256(module.read_bytes()).hexdigest()
    service = d / "pinned.json"
    service.write_bytes(run(GIVE, "package", "--module", module, pin, client))
    clients = [c for c in cases if c["entry"].startswith("Migration.")]
    for checked in (True, False):
        serve(service, clients, checked)
    linked = d / "inspect.json"
    linked.write_bytes(run(GIVE, "link", module, pin, d / "Inspect.gv"))
    single = d / "single.json"
    single.write_bytes(run(GIVE, "plan", playground(d / "lesson")))
    results = {(c["entry"], c["args"][0]): c["value"] for c in cases}
    samples = []
    different = 0
    for (entry, value), code in results.items():
        if entry != "Incursa.Ids.Encode":
            continue
        parsed = results["Migration.Lookup", code].split(":")[0]
        exact = results["Migration.DecodeId", code].split(":")[0]
        require(exact == value, (value, code, exact))
        different += parsed != value
        samples.append([value, f"ID {value}, encoded {code}, TryParse {parsed}, TryDecode {exact}"])
    print("Decimal-first round trip differences in edge-weighted sample", different, "/", len(samples))
    print(run("node", HERE / "inspect.cjs", linked, single, data=json.dumps(samples).encode()).decode().strip())
    expected = dict(samples)
    for case in json.loads((SOURCE / "Inspect.cases.json").read_bytes())["cases"]:
        require(expected[case["input"]] == case["value"], case)
    if opts.deploy:
        sys.path.insert(0, str(ROOT / "Experiments/NumericHost"))
        from check import deploy
        plan = d / "shuffle.json"
        plan.write_bytes(run(GIVE, "link", module, pin, d / "Bits.gv"))
        rows = [(c["args"][0], "0," + c["value"]) for c in cases if c["entry"] == "Incursa.Ids.Shuffle"]
        deploy(d, plan, rows, ["long"], True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    parser.add_argument("--deploy", action="store_true", help="Also run the numeric core on JIT, Wasm and Native AOT")
    parser.add_argument("--playground", type=Path, help="Only make an editable, standalone project in a fresh folder")
    options = parser.parse_args()
    if options.playground:
        playground(options.playground.resolve())
    else:
        (ROOT / "tmp").mkdir(exist_ok=True)
        with TemporaryDirectory(dir=ROOT / "tmp", prefix="fast-id-") as temporary:
            try:
                compare(Path(temporary), options)
            except subprocess.CalledProcessError as error:
                if error.stdout:
                    sys.stderr.buffer.write(error.stdout[-4096:])
                raise
