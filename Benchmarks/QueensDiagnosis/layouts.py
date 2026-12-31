"""Factorial scan-layout experiment in a disposable copy of the emitter."""
import argparse
import json
import os
import platform
import shutil
import statistics
import subprocess
import sys
from pathlib import Path

sys.dont_write_bytecode = True
import run

OUT = run.ROOT / "tmp/queens-layouts"
SOURCE = Path("Experiments/Library/Cil.Search.cs")
ORDER = [7, 0, 3, 4, 1, 6, 5, 2]


def controls(source):
    """Switch emission only. There are no flag tests in generated Visit."""
    def change(old, new):
        nonlocal source
        run.require(source.count(old) == 1, f"emitter anchor changed: {old}")
        source = source.replace(old, new)

    # Accept either placement of the first byte load. The check command
    # verifies that one layout reproduces the unmodified compiler exactly.
    if "var left = Int();" in source:
        change("var left = Int();", "")
        change("""Load(i);
        il.Emit(OpCodes.Stloc, left);""", "")
        change("il.Emit(OpCodes.Ldloc, left);", "Load(i);")
    change("var tested = Int();", """var tested = Int();
        var mask = int.Parse(Environment.GetEnvironmentVariable("SCAN_MASK")!);
        if (mask is < 0 or > 7) throw new InvalidDataException();
        bool guard = (mask & 1) != 0, hoist = (mask & 2) != 0, batch = (mask & 4) != 0;
        var left = hoist ? Int() : null;""")
    change("var exhausted = il.DefineLabel();", """if (hoist) { Load(i); il.Emit(OpCodes.Stloc, left!); }
        var exhausted = il.DefineLabel();""")
    change("""il.Emit(OpCodes.Ldloc, j);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Bgt, exhausted);""", """if (guard)
        {
            il.Emit(OpCodes.Ldloc, j);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Bgt, exhausted);
        }""")
    change("""il.MarkLabel(inner);
        Load(i);""", """il.MarkLabel(inner);
        if (!batch) Increment(tested);
        if (hoist) il.Emit(OpCodes.Ldloc, left!);
        else Load(i);""")
    for match in ("false", "true"):
        call = f"ChargeRow({match});"
        change(call, "if (batch) " + call)
    return source


def compile_project(project, output):
    feed = OUT / "feed"
    feed.mkdir(parents=True, exist_ok=True)
    subprocess.run(["dotnet", "build", project, "-c", "Release", "-m:2", "--source", feed,
                    "--artifacts-path", output, "-v:q"], cwd=run.ROOT, check=True,
                   env=os.environ | {"DOTNET_PROCESSOR_COUNT": "2"})
    run.DLL = output / "bin/QueensDiagnosis/release/QueensDiagnosis.dll"


def build():
    src = OUT / "src"
    for folder in (SOURCE.parent, Path("Benchmarks/QueensDiagnosis")):
        (src / folder).mkdir(parents=True, exist_ok=True)
        for file in (run.ROOT / folder).glob("*.cs*"):
            if file.suffix not in (".cs", ".csproj"):
                continue
            shutil.copyfile(file, src / folder / file.name)
    project = src / SOURCE.parent / "Library.csproj"
    relative = Path(os.path.relpath(run.ROOT / SOURCE.parent, project.parent)).as_posix()
    project.write_text(project.read_text().replace('Include="..', f'Include="{relative}/..'))
    (src / SOURCE).write_text(controls((run.ROOT / SOURCE).read_text()))
    compile_project(src / "Benchmarks/QueensDiagnosis", OUT / "build")


def check():
    # Compare the full emitted assembly with the unmodified compiler.
    rules = ("Repeated", "Attacks", "Offset")
    compile_project(run.HERE, OUT / "original")
    original = {rule: run.managed(4, rule, 1) for rule in rules}
    build()
    rows = []
    for rule in rules:
        seen = {}
        for mask in range(8):
            for n in (1, 3, 4, 7):
                row = run.managed(n, rule, 1, correctness_only=True, SCAN_MASK=str(mask))
                run.require(row["pairIl"] == original[rule]["pairIl"], "predicate changed")
                run.require(seen.setdefault(mask, row["sha256"]) == row["sha256"], "layout changed")
                rows.append(dict(mask=mask, **row))
        run.require(len(set(seen.values())) == 8, "expected eight distinct layouts")
        run.require(original[rule]["sha256"] in (seen[5], seen[7]), "production mismatch")
    paths = [run.ROOT / SOURCE, OUT / "src" / SOURCE, run.HERE / "Program.cs",
             run.HERE / "Variants.msf", run.HERE.parent / "Queens/Rules/Queens.msf",
             Path(__file__).resolve(), run.HERE / "run.py"]
    evidence = dict(original=original, rows=rows, sdk=run.execute(["dotnet", "--version"]).strip(),
                    platform=platform.platform(), tiering=False, workers=1,
                    hashes={str(p.relative_to(run.ROOT)): run.digest(p) for p in paths})
    (OUT / "checks.json").write_text(json.dumps(evidence, indent=2) + "\n")
    print(f"{len(rows)} checked cases and three original assemblies")


def probe(mask, variant):
    path = OUT / f"{variant}-{mask}.txt"
    path.write_text("")
    row = run.managed(7, variant, 1, SCAN_MASK=str(mask),
                      DOTNET_JitDisasm="Monad.Generated.PrefixSearch:Visit",
                      DOTNET_JitDisasmDiffable="1", DOTNET_JitStdOutFile=str(path))
    run.require("Total bytes of code" in path.read_text(), "missing JIT dump")
    return dict(mask=mask, file=path.name, digest=run.digest(path), **row)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rule", choices=["Repeated", "Offset", "Attacks", "check"])
    parser.add_argument("--rounds", type=int, default=5, choices=range(1, 31))
    parser.add_argument("--pairs", type=int, default=1, choices=range(1, 6))
    parser.add_argument("--masks", nargs="+", type=int, choices=range(8), default=ORDER)
    args = parser.parse_args()
    if args.rule == "check":
        return check()
    masks = args.masks
    run.require(len(set(masks)) == len(masks), "duplicate masks")
    build()
    n = 9 if args.rule == "Repeated" else 12
    probes = [probe(m, args.rule) for m in masks]
    run.require(len({p["pairIl"] for p in probes}) == 1, "predicate changed")
    run.require(len({p["sha256"] for p in probes}) == len(masks), "duplicate layouts")
    rows = []
    for index in range(args.pairs):
        start = index % len(masks)
        order = masks[start:] + masks[:start]
        for sequence in (order, order[::-1]):
            for mask in sequence:
                row = run.managed(n, args.rule, args.rounds, SCAN_MASK=str(mask))
                run.require(row["sha256"] == probes[masks.index(mask)]["sha256"], "layout changed")
                rows.append(dict(mask=mask, **row))
                print(args.rule, mask, row["visitIl"], row["sha256"][:9],
                      round(row["medianMs"]["cil"], 3), flush=True)
    medians = {m: statistics.median(row["medianMs"]["cil"] for row in rows if row["mask"] == m)
               for m in masks}
    report = dict(machine=platform.machine(), source=run.digest(run.ROOT / SOURCE),
                  arguments=vars(args), probes=probes, rows=rows, medianMs=medians)
    (OUT / f"{args.rule}.json").write_text(json.dumps(report, indent=2) + "\n")
    print(medians)


if __name__ == "__main__":
    main()
