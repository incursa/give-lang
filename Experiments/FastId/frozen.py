# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check FastId's frozen dictionary against the two previous decoders and optional C# oracle."""
import argparse
from base64 import b64decode, b64encode
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

import dictionary as linear
from compare import ROOT, SOURCE, oracle, project, require, run
from library import DLL, HOST, LIB, LIBRARIES, check_visits, pin
from rewrite import record_cases
from seventh import PREFIX, SAMPLE, digit_cases, reject
from shared import DIGIT, both

LIBRARY = ROOT / "examples/collections/FrozenDictionary.gv"
CLIENT = SOURCE / "frozen/Alphabet.gv"
ENCODE = "Incursa.Ids.Encode"
PIN = "7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59"
# Existing insertion visits, then bounds, zero-fill and populate the index.
BUILD_VISITS = linear.BUILDER + 32 + 43 + 32


def zero(path, rows):
    # Batch all inputs under the same zero per-request loop allowance.
    payload = b"".join(json.dumps(dict(id=str(i), entry=DIGIT, args=row["args"])).encode() + b"\n"
                       for i, row in enumerate(rows))
    for mode in (["--checked"], ["--workers", "4"]):
        expected = {str(i): row for i, row in enumerate(rows)}
        for line in run("dotnet", HOST, "--serve", path, *mode, "--iteration-limit", "0", data=payload).splitlines():
            reply = json.loads(line)
            key = reply["id"]
            row = expected.pop(key)
            require(reply == dict(id=key, value=row["value"], failure=row.get("failure"),
                                  calls=[], publication=None), reply)
        require(not expected, f"Missing {len(expected)} replies")
        print("PASS", path.name, *mode, len(rows), "replies with zero loop visits", flush=True)


def offsets(keys):
    # Independent one-based index, with zero in every gap.
    return [keys.find(chr(i)) + 1 for i in range(ord(min(keys)), ord(max(keys)) + 1)]


def verify(data, keys):
    model = json.loads(data)
    require(model["schema"] == "give.entries.v15", "Expected the columns profile")
    bodies = [e for b in model["bodies"] for e in b["exports"]]
    plans = {e["name"]: [s["activity"] for s in e["plan"]["steps"]] for e in bodies}
    require(len(plans) == len(bodies) and b"EncodingAlphabet" not in data, "Duplicate body or runtime alphabet")
    decoder = {n for n in plans if n.startswith((PREFIX, "FrozenCollections."))}
    operations = [a for n in decoder for a in plans[n]]
    names = [a["name"] for a in operations]
    require(PREFIX + "Build" not in decoder and
            not any(n.startswith(("ColumnAppend.", "ColumnSet.", "host.")) for n in names), "Residual builder")
    reads = [a for a in operations if a["name"] == "ColumnGet.int"]
    scans = [a for a in operations if a["name"].startswith("Iterate.")]
    require(len(reads) == 3 and len(scans) == 2 and all(a["guards"] for a in scans)
            and sum(bool(a["guards"]) for a in reads) == 2,
            "Expected two guarded direct reads, a hash offset read and two guarded fallback loops")
    constants = plans[PREFIX + "Positions"]
    require(all(a["name"] in {"Bytes", "Record", "Const"} for a in constants) and
            [a["literal"] for a in constants if a["name"] == "Const"] == [ord(min(keys)), ord(max(keys))],
            "Expected folded columns with literal bounds")
    payloads = [b64decode(a["bytes"], validate=True) for a in constants if a["name"] == "Bytes"]
    expected = [linear.column("char", list(map(ord, keys))), linear.column("int", range(len(keys))),
                linear.column("int", offsets(keys))]
    require(sorted(payloads) == sorted(expected) and names.count("Bytes") == len(expected),
            "Unexpected stored keys, values or dense offsets")
    return len(operations), sum(map(len, payloads))


def index_probe(folder, data, keys):
    # Edit independent disposable models, preserving the original compiler output.
    def probe(name, edits, *rows):
        model = json.loads(data)
        positions, = [e for b in model["bodies"] for e in b["exports"] if e["name"] == PREFIX + "Positions"]
        for before, after in edits:
            literal, = [s["activity"] for s in positions["plan"]["steps"]
                        if s["activity"]["name"] == "Bytes" and
                        b64decode(s["activity"]["bytes"], validate=True) == before]
            require(before != after, f"{name} mutation did not change the column")
            literal["bytes"] = b64encode(after).decode()
        path = folder / (name + ".json")
        path.write_text(json.dumps(model, separators=(",", ":")))
        zero(path, [dict(args=[key], value=v, failure="InvalidValue" if v is None else None) for key, v in rows])

    require(keys[-1] == max(keys) == "Z", "Expected Z at both final cells")
    codes = list(map(ord, keys))
    invalid_key = (linear.column("char", codes), linear.column("char", [*codes[:-1], 0x110000]))
    index = offsets(keys)
    outer = linear.column("int", index)
    values = linear.column("int", range(32))
    probe("bad-key", [invalid_key], ("Z", "31"), ("U", "-1"))
    probe("redirect", [(outer, linear.column("int", [*index[:-1], 1]))], ("Z", "0"), ("U", "-1"))
    probe("replace", [(values, linear.column("int", [*range(31), 42]))], ("Z", "42"), ("0", "0"))
    # Empty offsets select the guarded sparse path, which must now reject
    # the same damaged keys when counting them before the search.
    probe("fallback", [invalid_key, (outer, linear.column("int", []))], ("Z", None))


def package(modules, roots, *parts, record=False, options=()):
    flag = "--record-entry" if record else "--entry"
    options = [*options, *(arg for root in roots for arg in (flag, root))]
    direct = run("dotnet", DLL, "package", *options, *modules[0], *parts)
    sealed = run("dotnet", DLL, "package", *options, *modules[1], *parts)
    require(direct == sealed and json.loads(direct)["exports"] == roots, "Source and pinned packages differ")
    return direct


def upstream(folder, module, keys):
    # Edit the common input without editing either consumer.
    folder = folder / "edits"  # Never overwrite the module used in the full service.
    folder.mkdir()
    symbols = linear.ENCODING.read_text()
    source = folder / "Edited.gv"
    roots = sorted([DIGIT, ENCODE])
    baseline = None
    for order in (keys, keys[::-1], keys):
        project(source, symbols.replace(keys, order))
        encoding = pin(folder, {"Incursa.Encoding": [source]})
        if order != keys:
            reject("incorrect SHA-256 pin", *module, *encoding[:2], linear.ENCODING_PIN, CLIENT, linear.CODEC)
        else:
            require(encoding[2] == linear.ENCODING_PIN, "Changed encoder dependency")
        data = package(([LIBRARY, source], [*module, *encoding]), roots, CLIENT, linear.CODEC)
        verify(data, order)
        if baseline is None:
            baseline = data
        require((data == baseline) == (order == keys), "Stale or irreproducible alphabet")
        path = folder / "coupled.json"
        path.write_bytes(data)
        both(path, [dict(entry=ENCODE, args=["0"], value=order[0])])
        zero(path, list(digit_cases(order)))

    for invalid in [keys[1:], keys + "A", keys[:-1] + keys[0], *(keys[:-1] + c for c in "ILOUa!")]:
        project(source, symbols.replace(keys, invalid))
        edited = pin(folder, {"Incursa.Encoding": [source]})
        reject("GV2015", LIBRARY, source, CLIENT)
        reject("GV2015", *module, *edited, CLIENT)


def service(folder, dependencies, keys, types):
    if types is None:
        rows = list(linear.fixtures())
        rows.append(dict(entry="Migration.DecodeId", args=[" FZZZZZZZZZZZZ"], value="invalid"))
        records = list(record_cases(rows))
    else:
        rows = oracle(folder / "oracle", types.resolve())
        digits = run("dotnet", folder / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(rows))
        require((len(rows), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        records.extend(extra)
    app = [linear.CODEC, SAMPLE / "Parse.gv", CLIENT, LIB / "Generation.gv"]
    modules = ([*dependencies[0], *(p for group in LIBRARIES.values() for p in group)],
               [*dependencies[1], *pin(folder, LIBRARIES)])
    for name, cases, record, parts in (("full", rows, False, [*app, SOURCE / "Api.gv"]),
                                       ("records", records, True, app)):
        roots = sorted({row["entry"] for row in cases})
        data = package(modules, roots, *parts, record=record)
        verify(data, keys)
        path, _ = linear.roundtrip(folder, name, data)
        both(path, cases)
        if record:
            check_visits(path, cases, search=False)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, help="use the pinned C# oracle from this Types checkout")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'return "([0-9A-Z]+)"', linear.ENCODING.read_text())
    require(len(set(keys)) == len(keys) == 32 and keys not in CLIENT.read_text() and
            keys not in linear.CODEC.read_text(), "Both consumers must use the upstream alphabet")
    require(json.loads(CLIENT.with_suffix(".gv.json").read_bytes()) ==
            dict(schema="give.project.v3", source=CLIENT.name), "Unexpected decoder manifest")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-frozen-") as temp:
        folder = Path(temp)
        module = pin(folder, {"FrozenCollections": [LIBRARY]})
        encoding = pin(folder, {"Incursa.Encoding": [linear.ENCODING]})
        require(module[2] == PIN, f"Review updated FrozenCollections pin {module[2]}")
        print("FrozenCollections pin", module[2], flush=True)
        require(encoding[2] == linear.ENCODING_PIN, "Unexpected alphabet module")
        dependencies = ([LIBRARY, linear.ENCODING], [*module, *encoding])
        data = package(dependencies, [DIGIT], CLIENT, options=["--const-iterations", str(BUILD_VISITS)])
        for form in dependencies:
            reject("GV2080", "--const-iterations", str(BUILD_VISITS - 1), "--entry", DIGIT, *form, CLIENT)
        reject("incorrect SHA-256 pin", *module[:2], "0" * 64, *encoding, CLIENT)
        slots, stored = verify(data, keys)
        path, compact = linear.roundtrip(folder, "frozen", data)
        zero(path, list(digit_cases(keys)))
        index_probe(folder, data, keys)
        print("frozen activities", slots, "JSON / GMB / literal bytes", len(data), compact, stored,
              "build visits", BUILD_VISITS, flush=True)

        previous = pin(folder, {"Collections": [linear.DICTIONARY]})
        require(previous[2] == linear.PIN, "Unexpected linear dictionary module")
        baseline = linear.compare_imports(linear.CLIENT, previous, "--const-iterations", str(linear.BUILDER))
        reject("GV2080", "--const-iterations", str(linear.BUILDER - 1),
               linear.DICTIONARY, linear.ENCODING, linear.CLIENT)
        linear.compare_decoders(folder, keys, baseline)
        upstream(folder, module, keys)
        service(folder, dependencies, keys, args.types)
        print("PASS FastId frozen index, guarded misses, source and pinned modules, both service modes")


if __name__ == "__main__":
    main()
