# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare two complete FastId implementations with the same pinned .NET cases."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

from compare import PARTS, ROOT, SOURCE, oracle, project, require, run, serve


def record_cases(cases):
    # The oracle keeps the first colon between the signed ID and display spelling.
    # Preserve everything after it, including whitespace. Never split on lines.
    routes = {"Migration.Lookup": "Incursa.Ids.TryParse", "Migration.DecodeId": "Incursa.Ids.TryDecode"}
    for case in cases:
        if case["entry"] not in routes:
            continue
        spelling = case["value"]
        ok = spelling != "invalid"
        value, encoded = spelling.split(":", 1) if ok else ("0", "0")
        fields = dict(ok=ok, value=value, encoded=encoded)
        yield dict(entry=routes[case["entry"]], args=case["args"], value=dict(type="ParsedId", fields=fields))


def inspector_cases(cases):
    results = {(c["entry"], c["args"][0]): c["value"] for c in cases}
    for (entry, value), code in results.items():
        if entry == "Incursa.Ids.Encode":
            parsed = results["Migration.Lookup", code].split(":")[0]
            exact = results["Migration.DecodeId", code].split(":")[0]
            require(exact == value, (value, code, exact))
            yield [value, f"ID {value}, encoded {code}, TryParse {parsed}, TryDecode {exact}"]


def count_lines(path):
    return sum(bool(s.strip()) and not s.lstrip().startswith("//") for s in path.read_text().splitlines())


def exercise(root, folder, cases, modern, publish=False):
    directory = SOURCE / "primitives" if modern else SOURCE
    parts = [directory / (name + ".gv") for name in PARTS]
    client = SOURCE / "Api.gv"
    library = root / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
    tool = root / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
    host = root / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
    folder.mkdir()
    print("Testing", directory, flush=True)

    def test(plan, rows):
        for mode in (True, False):
            serve(plan, rows, mode, command=("dotnet", host, "--serve"))

    def package(name, profile, rows, *args):
        plan, listing, compact, restored = [folder / (name + ext) for ext in
                                           (".json", ".gasm", ".gmb", ".restored.json")]
        plan.write_bytes(run("dotnet", library, "package", *args))
        for a, b in ((plan, listing), (listing, compact), (compact, restored)):
            run("dotnet", tool, "primitives" if modern else profile, a, b)
        require(plan.read_bytes() == restored.read_bytes(), f"{name} changed in model round trip")
        test(restored, rows)
        body = json.loads(plan.read_bytes())
        slots = casts = literal_chars = 0
        for unit in body["bodies"]:
            for export in unit["exports"]:
                steps = {s["activity"]["id"]: s["activity"] for s in export["plan"]["steps"]}
                slots += len(steps)
                for op in steps.values():
                    if op["name"] == "CastChecked":
                        casts += 1
                        if op["type"] == "char" and steps[op["inputs"][0]]["name"] == "Const":
                            literal_chars += 1
        return dict(exports=body["exports"], slots=slots, casts=casts, constant_to_char=literal_chars,
                    json=plan.stat().st_size, listing=listing.stat().st_size, compact=compact.stat().st_size)

    full = package("full", "blocks", cases, *parts, client)
    records = package("records", "records", list(record_cases(cases)),
                      "--record-entry", "Incursa.Ids.TryParse", "--record-entry", "Incursa.Ids.TryDecode", *parts)
    for path in parts + [SOURCE / "Inspect.gv", SOURCE / "Bits.gv"]:
        project(folder / path.name, path.read_text())
    module = folder / "ids.json"
    module.write_bytes(run("dotnet", library, "pack", "Incursa.Ids", *(folder / p.name for p in parts)))
    pin = sha256(module.read_bytes()).hexdigest()
    pinned = folder / "pinned.json"
    pinned.write_bytes(run("dotnet", library, "package", "--module", module, pin, client))
    test(pinned, [c for c in cases if c["entry"].startswith("Migration.")])
    for name in ("Inspect", "Bits"):
        linked = folder / (name + ".json")
        linked.write_bytes(run("dotnet", library, "link", module, pin, folder / (name + ".gv")))
    checks = json.dumps(list(inspector_cases(cases))).encode()
    print(run("node", root / "Experiments/FastId/inspect.cjs", folder / "Inspect.json", data=checks).decode().strip())
    # The old shuffle keeps its ABI. The two indexed operations in the
    # second version must be visible in the checked deployment schedule.
    plan = folder / "Bits.json"
    probe = json.loads(run("dotnet", library, "explain-plan", plan))
    schema = "give.numeric.v2" if modern else "give.numeric.v1"
    require(probe["api"]["schema"] == schema, probe["api"])
    if modern:
        checks = {row["operation"] for row in probe["numeric"]["checks"] if not row["proven"]}
        require({"BitAt", "WithBit"} <= checks, checks)
    if publish:
        sys.path.insert(0, str(root / "Experiments/NumericHost"))
        try:
            from check import deploy
        finally:
            sys.path.pop(0)
        rows = [(c["args"][0], "0," + c["value"]) for c in cases if c["entry"] == "Incursa.Ids.Shuffle"]
        require(len(rows) == 388, len(rows))
        deploy(folder, plan, rows, ["long"], True, schema)
    lines = {p.stem: count_lines(p) for p in parts}
    return dict(lines=lines, total=sum(lines.values()), full=full, records=records,
                numeric=schema)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    parser.add_argument("--compiler", type=Path, default=ROOT, help="Give checkout with the primitive profile")
    parser.add_argument("--deploy", action="store_true", help="Run both shuffles in JIT, Wasm and Native AOT")
    opts = parser.parse_args()
    root = opts.compiler.resolve()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        subprocess.run(["dotnet", "build", root / "Experiments" / name, "-c", "Release", "-v:q"],
                       cwd=root, check=True, timeout=180)
    with TemporaryDirectory() as temp:
        d = Path(temp)
        cases = oracle(d / "oracle", opts.types.resolve())
        old = exercise(root, d / "original", cases, False, opts.deploy)
        new = exercise(root, d / "rewrite", cases, True, opts.deploy)
        for form in ("full", "records"):
            require(old[form]["exports"] == new[form]["exports"], f"Changed {form} exports")
        print(json.dumps(dict(original=old, rewrite=new), indent=2))


if __name__ == "__main__":
    main()
