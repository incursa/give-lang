# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check Give theorem and proof model parity for Digit against the pinned C# oracle.

python3 -B Experiments/FastId/proofs.py --types ../types --evidence tmp/digit-proof
Use a fresh output directory. Logical checked work is descriptive, not a quota equivalence claim.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory
from xml.sax.saxutils import quoteattr

import frozen
from compare import REV, ROOT, SOURCE, oracle, project, require, run
from dictionary import CODEC, ENCODING, ENCODING_PIN, column, roundtrip
from library import DLL, HOST, LIB, LIBRARIES, check_visits, pin
from rewrite import record_cases
from seventh import PREFIX, SAMPLE, digit_cases, reject
from shared import DIGIT, both
from specialize import BASELINE, DIRECT_PIN, HASH_PIN, inventory, report

PROOF = ROOT / "examples/collections/Ordinals.gv"
PREDICATES = PROOF.parent / "predicates/Predicates.gv"
STAGES = ("ordinary", "specialized", "proved")
HASH_BASE = "2830cc0170713780f56edf92461c5a5b69bf807abd9f6731793700c37c213a9e"
SPECIALIZED = "ff33dbc0987507117eee4c9f143d0e3b348e0e0e645352be61da927164c51405"
VALUE = PREFIX + "ValueAt"


def build_meter(folder):
    # RequestHost does not expose logical data debits. Use the checked runner on
    # the same reloaded bytes, with a fresh meter per scalar and no host grants.
    ref = ROOT / "Experiments/MapExecution/Monad.MapExecution.csproj"
    (folder / "Meter.csproj").write_text(f"""<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType></PropertyGroup>
  <ItemGroup><ProjectReference Include={quoteattr(str(ref))} /></ItemGroup>
</Project>
""")
    (folder / "Program.cs").write_text("""using System;
using System.IO;
using System.Text;
using System.Text.Json;
using Monad.Computation;
using Monad.MapExecution;
var p = EntryPackage.Read(File.ReadAllBytes(args[0]));
var entry = new EntryRunner(p.Link([args[1]], [])[args[1]], (_, _) => throw new Exception("host"));
foreach (int scalar in JsonSerializer.Deserialize<int[]>(Console.ReadLine()))
{
    var meter = new CheckedWorkMeter(new(1 << 20, 0, 8 << 20));
    var result = entry.RunChecked([new Rune(scalar)], default, new(0), meter);
    var w = meter.Used;
    Console.WriteLine(JsonSerializer.Serialize(new {scalar, result, slots = w.Slots, visits = w.Iterations,
        logicalBytes = w.DataBytes, peakBytes = meter.DataPeak, outputBytes = meter.OutputUsed}));
}
""")
    run("dotnet", "build", folder, "-c", "Release", "-v:q")
    return folder / "bin/Release/net10.0/Meter.dll"


def checked_work(meter, path, rows):
    scalars = [ord(row["args"][0]) for row in rows]
    lines = run("dotnet", meter, path, DIGIT, data=json.dumps(scalars).encode()).splitlines()
    work = [json.loads(line) for line in lines]
    require([w["scalar"] for w in work] == scalars, "Missing checked work samples")
    for w, row in zip(work, rows):
        require(w["visits"] == 0 and str(w["result"]) == row["value"], w)
    return work


def payloads(keys, last_value=31, last_offset=32):
    return {column("char", list(map(ord, keys))): "keys",
            column("int", [*range(31), last_value]): "values",
            column("int", [*frozen.offsets(keys)[:-1], last_offset]): "offsets"}


def capture(folder, label, data, expected, roles):
    path, compact = roundtrip(folder, label, data)
    info = inventory(data, expected)
    info["compactBytes"] = compact
    report(label, info)
    require(sorted(c["role"] for c in info["columns"]) == sorted(roles), (label, info["columns"]))
    return path, info


def package(dependencies, roots, *sources, stage, proofs, record=False, budget=False):
    # Cross source and sealed dependencies with theorem source and neutral model.
    # Byte identity lets the same replay check every route.
    builds = []
    for files in proofs if stage == "proved" else [()]:
        options = [] if stage == "ordinary" else ["--specialize"]
        for file in files:
            options.extend(["--proofs", file])
        if budget:
            for form in dependencies:
                reject("GV2080", *options, "--const-iterations", str(frozen.BUILD_VISITS - 1),
                       "--entry", DIGIT, *form, *sources)
            options.extend(["--const-iterations", str(frozen.BUILD_VISITS)])
        builds.append(frozen.package(dependencies, roots, *sources, options=options, record=record))
    require(all(model == builds[0] for model in builds), f"Proof input changed executable for {roots}")
    return builds[0]


def decoder(folder, dependencies, keys, meter, original, proofs):
    rows = list(digit_cases(keys))
    result = {}
    for stage in STAGES:
        data = package(dependencies, [DIGIT], frozen.CLIENT, stage=stage, proofs=proofs, budget=True)
        roles = {"ordinary": ["keys", "values", "offsets"], "specialized": ["values", "offsets"],
                 "proved": ["offsets"]}[stage]
        path, info = capture(folder, stage, data, payloads(keys), roles)
        require(info["columnBytes"] == {"ordinary": 560, "specialized": 388, "proved": 216}[stage],
                "Unexpected column size")
        if stage == "ordinary":
            require(info["sha256"] == (BASELINE if original else HASH_BASE), "Ordinary control changed")
        else:
            if stage == "specialized":
                require(info["sha256"] == SPECIALIZED, "No-proof control changed")
            accesses = info["accesses"]
            require(len(accesses) == len(roles) and
                    all(a["operation"] == "ColumnGet.int" and a["guards"] for a in accesses),
                    (stage, accesses))
        frozen.zero(path, rows)
        if stage == "proved":
            before = result["specialized"]
            require(info["bodies"].keys() == before["bodies"].keys() and info["activities"] < before["activities"],
                    "Review retained bodies and operation counts")
        info["checkedWork"] = checked_work(meter, path, rows)
        result[stage] = info
    return result


def ordinal_wire():
    # Independent encoding of the published theorem. Neither input to the
    # package comparison comes from decoding the other's output.
    def var(name, kind="int"):
        return dict(op="Var", type=kind, args=[], name=name)

    def equation(index):
        read = dict(op="ColumnGet.int", type="int", args=[c, index])
        return dict(op="Eq", type="bool", args=[read, index])

    c, i = var("c", "int[]"), var("i")
    rows = dict(op="ForAll", type="bool", args=[c, equation(var("j"))], name="j")
    bound = dict(op="InBounds", type="bool", args=[c, i])
    step = dict(kind="Instantiate", references=[0, 1], arguments=[i])
    theorem = dict(name="Give.Collections.OrdinalRead",
                   parameters=[dict(name="c", type="int[]"), dict(name="i", type="int")],
                   premises=[rows, bound], conclusion=equation(i), steps=[step], rewrite="forward")
    return json.dumps(dict(schema="give.theorems.v1", theorems=[theorem]), separators=(",", ":")).encode()


def proof_inputs(folder):
    source = PROOF.read_bytes()
    (folder / PROOF.name).write_bytes(source)
    wire = ordinal_wire()
    model = folder / "Ordinals.json"
    model.write_bytes(wire)
    emitted = run("dotnet", DLL, "proofs", PROOF)
    require(emitted == wire, "Give proof model differs from the independent wire")
    require(PROOF.read_bytes() == source, "Theorem source changed during lowering")
    return (PROOF,), (model,)


def proof_controls(folder, dependencies, proved, model):
    # Vary theorem names, rewrite permission and the actual equation independently.
    text = PROOF.read_text()
    for label, body, expected in (
            ("Renamed", text.replace("Give.Collections", "Ledger").replace("OrdinalRead", "FindSerial"),
             sha256(proved).hexdigest()),
            ("Lemma", text.replace("rewrite forward;", ""), SPECIALIZED),
            ("Unrelated", PROOF.with_name("Progressions.gv").read_text(), SPECIALIZED)):
        file = folder / (label + ".gv")
        file.write_text(body)
        options = ["--specialize", "--proofs", file]
        if label == "Unrelated":
            options.extend(["--proofs", PREDICATES])
        data = frozen.package(dependencies, [DIGIT], frozen.CLIENT, options=options)
        require(sha256(data).hexdigest() == expected, f"Unexpected proof effect for {label}")

    wrong = json.loads(model.read_bytes())
    wrong["theorems"][0]["steps"][0]["references"] = [0, 0]
    extra = dict(json.loads(model.read_bytes()), trusted=True)
    for label, diagnostic, content in (
            ("FalseConclusion.gv", "GV2112", text.replace("c[i] == i", "c[i] == i + i")),
            ("BadCitation.gv", "GV2112", text.replace("Instantiate(0, i, 1)", "Instantiate(0, i, 0)")),
            ("FreeIndex.gv", "GV2111", text.replace("c[j] == j", "c[j] == other")),
            ("BadCitation.json", "Instantiate", json.dumps(wrong)),
            ("ExtraField.json", "Malformed theorem document", json.dumps(extra))):
        bad = folder / label
        bad.write_text(content)
        require(content != text, f"Edit no longer applies for {label}")
        for form in dependencies:
            reject(diagnostic, "--specialize", "--proofs", bad, "--entry", DIGIT, *form, frozen.CLIENT)
        print("PASS rejected", label, "with source and sealed imports")
    reject("--specialize --proofs", "--proofs", PROOF, "--entry", DIGIT, *dependencies[0], frozen.CLIENT)


def edited(folder, src, old, new):
    text = src.read_text()
    require(text.count(old) == 1, f"Review edit to {src.name}")
    target = folder / src.name
    project(target, text.replace(old, new))
    return target


def variants(folder, dependencies, keys, proofs):
    # Change the source before packaging so each new model needs fresh proof
    # checks. A valid redirect is still eligible. An invalid one faults only on Z.
    results = {}
    for kind in ("value", "redirect", "bounds", "policy"):
        here = folder / kind
        here.mkdir()
        modules, client = dependencies, frozen.CLIENT
        expected = payloads(keys)
        if kind == "value":
            client = edited(here, client, "key), position);", "key), if (key == 'Z') { 42 } else { position });")
            expected = payloads(keys, last_value=42)
        elif kind == "policy":
            client = edited(here, client, "c == 'O') { '0' }", "c == 'O') { '1' }")
        else:
            last = 1 if kind == "redirect" else 33
            library = edited(here, frozen.LIBRARY, "slot, k + 1);",
                             f"slot, if (k == 31) {{ {last} }} else {{ k + 1 }});")
            expected = payloads(keys, last_offset=last)
            pins = pin(here, {"FrozenCollections": [library]})
            require(pins[2] != HASH_PIN, "Edited library pin unchanged")
            modules = ([library, ENCODING], [*pins, *dependencies[1][3:]])
        rows = list(digit_cases(keys))
        target = "O" if kind == "policy" else "Z"
        row, = [r for r in rows if r["args"] == [target]]
        row["value"] = {"value": "42", "redirect": "0", "bounds": None, "policy": "1"}[kind]
        if kind == "bounds":
            row["failure"] = "Bounds"
        results[kind] = {}
        for stage in ("specialized", "proved"):
            data = package(modules, [DIGIT], client, stage=stage, proofs=proofs)
            roles = ["offsets"] if stage == "proved" and kind in ("redirect", "policy") else ["offsets", "values"]
            path, info = capture(here, stage, data, expected, roles)
            frozen.zero(path, rows)
            results[kind][stage] = info
        if kind in ("value", "bounds"):
            require(results[kind]["specialized"] == results[kind]["proved"], f"Inapplicable proof changed {kind}")
    return results


def doubled(folder, dependencies, keys, proofs):
    # The ordinal premise now fails. The separate DoubleRate theorem can
    # justify forwarding the row sum, including aliases, but never a miss.
    sources = (PROOF.with_name("Progressions.gv"), PREDICATES)
    model = folder / "Progressions.json"
    model.write_bytes(run("dotnet", DLL, "proofs", *sources))
    client = edited(folder, frozen.CLIENT, "key), position);", "key), position + position);")
    before = package(dependencies, [DIGIT], client, stage="specialized", proofs=proofs)
    require(package(dependencies, [DIGIT], client, stage="proved", proofs=proofs) == before,
            "OrdinalRead rewrote a non-ordinal column")
    after = package(dependencies, [DIGIT], client, stage="proved", proofs=(sources, (model,)))
    expected = {column("int", range(0, 64, 2)): "values", column("int", frozen.offsets(keys)): "offsets"}
    rows = list(digit_cases(keys))
    for row in rows:
        if row["value"] != "-1":
            row["value"] = str(int(row["value"]) * 2)
    result = {}
    for stage, data, roles in (("specialized", before, ["values", "offsets"]), ("proved", after, ["offsets"])):
        path, info = capture(folder, "double-" + stage, data, expected, roles)
        frozen.zero(path, rows)
        result[stage] = info
    return result


def mixed(folder, dependencies, keys, proved, proofs):
    # The same table escapes to an export with an unconstrained index.
    client = folder / "Mixed.gv"
    project(client, frozen.CLIENT.read_text() + """
public int ValueAt(int i) { return FrozenValueAt<char,int>(Positions, i); }
""")
    require(package(dependencies, [DIGIT], client, stage="proved", proofs=proofs) == proved,
            "Unselected export changed Digit")
    results = {}
    indices = range(-1, len(keys) + 1)
    requests = b"".join(json.dumps(dict(id=str(i), entry=VALUE, args=[str(i)])).encode() + b"\n" for i in indices)
    for stage in ("specialized", "proved"):
        data = package(dependencies, [DIGIT, VALUE], client, stage=stage, proofs=proofs)
        path, info = capture(folder, "mixed-" + stage, data, payloads(keys), ["values", "offsets"])
        frozen.zero(path, list(digit_cases(keys)))
        for mode in (["--checked"], ["--workers", "4"]):
            pending = set(indices)
            for line in run("dotnet", HOST, "--serve", path, *mode, "--iteration-limit", "0",
                            data=requests).splitlines():
                reply = json.loads(line)
                i = int(reply["id"])
                pending.remove(i)
                valid = 0 <= i < len(keys)
                require(reply == dict(id=str(i), value=str(i) if valid else None,
                                      failure=None if valid else "Bounds", calls=[], publication=None), reply)
            require(not pending, "Missing ValueAt results")
        results[stage] = info
    return results


def services(folder, dependencies, types, proofs):
    cases = oracle(folder / "oracle", types.resolve())
    digits = run("dotnet", folder / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
    records = list(record_cases(cases)) + list(record_cases(json.loads(line) for line in digits.splitlines()))
    require((len(cases), len(records)) == (4609, 3888), "Unexpected oracle corpus")
    modules = ([*dependencies[0], *(p for group in LIBRARIES.values() for p in group)],
               [*dependencies[1], *pin(folder, LIBRARIES)])
    app = [CODEC, SAMPLE / "Parse.gv", frozen.CLIENT, LIB / "Generation.gv"]
    results = {}
    for name, rows, record, parts in (("full", cases, False, [*app, SOURCE / "Api.gv"]),
                                      ("records", records, True, app)):
        roots = sorted({row["entry"] for row in rows})
        results[name] = {}
        for stage in STAGES:
            data = package(modules, roots, *parts, stage=stage, proofs=proofs, record=record)
            path, compact = roundtrip(folder, stage + "-" + name, data)
            both(path, rows)
            if record:
                check_visits(path, rows, search=False)
            results[name][stage] = dict(repliesPerMode=len(rows), sha256=sha256(data).hexdigest(),
                                        jsonBytes=len(data), compactBytes=compact)
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, required=True, help="read-only Incursa.Types checkout")
    parser.add_argument("--evidence", type=Path, required=True, help="new directory for retained models and report")
    args = parser.parse_args()
    folder = args.evidence.resolve()
    folder.mkdir(parents=True)
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'return "([0-9A-Z]+)"', ENCODING.read_text())
    require(len(set(keys)) == len(keys) == 32 and keys[-1] == max(keys) == "Z", "Review alphabet")
    proofs = proof_inputs(folder)
    proof, wire = (p.read_bytes() for (p,) in proofs)
    results = dict(oracleRevision=REV, proofBytes=len(proof), proofSha256=sha256(proof).hexdigest(),
                   modelBytes=len(wire), modelSha256=sha256(wire).hexdigest(),
                   encodingPin=ENCODING_PIN, directPin=DIRECT_PIN, hashPin=HASH_PIN, buildVisits=frozen.BUILD_VISITS)
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-proofs-") as tmp:
        work = Path(tmp)
        meter = build_meter(work)
        direct = ROOT / "Experiments/DictionaryExamples/Direct.gv"
        for name, source, expected in (("direct", direct, DIRECT_PIN), ("hash", frozen.LIBRARY, HASH_PIN)):
            here = folder / name
            here.mkdir()
            pins = pin(here, {"FrozenCollections": [source], "Incursa.Encoding": [ENCODING]})
            require(pins[2::3] == [expected, ENCODING_PIN], f"Unexpected library or alphabet pin for {name}")
            deps = ([source, ENCODING], pins)
            results[name] = decoder(here, deps, keys, meter, source == direct, proofs)
        require(results["direct"]["proved"] == results["hash"]["proved"], "Different proved decoders")
        proved = (folder / "hash/proved.json").read_bytes()
        proof_controls(folder, deps, proved, proofs[1][0])
        results["mixed"] = mixed(folder, deps, keys, proved, proofs)
        results["edits"] = variants(folder, deps, keys, proofs)
        results["doubled"] = doubled(folder, deps, keys, proofs)
        results["services"] = services(work, deps, args.types, proofs)
    (folder / "report.json").write_text(json.dumps(results, sort_keys=True, indent=2) + "\n")
    print("PASS", folder / "report.json")


if __name__ == "__main__":
    main()
