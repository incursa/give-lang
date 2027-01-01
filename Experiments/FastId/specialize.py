# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Measure the serialized FastId decoder before and after ordinary call specialization."""
import argparse
from base64 import b64decode, b64encode
from collections import Counter
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

import frozen
from compare import ROOT, SOURCE, oracle, project, require, run
from dictionary import CODEC, ENCODING, ENCODING_PIN, column, fixtures, roundtrip
from library import HOST, LIB, LIBRARIES, check_visits, pin
from rewrite import record_cases
from seventh import PREFIX, SAMPLE, digit_cases
from shared import DIGIT, both

SYMBOL = PREFIX + "SymbolAt"
# The selected Digit package from 4aa68a7, including its guarded sparse fallback.
DIRECT_PIN = "90ef43b9f83a58501795309cc39c210edbd4971b604e4df6da3bacca708d4a74"
HASH_PIN = "7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59"
BASELINE = "ba8b194345921c21254c86634e45103d8dd10890bbb08165553ceddee49caf62"


def plans(model):
    for document in model["bodies"]:
        for entry in document["exports"]:
            yield entry["name"], [s["activity"] for s in entry["plan"]["steps"]]


def inventory(data, payloads):
    # Count physical occurrences, including guarded, uncalled and duplicate storage.
    model = json.loads(data)
    columns, bodies, accesses = [], {}, []
    for name, steps in plans(model):
        require(name not in bodies, f"Duplicate body {name}")
        bodies[name] = dict(activities=len(steps), guarded=sum(bool(a["guards"]) for a in steps),
                            operations=dict(Counter(a["name"] for a in steps)))
        for a in steps:
            if a["name"] == "Bytes":
                raw = b64decode(a["bytes"], validate=True)
                columns.append(dict(body=name, slot=a["id"], role=payloads.get(raw, "other"),
                                    bytes=len(raw), sha256=sha256(raw).hexdigest()))
            if a["name"].startswith(("Iterate.", "Column")):
                accesses.append(dict(body=name, slot=a["id"], operation=a["name"], guards=a["guards"]))
    return dict(roots=model["exports"], sha256=sha256(data).hexdigest(), jsonBytes=len(data),
                activities=sum(b["activities"] for b in bodies.values()), bodies=bodies, accesses=accesses,
                columnBytes=sum(c["bytes"] for c in columns), columns=columns)


def report(label, info):
    names = ", ".join(f"{n} ({b['activities']})" for n, b in info["bodies"].items())
    storage = ", ".join(f"{c['role']} ({c['bytes']})" for c in info["columns"])
    loops = [a for a in info["accesses"] if a["operation"].startswith("Iterate.")]
    print(label, "activities", info["activities"], "JSON / GMB bytes", info["jsonBytes"], info["compactBytes"])
    print("  bodies", names)
    print("  column bytes", info["columnBytes"], storage)
    print("  serialized loop calls", len(loops), "guarded", sum(bool(a["guards"]) for a in loops), flush=True)


def enumerate_keys(path, keys):
    # Use every index and both invalid neighbors. The exported type is char.
    requests = [dict(id=str(i), entry=SYMBOL, args=[str(i)]) for i in range(-1, len(keys) + 1)]
    payload = b"".join(json.dumps(r).encode() + b"\n" for r in requests)
    for mode in (["--checked"], ["--workers", "4"]):
        pending = {r["id"] for r in requests}
        for line in run("dotnet", HOST, "--serve", path, *mode, "--iteration-limit", "0", data=payload).splitlines():
            row = json.loads(line)
            pending.remove(row["id"])
            i = int(row["id"])
            valid = 0 <= i < len(keys)
            require(row == dict(id=str(i), value=keys[i] if valid else None, failure=None if valid else "Bounds",
                                calls=[], publication=None), row)
        require(not pending, "Missing enumeration results")
    print("PASS", path.name, "32 keys and both bounds in both modes")


def probe(folder, data, keys):
    # Confirm that both retained int columns are still read. Locate by the
    # complete independent encoding, without relying on a helper name or slot.
    offsets = frozen.offsets(keys)
    for name, cells, last, result in (("offsets", offsets, 1, "0"), ("values", range(32), 42, "42")):
        model = json.loads(data)
        original = column("int", cells)
        literal, = [a for _, steps in plans(model) for a in steps
                    if a["name"] == "Bytes" and b64decode(a["bytes"], validate=True) == original]
        literal["bytes"] = b64encode(column("int", [*cells[:-1], last])).decode()
        path = folder / (name + ".json")
        path.write_text(json.dumps(model, separators=(",", ":")))
        frozen.zero(path, [dict(args=["Z"], value=result), dict(args=["U"], value="-1")])


def check(folder, dependencies, keys, baseline_only, variant=False):
    payloads = {column("char", list(map(ord, keys))): "keys", column("int", range(32)): "values",
                column("int", frozen.offsets(keys)): "offsets"}
    augmented = folder / "Alphabet.gv"
    project(augmented, frozen.CLIENT.read_text() + """
public char SymbolAt(int i) { return FrozenKeyAt<char,int>(Positions, i); }
""")
    results = {}
    prefix = "hash-" if variant else ""
    for optimized in ([False] if baseline_only else [False, True]):
        options = ["--specialize"] if optimized else []
        for kind, roots in (("digit", [DIGIT]), ("combined", [DIGIT, SYMBOL]), ("keys", [SYMBOL])):
            label = prefix + ("specialized-" if optimized else "ordinary-") + kind
            source = frozen.CLIENT if kind == "digit" else augmented
            data = frozen.package(dependencies, roots, source, options=options)
            if kind == "digit":
                require(frozen.package(dependencies, roots, augmented, options=options) == data,
                        "An unselected enumeration entry changed Digit")
            path, compact = roundtrip(folder, label, data)
            info = inventory(data, payloads)
            info["compactBytes"] = compact
            results[label] = info
            report(label, info)
            if DIGIT in roots:
                frozen.zero(path, list(digit_cases(keys)))
            if SYMBOL in roots:
                enumerate_keys(path, keys)
            roles = sorted(c["role"] for c in info["columns"])
            if not optimized:
                require(roles == ["keys", "offsets", "values"], (label, roles))
                if kind == "digit":
                    calls = [a for a in info["accesses"] if a["operation"].startswith("Iterate.")]
                    require(len(calls) == (2 if variant else 1) and all(a["guards"] for a in calls),
                            "Expected guarded fallback calls")
                    if not variant:
                        require(info["sha256"] == BASELINE and info["activities"] == 96 and info["columnBytes"] == 560,
                                "Ordinary decoder changed from the 4aa68a7 control")
                    frozen.index_probe(folder, data, keys)
                continue
            wanted = {"digit": ["offsets", "values"], "combined": ["keys", "offsets", "values"], "keys": ["keys"]}
            require(roles == wanted[kind], (label, roles))
            require(info["activities"] < results[prefix + "ordinary-" + kind]["activities"], f"{label} did not shrink")
            operations = {op for body in info["bodies"].values() for op in body["operations"]}
            require(not any(op.startswith("Iterate.") for op in operations) and
                    operations.isdisjoint({"IterationResult", "BlockResult"}), "Residual scan or hash body")
            if kind == "digit":
                require(operations.isdisjoint({"ColumnGet.char", "ColumnCount.char"}), "Residual key access")
                probe(folder, data, keys)
    return results


def services(folder, dependencies, types, baseline_only):
    # Run the same corpus on both packages. The original and hash libraries
    # have different unspecialized loop counts, checked separately above.
    if types:
        cases = oracle(folder / "oracle", types.resolve())
        digits = run("dotnet", folder / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        records = list(record_cases(cases)) + list(record_cases(json.loads(line) for line in digits.splitlines()))
        require((len(cases), len(records)) == (4609, 3888), "Unexpected oracle corpus")
    else:
        cases = list(fixtures()) + [dict(entry="Migration.DecodeId", args=[" FZZZZZZZZZZZZ"], value="invalid")]
        records = list(record_cases(cases))
    modules = ([*dependencies[0], *(p for group in LIBRARIES.values() for p in group)],
               [*dependencies[1], *pin(folder, LIBRARIES)])
    app = [CODEC, SAMPLE / "Parse.gv", frozen.CLIENT, LIB / "Generation.gv"]
    for name, rows, record, parts in (("full", cases, False, [*app, SOURCE / "Api.gv"]),
                                      ("records", records, True, app)):
        roots = sorted({row["entry"] for row in rows})
        for optimized in ([False] if baseline_only else [False, True]):
            options = ["--specialize"] if optimized else []
            data = frozen.package(modules, roots, *parts, options=options, record=record)
            label = ("specialized-" if optimized else "ordinary-") + name
            path, _ = roundtrip(folder, label, data)
            both(path, rows)
            if record:
                check_visits(path, rows, search=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline-only", action="store_true", help="record the ordinary compiler control")
    parser.add_argument("--report", type=Path, help="write the inventories to a new JSON file")
    parser.add_argument("--hash-library", type=Path, help="also check a second library with a hash fallback")
    parser.add_argument("--types", type=Path, help="use the pinned C# oracle for the service cases")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'return "([0-9A-Z]+)"', ENCODING.read_text())
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-specialize-") as tmp:
        folder = Path(tmp)
        library = ROOT / "Experiments/DictionaryExamples/Direct.gv"
        modules = pin(folder, {"FrozenCollections": [library], "Incursa.Encoding": [ENCODING]})
        require(modules[2::3] == [DIRECT_PIN, ENCODING_PIN], "Unexpected frozen library or alphabet pin")
        dependencies = ([library, ENCODING], modules)
        results = check(folder, dependencies, keys, args.baseline_only)
        alternative = args.hash_library or frozen.LIBRARY
        variant = folder / "hash"
        variant.mkdir()
        source = variant / "Alternative.gv"
        project(source, alternative.read_text())
        packed = pin(variant, {"FrozenCollections": [source]})
        require(packed[2] == HASH_PIN, f"Review hash library pin {packed[2]}")
        dependencies = ([source, ENCODING], [*packed, *modules[3:]])
        results.update(check(variant, dependencies, keys, args.baseline_only, variant=True))
        if not args.baseline_only:
            for label in ("specialized-digit", "specialized-combined", "specialized-keys"):
                require(results[label]["sha256"] == results["hash-" + label]["sha256"],
                        f"Different specialized packages for {label}")
        services(folder, dependencies, args.types, args.baseline_only)
        if args.report:
            with args.report.open("x") as stream:
                json.dump(results, stream, indent=2, sort_keys=True)
                stream.write("\n")


if __name__ == "__main__":
    main()
