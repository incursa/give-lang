# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Author map documents with Python alone. Build and run only the standalone reader."""
import argparse
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "tmp/map-checks"


def step(slot, form, name, kind, inputs=(), *, effect="pure", literal=None, guards=()):
    return {"previous": None, "activity": {
        "id": slot, "form": form, "name": name, "type": kind, "inputs": inputs,
        "guards": guards, "after": [], "effect": effect, "resource": None, "literal": literal}}


def document(source, target, steps):
    plan = {"result": len(steps), "roots": [len(steps)], "steps": steps}
    body = {"schema": "monad.computation.v1", "exports": [{"name": "Item", "plan": plan}]}
    return {"schema": "monad.map.v1", "order": "input", "input": source, "output": target, "item": body}


def author():
    arg = step(1, "argument", "Parameter", "int", literal=0)
    keep = document("int", "int", [arg, step(2, "apply", "Fclones.Rules.Keep", "int", [1])])
    digest = document("Candidate", "bytes", [
        step(1, "argument", "Parameter", "Candidate", literal=0),
        step(2, "apply", "Fclones.Digest", "bytes", [1], effect="read")])
    # Express the same n >= 2 decision without a Keep callback.
    closed = document("int", "int", [
        arg, step(2, "constant", "Const", "int", literal=2),
        step(3, "apply", "Less", "int", [1, 2]),
        step(4, "constant", "Const", "int", literal=0, guards=[3]),
        step(5, "constant", "Const", "int", literal=1, guards=[-3]),
        step(6, "select", "Select", "int", [3, 4, 5])])
    OUT.mkdir(parents=True, exist_ok=True)
    for name, doc in [("keep", keep), ("digest", digest), ("closed", closed)]:
        (OUT / f"{name}.json").write_text(json.dumps(doc, indent=2), encoding="utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    choice = parser.add_mutually_exclusive_group()
    choice.add_argument("--author-only", action="store_true", help="Write three examples using only Python")
    choice.add_argument("--compare-keep", type=Path, help="Compare the independent body to CLI plan JSON")
    args = parser.parse_args()
    author()
    if args.author_only:
        print("Wrote tmp/map-checks/{digest,keep,closed}.json")
        return
    if args.compare_keep:
        exported = json.loads(args.compare_keep.read_text(encoding="utf-8"))["exports"]
        [keep] = [e["plan"] for e in exported if e["name"] == "Keep"]
        closed = json.loads((OUT / "closed.json").read_text(encoding="utf-8"))
        if closed["item"]["exports"][0]["plan"] != keep:
            raise RuntimeError("Compiler and Python Keep graphs differ")
        print("PASS independently authored Keep graph matches CLI export")
    subprocess.run(["dotnet", "build", "Experiments/MapChecks", "-c", "Release", "-m:2",
                    "--artifacts-path", OUT / "build"], check=True, cwd=ROOT, timeout=120)
    folder = OUT / "build/bin/MapChecks/release"
    expected = {"Monad.MapExecution", "Monad.Runtime", "Monad.Computation", "MapChecks"}
    if {p.stem for p in folder.glob("*.dll")} != expected:
        raise RuntimeError("Unexpected map host dependencies")
    host = ["dotnet", folder / "MapChecks.dll"]
    subprocess.run(host, cwd=OUT, check=True, timeout=30)
    for rule in ["keep.json", "closed.json"]:
        groups = subprocess.check_output([*host, rule, "digest.json"], cwd=OUT, timeout=30)
        if json.loads(groups) != [[0, 2], [3, 4]]:
            raise RuntimeError(f"Unexpected groups for {rule}: {groups!r}")
    print("PASS Python-authored pure and read bindings, closed Keep graph, ordered groups, standalone DLLs")


if __name__ == "__main__":
    main()
