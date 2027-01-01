# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check inferred Give predicates against an independent JS model on the FastId Digit root.

Requires Python 3, .NET 10 and Node. Run with --evidence pointing to a new directory.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re

import frozen
from compare import ROOT, project, require, run
from dictionary import ENCODING, ENCODING_PIN, column, roundtrip
from library import DLL, pin
from seventh import digit_cases, reject
from shared import DIGIT, both
from specialize import HASH_PIN, inventory

EXAMPLES = ROOT / "examples/collections/predicates"
PREDICATES = EXAMPLES / "Predicates.gv"
IMPORTED = EXAMPLES / "ImportedOrdinals.gv"

# Node receives only the qualified theorem name. The comparison includes
# parameter and binder names, premise order, the inferred step and direction.
JS = """
const variable = (name, type = "int") => ({op:"Var", type, args:[], name});
const term = (op, type, ...args) => ({op, type, args});
const c = variable("c", "int[]"), i = variable("i");
const at = j => term("Eq", "bool", term("ColumnGet.int", "int", c, j), j);
const rows = {...term("ForAll", "bool", c, at(variable("j"))), name:"j"};
const theorem = {
    name: process.argv[1],
    parameters:[{name:"c", type:"int[]"}, {name:"i", type:"int"}],
    premises:[rows, term("InBounds", "bool", c, i)], conclusion:at(i),
    steps:[{kind:"Instantiate", references:[0, 1], arguments:[i]}], rewrite:"forward"
};
process.stdout.write(JSON.stringify({schema:"give.theorems.v1", theorems:[theorem]}));
"""


def options(files):
    return ["--specialize", *(arg for file in files for arg in ("--proofs", file))]


def change(folder, name, source, old, new):
    text = source.read_text()
    require(text.count(old) == 1, f"Review {name} edit")
    file = folder / (name + ".gv")
    project(file, text.replace(old, new))
    return file


def proofs(folder, modules, expected):
    wires = {}
    for label, namespace, files in (
            ("colocated", "Give.Collections", [EXAMPLES / "Colocated.gv"]),
            ("imported", "Give.Indices", [PREDICATES, IMPORTED])):
        wire = run("node", "-e", JS, namespace + ".OrdinalRead")
        model = folder / (label + ".json")
        model.write_bytes(wire)
        require(run("dotnet", DLL, "proofs", *files) == wire, label + " differs from JS")
        for route in (files, [model]):
            data = frozen.package(modules, [DIGIT], frozen.CLIENT, options=options(route))
            require(data == expected, label + " executable differs across routes")
        wires[label] = dict(bytes=len(wire), sha256=sha256(wire).hexdigest())
        print("PASS", label, wires[label])
    return wires


def edits(folder, modules, expected):
    helper, law = PREDICATES, IMPORTED
    for old, new in (("ForAll", "EveryIndex"), ("InBounds", "HasRow")):
        helper = change(folder, "Helpers", helper, old, new)
        law = change(folder, "Law", law, old, new)
    helper = change(folder, "Reordered", helper, "i >= 0 && i < Count(values)", "i < Count(values) && i >= 0")
    require(run("dotnet", DLL, "proofs", law, helper) == (folder / "imported.json").read_bytes(),
            "Renaming predicates or reordering valid guards changed inference")
    require(frozen.package(modules, [DIGIT], frozen.CLIENT, options=options([law, helper])) == expected,
            "Renamed helper changed decoder")

    bad = change(folder, "Inclusive", PREDICATES, "i < Count", "i <= Count")
    opaque = change(folder, "Opaque", PREDICATES, "i >= 0 && i < Count(values)", "true")
    repeated = change(folder, "Repeated", PREDICATES, "predicate(j)", "predicate(0)")
    wrong = change(folder, "Unproved", IMPORTED, "c[i] == i", "c[i] == i + i")
    for inputs in ([bad, IMPORTED], [opaque, IMPORTED], [repeated, IMPORTED], [PREDICATES, wrong]):
        for form in modules:
            reject("GV2115", *options(inputs), "--entry", DIGIT, *form, frozen.CLIENT)
    print("PASS changed guards, opaque true, repeated index and unproved conclusion rejected")

    # A valid old theorem is reusable. Its row premise must be checked again.
    client = change(folder, "Edited", frozen.CLIENT, "key), position);",
                    "key), if (key == 'Z') { 42 } else { position });")
    baseline = frozen.package(modules, [DIGIT], client, options=options([]))
    for inputs in ([PREDICATES, IMPORTED], [folder / "imported.json"]):
        require(frozen.package(modules, [DIGIT], client, options=options(inputs)) == baseline,
                "Stale ordinal premise changed a non-ordinal lookup")
    path, _ = roundtrip(folder, "edited", baseline)
    frozen.zero(path, [dict(args=["Z"], value="42"), dict(args=["U"], value="-1")])
    return bad


def pins(folder, bad):
    # Prove that the modified helper has different ordinary behavior, even
    # though both versions export the same signature. Crossed pins must fail.
    entry = "Shipping.ValidRow"
    consumer = EXAMPLES / "RateChecks.gv"
    hashes = []
    for label, source, upper in (("strict", PREDICATES, False), ("inclusive", bad, True)):
        here = folder / label
        here.mkdir()
        module = pin(here, {"Give.Predicates": [source]})
        data = frozen.package(([source], module), [entry], consumer)
        path, _ = roundtrip(here, "rows", data)
        both(path, [dict(entry=entry, args=[str(i)], value=value)
                    for i, value in ((-1, False), (2, True), (3, upper))])
        hashes.append(module)
    first, second = hashes
    require(first[2] != second[2], "Helper edit did not change module pin")
    for a, b in ((first, second), (second, first)):
        reject("incorrect SHA-256 pin", "--entry", entry, *a[:2], b[2], consumer)
    return [first[2], second[2]]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--evidence", required=True, type=Path)
    folder = parser.parse_args().evidence.resolve()
    folder.mkdir(parents=True)
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    packed = pin(folder, {"FrozenCollections": [frozen.LIBRARY], "Incursa.Encoding": [ENCODING]})
    require(packed[2::3] == [HASH_PIN, ENCODING_PIN], "Review application module pins")
    modules = ([frozen.LIBRARY, ENCODING], packed)
    keys, = re.findall(r'return "([0-9A-Z]+)"', ENCODING.read_text())
    payloads = {column("int", range(len(keys))): "values", column("int", frozen.offsets(keys)): "offsets"}
    result = {}
    for label, files, roles in (("before", [], ["offsets", "values"]), ("after", [IMPORTED, PREDICATES], ["offsets"])):
        data = frozen.package(modules, [DIGIT], frozen.CLIENT, options=options(files))
        path, compact = roundtrip(folder, label, data)
        info = inventory(data, payloads)
        info["compactBytes"] = compact
        require(sorted(c["role"] for c in info["columns"]) == roles, info["columns"])
        require(info["columnBytes"] == (388 if not files else 216), info["columnBytes"])
        require(len(info["bodies"]) == 4 and len(info["accesses"]) == len(roles) and
                all(a["operation"] == "ColumnGet.int" and a["guards"] for a in info["accesses"]), info["accesses"])
        frozen.zero(path, list(digit_cases(keys)))
        result[label] = info
    require(result["before"]["bodies"].keys() == result["after"]["bodies"].keys(), "Retained proof helpers")
    expected = (folder / "after.json").read_bytes()
    result["wires"] = proofs(folder, modules, expected)
    bad = edits(folder, modules, expected)
    result["helperPins"] = pins(folder, bad)
    (folder / "report.json").write_text(json.dumps(result, sort_keys=True, indent=2) + "\n")
    print("PASS", folder / "report.json")


if __name__ == "__main__":
    main()
