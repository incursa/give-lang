# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare the imported FastId dictionary with the positional array and optional pinned C# oracle."""
import argparse
from base64 import b64decode, b64encode
from hashlib import sha256
import json
from pathlib import Path
import re
import struct
from tempfile import TemporaryDirectory

from compare import ROOT, SOURCE, oracle, project, require, run
from library import DLL, HOST, LIB, LIBRARIES, MODEL, pin
from rewrite import record_cases
from seventh import PREFIX, SAMPLE, digit_cases, reject
from shared import DIGIT, both

DICTIONARY = ROOT / "examples/collections/Dictionary.gv"
PIN = "19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72"
SERIES = ROOT / "Experiments/ArrayExamples/Series.gv"
CLIENT = SOURCE / "dictionary/Alphabet.gv"
CODEC = CLIENT.with_name("Codec.gv")
ENCODING = CLIENT.with_name("Encoding.gv")
ENCODING_PIN = "52630554a5c3c42fefd2f19923ca7d09311a8c811b2f1ba52f2ee0dce55859c9"
BUILDER = 32 + sum(range(32))  # foreach and one unsuccessful duplicate check per insertion


def compare_imports(client, module, *options, source=DICTIONARY, symbols=ENCODING, root=DIGIT):
    select = ["--entry", root, *options]
    direct = run("dotnet", DLL, "package", *select, source, symbols, client)
    sealed = run("dotnet", DLL, "package", *select, *module, symbols, client)
    require(direct == sealed, f"Source and sealed library differ in {client.name}")
    return direct


def alphabet_edit(folder, module, original, reversed_symbols, keys):
    # Change one upstream declaration, leaving both clients unchanged.
    select = ["--entry", DIGIT, "--entry", "Incursa.Ids.Encode"]
    old = None
    for symbols, order in ((ENCODING, keys), (reversed_symbols, keys[::-1]), (ENCODING, keys)):
        approved = pin(folder, {"Incursa.Encoding": [symbols]})
        if symbols == ENCODING:
            require(approved[2] == ENCODING_PIN, "Review encoder dependency " + approved[2])
        else:
            reject("incorrect SHA-256 pin", *select, *module, *approved[:2], ENCODING_PIN, CLIENT, CODEC)
        direct = run("dotnet", DLL, "package", *select, DICTIONARY, symbols, CLIENT, CODEC)
        packed = run("dotnet", DLL, "package", *select, *module, *approved, CLIENT, CODEC)
        require(direct == packed, "Encoder and decoder differ under reviewed imports")
        require(b"EncodingAlphabet" not in packed, "Retained a build-only alphabet helper")
        verify(packed, order)
        if old is not None:
            require((packed == old) == (symbols == ENCODING), "Changed or restored encoder input did not propagate")
        else:
            old = packed
        combined = folder / "coupled.json"
        combined.write_bytes(packed)
        both(combined, [dict(entry="Incursa.Ids.Encode", args=["0"], value=order[0]),
                        dict(entry=DIGIT, args=[order[0]], value="0"),
                        dict(entry=DIGIT, args=[order[-1]], value="31")])
    require(compare_imports(CLIENT, module) == original, "Restoring the alphabet did not restore the decoder")
    print("PASS one reviewed alphabet, two frozen consumers, reversed, restored and stale pins")


def column(port, cells):
    """Independent GIVECOL1 encoding for the two fixed-width element types in this test."""
    def digest(*parts):
        return sha256("\0".join(("give.frozen.type.v1", *parts)).encode()).digest()
    shape = digest("owned-tree-le.v1", "scalar", port)
    layout = digest("collection-le.v1", "Array", shape.hex(), "")
    return b"GIVECOL1" + layout + struct.pack(f"<i{len(cells)}i", len(cells), *cells)


def verify(data, keys, positional=False):
    model = json.loads(data)
    require(model["schema"] == "give.entries.v15", "Expected the columns profile")
    definitions = [e for body in model["bodies"] for e in body["exports"]]
    plans = {e["name"]: [s["activity"] for s in e["plan"]["steps"]] for e in definitions}
    require(len(plans) == len(definitions), "Duplicate model definition")
    # Follow actual call and loop targets, independent of specialization names.
    pending = [DIGIT]
    seen = set()
    while pending:
        name = pending.pop()
        if name not in seen:
            seen.add(name)
            pending.extend(a["name"].split(".", 1)[1] for a in plans[name]
                           if a["name"].startswith(("call.", "Iterate.")))
    require(seen == {n for n in plans if n.startswith((PREFIX, "Collections."))}, "Stray decoder body")
    operations = [a for n in seen for a in plans[n]]
    names = [a["name"] for a in operations]
    require(PREFIX + "Build" not in plans, "Residual decoder builder")
    require(not any(n.startswith(("ColumnAppend.", "ColumnSet.", "host.")) for n in names),
            "Residual builder operation or host call")
    require(sum(n.startswith("Iterate.") for n in names) == (0 if positional else 1), "Unexpected search loops")
    require("ColumnGet.int" in names and (positional or "ColumnGet.char" in names), "Missing lookup")
    literal = plans[PREFIX + "Positions"]
    require(all(a["name"] in ("Bytes", "Record") for a in literal), "Nonliteral positions")
    actual = [b64decode(a["bytes"], validate=True) for a in operations if a["name"] == "Bytes"]
    if positional:
        expected = [column("int", [keys.find(chr(code)) for code in range(ord("0"), ord("Z") + 1)])]
    else:
        expected = [column("char", list(map(ord, keys))), column("int", range(len(keys)))]
    require(sorted(actual) == sorted(expected), "Wrong keys, values or extra stored payload")
    return len(operations), sum(map(len, actual))


def boundary(path, entry, args, value, visits):
    request = json.dumps(dict(id="0", entry=entry, args=args)).encode()
    for limit in range(max(0, visits - 1), visits + 1):
        row = json.loads(run("dotnet", HOST, "--serve", path, "--checked",
                             "--iteration-limit", str(limit), data=request))
        failure = "IterationLimit" if limit < visits else None
        if failure:
            require(str(limit) in row.pop("detail", ""), row)
        expected = dict(id="0", value=None if failure else value, failure=failure, calls=[], publication=None)
        require(row == expected, (args, limit, row))


def roundtrip(folder, name, data):
    plan, listing, compact, restored = [folder / (name + ext) for ext in (".json", ".gasm", ".gmb", ".back.json")]
    plan.write_bytes(data)
    for a, b in ((plan, listing), (listing, compact), (compact, restored)):
        run("dotnet", MODEL, "columns", a, b)
    require(data == restored.read_bytes(), f"{name} changed in GML round trip")
    return restored, compact.stat().st_size


def compare_decoders(folder, keys, data):
    positional = run("dotnet", DLL, "package", "--const-iterations", "75", SERIES, SOURCE / "array/Alphabet.gv")
    reject("GV2080", "--const-iterations", "74", SERIES, SOURCE / "array/Alphabet.gv")
    for name, content in (("array", positional), ("dictionary", data)):
        require(json.loads(content)["exports"] == [DIGIT], "Unexpected public entry")
        path, compact = roundtrip(folder, name, content)
        slots, stored = verify(content, keys, name == "array")
        rows = list(digit_cases(keys))
        both(path, rows)
        budgets = {}
        for row in rows:
            symbol, = row["args"]
            if symbol in "0OILAZU!":
                index = int(row["value"])
                visits = 0 if name == "array" else len(keys) if index == -1 else index + 1
                boundary(path, DIGIT, [symbol], row["value"], visits)
                budgets[symbol] = visits
        print(name, "activities", slots, "JSON / GMB / literal bytes", len(content), compact, stored,
              "checked visits", budgets, flush=True)


def runtime(folder, keys, broken, module):
    # This extra route must retain the very builder that disappears from Digit.
    builder, marker, _ = CLIENT.read_text().partition("private const Dictionary")
    require(marker, "Missing initializer")
    source = folder / "Runtime.gv"
    project(source, builder + """
public int FromKeys(string keys, char key) {
    return GetOr<char,int>(Build(keys), key, -1);
}
""")
    data = compare_imports(source, module, "--const-iterations", "0", root=PREFIX + "FromKeys")
    require(b'"ColumnAppend.int"' in data and b'"ColumnAppend.char"' in data, "Missing runtime builder")
    plan = folder / "runtime.json"
    plan.write_bytes(data)
    entry = PREFIX + "FromKeys"
    rows = [dict(entry=entry, args=[s, c], value=str(s.find(c))) for s in (keys, keys[::-1])
            for c in keys + "OILU!🎸"]
    rows.extend(dict(entry=entry, args=[s, "0"], value=None) for s in broken)
    both(plan, rows)
    boundary(plan, entry, [keys, "0"], "0", BUILDER + 1)
    boundary(plan, entry, [keys, "U"], "-1", BUILDER + len(keys))


def edit_import(folder, module, original):
    # Keep the consumer unchanged. A stale pin must not silently bind an edited search.
    source = folder / DICTIONARY.name
    text = DICTIONARY.read_text()
    edited, count = re.subn(r"\bfound\s*=\s*i\s*;", "found = 0;", text)
    require(count == 1, "Review the Find edit fixture")
    project(source, edited)
    changed = pin(folder, {"Collections": [source]})
    reject("incorrect SHA-256 pin", "--module", changed[1], module[2], CLIENT)
    data = compare_imports(CLIENT, changed, source=source)
    require(data != original, "Edited Find left decoder unchanged")
    path = folder / "edited.json"
    path.write_bytes(data)
    both(path, [dict(entry=DIGIT, args=["Z"], value="0"), dict(entry=DIGIT, args=["U"], value="-1")])
    restored = pin(folder, {"Collections": [DICTIONARY]})
    require(restored[2] == module[2] and compare_imports(CLIENT, restored, source=source) == original,
            "Restoring Dictionary did not restore its pin and executable")


def decoder_checks(folder, keys, module):
    text = CLIENT.read_text()
    symbols = ENCODING.read_text()
    require(symbols.count('"' + keys + '"') == 1 and keys not in text and keys not in CODEC.read_text(),
            "Expected one alphabet declaration in this service")
    # The original port is unmodified. Only the alphabet source differs here.
    original = (LIB / "Codec.gv").read_text()
    require(CODEC.read_text() == original.replace('namespace Incursa.Ids;', 'namespace Incursa.Ids;\nimport Incursa.Encoding;')
            .replace('"' + keys + '"', 'EncodingAlphabet()'), "Unexpected encoder change")
    require(text.count("import Collections;") == 1, "Expected a single Collections import")
    require(json.loads(CLIENT.with_suffix(".gv.json").read_bytes()) ==
            dict(schema="give.project.v3", source=CLIENT.name), "Unexpected decoder manifest")
    data = compare_imports(CLIENT, module, "--const-iterations", str(BUILDER), source=DICTIONARY)
    compare_decoders(folder, keys, data)
    source = folder / CLIENT.name
    replacement = folder / "Reversed.gv"
    project(replacement, symbols.replace(keys, keys[::-1]))
    alphabet_edit(folder, module, data, replacement, keys)
    changed = compare_imports(CLIENT, module, symbols=replacement)
    require(changed != data, "Reversed input did not rebuild the table")
    verify(changed, keys[::-1])
    path = folder / "reversed.json"
    path.write_bytes(changed)
    both(path, list(digit_cases(keys[::-1])))
    # The supplementary character still leaves 32 UTF-16 units.
    broken = ["", keys[1:], keys + "A", keys[:-1] + keys[0], keys[:-2] + "🎸",
              *(keys[:-1] + c for c in "ILOUa!")]
    # Keep the same consumer, constant and return type for both visibility checks.
    def probe(expression):
        project(source, text + "\npublic int Probe() { return " + expression + "; }\n")

    probe("Size<char,int>(Positions)")
    path = folder / "public-size.json"
    path.write_bytes(compare_imports(source, module, root=PREFIX + "Probe"))
    both(path, [dict(entry=PREFIX + "Probe", args=[], value="32")])
    for dependencies in ([DICTIONARY], module):
        for expression in ("Count(Positions.keys)", "Count(Positions.values)",
                           "Size<char,int>(Dictionary<char,int>(char[](), int[]()))"):
            probe(expression)
            reject("GV2090", *dependencies, ENCODING, source)
        reject("GV2080", "--const-iterations", str(BUILDER - 1), *dependencies, ENCODING, CLIENT)
        for alphabet in broken:
            project(replacement, symbols.replace(keys, alphabet))
            reject("GV2015", *dependencies, replacement, CLIENT)
        project(source, text.replace("import Collections;", ""))
        reject("MS5299", *dependencies, ENCODING, source)
    runtime(folder, keys, broken, module)
    edit_import(folder, module, data)
    print("PASS private fields and constructor, visit limits, runtime builder, invalid alphabets, edits and pins")


def fixtures():
    # Keep the same public routes as the optional full oracle.
    guid = b64encode(bytes(16)).decode()
    digest = b64encode(bytes(32)).decode()
    yield dict(entry="Incursa.Ids.Shuffle", args=["2"], value="256")
    yield dict(entry="Incursa.Ids.Compose", args=["1", "2"], value="1073741826")
    yield dict(entry="Incursa.Ids.Timestamp", args=["1073741826"], value="1")
    yield dict(entry="Incursa.Ids.FromGuid", args=[guid, "0"], value="0")
    yield dict(entry="Incursa.Ids.FromDigest", args=[digest, "0"], value="0")
    yield dict(entry="Migration.Migrate", args=[guid, "0"], value="0")

    # Decimal-first parsing and exact decoding disagree on numeric spellings.
    for n, code, parsed, normalized in (("2", "80", "80", "8004000000"), ("256", "2", "2", "80")):
        yield dict(entry="Incursa.Ids.Encode", args=[n], value=code)
        yield dict(entry="Migration.Lookup", args=[code], value=parsed + ":" + normalized)
        yield dict(entry="Migration.DecodeId", args=[code], value=n + ":" + code)
    for spelling, answer in [("iOl", "131073:IOL"), ("O", "0:O"), ("0", "0:0"), ("U", "invalid"),
                             ("!ZZZ", "invalid"), ("Z", "4311810305:Z"), ("FZZZZZZZZZZZZ", "-1:FZZZZZZZZZZZZ")]:
        yield dict(entry="Migration.DecodeId", args=[spelling], value=answer)


def service(folder, keys, module, types):
    if types is None:
        cases = list(fixtures())
        records = list(record_cases(cases))
    else:
        cases = oracle(folder / "oracle", types.resolve())
        digits = run("dotnet", folder / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(cases))
        require((len(cases), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        records.extend(extra)

    app = [CODEC, SAMPLE / "Parse.gv", CLIENT, LIB / "Generation.gv"]
    modules = [*pin(folder, LIBRARIES), *module, *pin(folder, {"Incursa.Encoding": [ENCODING]})]
    sources = [part for files in LIBRARIES.values() for part in files] + [DICTIONARY, ENCODING]
    for label, rows, flag, parts in [("full", cases, "--entry", [*app, SOURCE / "Api.gv"]),
                                     ("records", records, "--record-entry", app)]:
        roots = sorted({row["entry"] for row in rows})
        options = [arg for name in roots for arg in (flag, name)]
        direct = run("dotnet", DLL, "package", *options, *sources, *parts)
        sealed = run("dotnet", DLL, "package", *options, *modules, *parts)
        require(direct == sealed and json.loads(direct)["exports"] == roots, f"{label} dependency mismatch")
        verify(direct, keys)
        path, _ = roundtrip(folder, label, direct)
        both(path, rows)
        if label == "records":
            for i in range(2, len(modules), 3):
                stale = list(modules)
                stale[i] = "0" * 64
                reject("incorrect SHA-256 pin", *options, *stale, *parts)
            # Include the outer character loop and the 64-bit transpose on success.
            entry = "Incursa.Ids.TryDecode"
            expected = {r["args"][0]: r["value"] for r in rows if r["entry"] == entry}
            for s, visits in [("!ZZZ", 33), ("O", 66), ("80", 76), ("FZZZZZZZZZZZZ", 477)]:
                boundary(path, entry, [s], expected[s], visits)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, help="use the pinned C# oracle from this Types checkout for service cases")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'const string Alphabet = "([0-9A-Z]+)"', (LIB / "Codec.gv").read_text())
    require(len(keys) == len(set(keys)) == 32, "Expected 32 distinct encoder symbols")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-dictionary-") as temp:
        folder = Path(temp)
        module = pin(folder, {"Collections": [DICTIONARY]})
        require(module[2] == PIN, f"Review changed Dictionary pin {module[2]}")
        packed = json.loads(module[1].read_bytes())
        require(packed["schema"] == "give.module.v15" and packed["sources"] == [DICTIONARY.read_text()],
                "Expected the unchanged two-parameter collection source")
        print("Collections module", module[2], flush=True)
        decoder_checks(folder, keys, module)
        service(folder, keys, module, args.types)
        print("PASS FastId dictionary, source and pinned imports, scalar and record services")


if __name__ == "__main__":
    main()
