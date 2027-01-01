# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the FastId alphabet built with the imported, variable-size Series."""
import argparse
from base64 import b64decode
from hashlib import sha256
import json
from pathlib import Path
import re
import struct
from tempfile import TemporaryDirectory

from compare import ROOT, SOURCE, oracle, project, require, run
from library import DLL, HOST, LIB, LIBRARIES, MODEL, check_visits, pin
from rewrite import record_cases
from seventh import PREFIX, SAMPLE, digit_cases, reject
from shared import DIGIT, both, compare_imports

SERIES = ROOT / "Experiments/ArrayExamples/Series.gv"
PIN = "d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335"
CLIENT = SOURCE / "array/Alphabet.gv"
POSITIONS = PREFIX + "Positions"
WIDTH = ord("Z") - ord("0") + 1
VISITS = WIDTH + 32


def pack(folder, text):
    source = folder / "Series.gv"
    project(source, text)
    data = run("dotnet", DLL, "pack", "Collections", source)
    obj = json.loads(data)
    require(obj["schema"] == "give.module.v13" and obj["sources"] == [text], "Changed template source")
    path = folder / "series.json"
    path.write_bytes(data)
    return ["--module", path, sha256(data).hexdigest()]


def expected(keys):
    # Independently encode the complete Array(int) window, including gaps.
    def digest(*parts):
        return sha256("\0".join(("give.frozen.type.v1", *parts)).encode()).digest()
    shape = digest("owned-tree-le.v1", "scalar", "int")
    column = digest("collection-le.v1", "Array", shape.hex(), "")
    cells = [keys.find(chr(ord("0") + i)) for i in range(WIDTH)]
    return b"GIVECOL1" + column + struct.pack(f"<i{WIDTH}i", WIDTH, *cells)


def verify(data, keys):
    model = json.loads(data)
    require(model["schema"] == "give.entries.v15", "Expected the columns profile")
    bodies = [e for b in model["bodies"] for e in b["exports"]]
    plans = {e["name"]: [s["activity"] for s in e["plan"]["steps"]] for e in bodies}
    require(len(plans) == len(bodies), "Duplicate body")
    lookups = [a["name"][5:] for a in plans[DIGIT] if a["name"].startswith("call.") and len(a["inputs"]) == 3]
    require(len(lookups) == 1, lookups)
    decoder = {n for n in plans if n.startswith((PREFIX, "Collections."))}
    require(decoder == {DIGIT, POSITIONS, lookups[0]}, ("Unexpected decoder bodies", decoder))
    operations = [a for name in decoder for a in plans[name]]
    calls = sorted(a["name"][5:] for a in operations if a["name"].startswith("call."))
    require(calls == sorted([POSITIONS, lookups[0]]), ("Unexpected decoder calls", calls))
    require(not any(a["name"].startswith(("Iterate", "host.")) for a in operations), "Residual builder or host")
    require(sorted(a["name"] for a in operations if a["name"].startswith("Column")) ==
            ["ColumnCount.int", "ColumnGet.int"], "Expected only checked lookup operations")
    require([a["name"] for a in plans[POSITIONS]] == ["Bytes", "Record", "Record"], "Nonliteral positions")
    require([b64decode(a["bytes"], validate=True) for a in operations if a["name"] == "Bytes"] ==
            [expected(keys)], "Incorrect position column or extra payload")


def visits(path, entry, args, limit, value):
    payload = json.dumps(dict(id="0", entry=entry, args=args)).encode()
    for mode in (["--checked"], ["--workers", "4"]):
        row = json.loads(run("dotnet", HOST, "--serve", path, *mode, "--iteration-limit", str(limit), data=payload))
        failure = "IterationLimit" if value is None else None
        if failure:
            require(str(limit) in row.pop("detail", ""), row)
        require(row == dict(id="0", value=value, failure=failure, calls=[], publication=None), row)


def edit_series(folder, original, keys):
    # Edit one producer and one reader in turn. Repack at the same path.
    source = folder / "Series.gv"
    text = SERIES.read_text()
    for old, new, stored in [("ReplaceAt(xs.values, n, value)", "xs.values", ""),
                             ("n < 0", "n < 18", keys)]:
        require(text.count(old) == 1, "Update the dependency edit")
        changed = pack(folder, text.replace(old, new))
        reject("incorrect SHA-256 pin", "--module", changed[1], PIN, CLIENT)
        data = compare_imports(CLIENT, changed, source=source)
        require(data != original, "Changed Series body did not change the model")
        verify(data, stored)
        path = folder / "edited.json"
        path.write_bytes(data)
        both(path, [dict(entry=DIGIT, args=["A"], value="-1"),
                    dict(entry=DIGIT, args=["B"], value=str(stored.find("B")))])
    restored = pack(folder, text)
    require(restored[2] == PIN and compare_imports(CLIENT, restored, source=source) == original,
            "Changed pin or decoder after restoring Series")


def decoder_checks(folder, keys, module):
    require(json.loads(CLIENT.with_suffix(".gv.json").read_bytes()) ==
            dict(schema="give.project.v3", source=CLIENT.name), "Unexpected client manifest")
    text = CLIENT.read_text()
    require(text.count('"' + keys + '"') == 1, "Decoder input differs from encoder")
    require(text.count("import Collections;") == 1 and "<T>" not in text, "Expected an imported template")
    plan = folder / "decoder.json"
    copy = folder / "Alphabet.gv"
    original = compare_imports(CLIENT, module, source=SERIES)
    for alphabet in (keys, keys[::-1]):
        project(copy, text.replace(keys, alphabet))
        data = compare_imports(copy, module, "--const-iterations", str(VISITS), source=SERIES)
        require((data == original) == (alphabet == keys), "Alphabet edit failed to invalidate the decoder")
        verify(data, alphabet)
        require(json.loads(data)["exports"] == [DIGIT], "Unexpected decoder export")
        plan.write_bytes(data)
        both(plan, list(digit_cases(alphabet)))
        visits(plan, DIGIT, ["Z"], 0, str(alphabet.index("Z")))

    broken = [keys[1:], keys[1] + keys[1:], keys[:-1] + "U", keys[:-1] + "O", keys + "A"]
    for dependencies in ([SERIES], module):
        reject("GV2080", "--const-iterations", str(VISITS - 1), *dependencies, CLIENT)
        for alphabet in broken:
            project(copy, text.replace(keys, alphabet))
            reject("GV2015", *dependencies, copy)
        project(copy, text.replace("import Collections;", ""))
        reject("MS5299", *dependencies, copy)

    # Keep the ordinary builder callable only in this separate test source.
    builder, marker, _ = text.partition("private const string Alphabet")
    require(marker, "Missing initializer")
    project(copy, builder + """
public int FromKeys(string keys, int index) {
    return Read<int>(Build(keys), index, -1);
}
""")
    data = compare_imports(copy, module, "--const-iterations", "0", source=SERIES)
    require(b'"ColumnAppend.int"' in data and b'"ColumnSet.int"' in data, "Missing runtime updates")
    plan = folder / "runtime.json"
    plan.write_bytes(data)
    rows = [dict(entry=PREFIX + "FromKeys", args=[s, str(i)], value=str(s.find(chr(ord("0") + i))))
            for s in (keys, keys[::-1]) for i in range(-1, WIDTH + 1)]
    rows.extend(dict(entry=PREFIX + "FromKeys", args=[s, "0"], value=None) for s in broken)
    both(plan, rows)
    visits(plan, PREFIX + "FromKeys", [keys, "0"], VISITS - 1, None)
    visits(plan, PREFIX + "FromKeys", [keys, "0"], VISITS, "0")
    edit_series(folder, original, keys)
    print("PASS aliases, reverse, bad alphabets, edited dependencies and build/runtime 74/75 visit boundary")


def service(folder, keys, module, cases, records):
    app = [LIB / "Codec.gv", SAMPLE / "Parse.gv", CLIENT, LIB / "Generation.gv"]
    modules = [*pin(folder, LIBRARIES), *module]
    sources = [part for files in LIBRARIES.values() for part in files] + [SERIES]
    for label, rows, flag, parts in [("full", cases, "--entry", [*app, SOURCE / "Api.gv"]),
                                     ("records", records, "--record-entry", app)]:
        roots = sorted({row["entry"] for row in rows})
        options = [arg for name in roots for arg in (flag, name)]
        direct = run("dotnet", DLL, "package", *options, *sources, *parts)
        sealed = run("dotnet", DLL, "package", *options, *modules, *parts)
        require(direct == sealed and json.loads(direct)["exports"] == roots, f"{label} dependency mismatch")
        verify(direct, keys)
        path, text, binary, restored = [folder / (label + ext) for ext in (".json", ".gasm", ".gmb", ".back.json")]
        path.write_bytes(sealed)
        for old, new in ((path, text), (text, binary), (binary, restored)):
            run("dotnet", MODEL, "columns", old, new)
        require(restored.read_bytes() == direct, "Columns round trip changed the model")
        both(restored, rows)
        if label == "records":
            check_visits(restored, rows, search=False)
            for i in range(2, len(modules), 3):
                stale = list(modules)
                stale[i] = "0" * 64
                reject("incorrect SHA-256 pin", *options, *stale, *parts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'const string Alphabet = "([0-9A-Z]+)"', (LIB / "Codec.gv").read_text())
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-array-") as temp:
        folder = Path(temp)
        module = pack(folder, SERIES.read_text())
        require(module[2] == PIN, f"Review changed Series pin {module[2]}")
        decoder_checks(folder, keys, module)
        cases = oracle(folder / "oracle", args.types.resolve())
        digits = run("dotnet", folder / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(cases))
        require((len(cases), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        service(folder, keys, module, cases, records + extra)
        print("PASS FastId Series, direct and pinned modules, literal and runtime builders, edits and C# oracle")


if __name__ == "__main__":
    main()
