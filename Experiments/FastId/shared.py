# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Replay FastId with the real Give.Collections import and no local copies."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
from tempfile import TemporaryDirectory

from compare import ROOT, SOURCE, oracle, require, run, serve
from library import DLL, HOST, LIB, LIBRARIES, check, pin
from rewrite import record_cases
from seventh import PAGES, PREFIX, SAMPLE, digit_cases, reject, verify_pages

PAGE = ROOT / "examples/collections/Page.gv"
PAGE_PIN = "8f4d8a3282b6fe8b110ccec41ffa3bf550458a291fd47718b352858f77cb883a"
DECODER = SOURCE / "shared/Alphabet.gv"
DIGIT = PREFIX + "Digit"


def pack(page, destination):
    data = run("dotnet", DLL, "pack", "Give.Collections", page)
    require(json.loads(data)["schema"] == "give.module.v12", "Unexpected collection module schema")
    destination.write_bytes(data)
    return ["--module", destination, sha256(data).hexdigest()]


def compare_imports(client, module, *options, source=PAGE):
    direct = run("dotnet", DLL, "package", *options, source, client)
    sealed = run("dotnet", DLL, "package", *options, *module, client)
    require(direct == sealed, f"Source and pinned collection differ in {client.name}")
    return sealed


def verify(data, keys):
    verify_pages(data, keys)
    definitions = [e for b in json.loads(data)["bodies"] for e in b["exports"]]
    plans = {e["name"]: e["plan"] for e in definitions}
    require(len(plans) == len(definitions), "Duplicate model definition")
    # All four lookups must share a single specialization. Infer its actual
    # name from the call edges rather than depending on a generated spelling.
    steps = (s["activity"] for s in plans[DIGIT]["steps"])
    lookups = [a["name"][5:] for a in steps
               if a["name"].startswith("call.") and len(a["inputs"]) == 3]
    require(len(lookups) == 4 and len(set(lookups)) == 1, lookups)
    expected = {DIGIT, PREFIX + "Address", lookups[0], *(PREFIX + name for name in PAGES)}
    actual = {name for name in plans if name.startswith((PREFIX, "Give.Collections."))}
    require(actual == expected, ("Unexpected decoder bodies", actual ^ expected))
    require(not any(s["activity"]["name"].startswith("host.") for name in actual
                    for s in plans[name]["steps"]), "Unexpected host call")


def both(plan, rows):
    for checked in (True, False):
        serve(plan, rows, checked, command=("dotnet", HOST, "--serve"))


def change_library(folder, module):
    # Keep both filenames and the importer's bytes fixed across fresh builds.
    page = folder / "Page.gv"
    plan = folder / "edit.json"
    source = PAGE.read_text()
    page.write_text(source)
    page.with_suffix(".gv.json").write_bytes(PAGE.with_suffix(".gv.json").read_bytes())
    baseline = compare_imports(DECODER, module, source=page)
    require(baseline == run("dotnet", DLL, "package", SAMPLE / "Alphabet.gv"),
            "Imported and local decoder models differ")
    for old, new, result in [("if (i == 0) { items.a }", "if (i == 0) { items.b }", "11"),
                             ("{ replacement } else { items.a }", "{ items.a } else { items.a }", "-1")]:
        require(source.count(old) == 1, "Update the library edit fixture")
        page.write_text(source.replace(old, new))
        edited = pack(page, folder / "edited.json")
        reject("incorrect SHA-256 pin", "--module", edited[1], PAGE_PIN, DECODER)
        data = compare_imports(DECODER, edited, source=page)
        require(data != baseline, "Imported body edit left the model unchanged")
        plan.write_bytes(data)
        both(plan, [dict(entry=DIGIT, args=["A"], value=result)])
    page.write_text(source)
    restored = pack(page, folder / "edited.json")
    require(restored[2] == PAGE_PIN and compare_imports(DECODER, restored, source=page) == baseline,
            "Restoring Page changed the pin or executable")


def decoder_checks(folder, keys, module):
    text = DECODER.read_text()
    require(text.count('"' + keys + '"') == 1, "Decoder input differs from the encoder")
    require(text.count("import Give.Collections;") == 1 and "<T>" not in text, "Expected imported templates")
    current = folder / "Alphabet.gv"
    plan = folder / "digits.json"
    for alphabet in (keys, keys[::-1]):
        current.write_text(text.replace(keys, alphabet))
        data = compare_imports(current, module, "--const-iterations", "528")
        verify(data, alphabet)
        require(json.loads(data)["exports"] == [DIGIT], "Leaked generic entry")
        plan.write_bytes(data)
        both(plan, list(digit_cases(alphabet)))
    reject("GV2080", "--const-iterations", "527", PAGE, DECODER)
    reject("GV2080", "--const-iterations", "527", *module, DECODER)
    for broken in (keys[1:], keys[1] + keys[1:], keys[:-1] + "U", keys + "A"):
        current.write_text(text.replace(keys, broken))
        reject("GV2015", PAGE, current)
        reject("GV2015", *module, current)
    current.write_text(text.replace("import Give.Collections;", ""))
    reject("MS5299", PAGE, current)
    reject("MS5299", *module, current)
    reject("sealed namespace", *module, PAGE, DECODER)
    reject("MS5299", DECODER)
    duplicate = folder / "Duplicate.gv"
    duplicate.write_bytes(PAGE.read_bytes())
    reject("MS5299", PAGE, duplicate, DECODER)
    change_library(folder, module)

    current.write_text(text + """
private const Page<char> Letters = Page<char>('a', 'b', 'c', 'd', 'e', 'f', 'g', 'h');
private const char Mark = At<char>(Letters, 2, '?');
public char Replace(int i, int j) {
    return At<char>(With<char>(Letters, i, Mark), j, '?');
}
""")
    plan.write_bytes(compare_imports(current, module))
    rows = []
    for i in range(-1, 9):
        for j in range(-1, 9):
            expected = "?" if not 0 <= j < 8 else "c" if i == j else "abcdefgh"[j]
            rows.append(dict(entry=PREFIX + "Replace", args=[str(i), str(j)], value=expected))
    both(plan, rows)
    print("PASS imported int/char operations, missing and duplicate sources, library edits and 527/528 limit")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'const string Alphabet = "([0-9A-Z]+)"', (LIB / "Codec.gv").read_text())
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="fastid-shared-") as temp:
        d = Path(temp)
        module = pack(PAGE, d / "collections.json")
        require(module[2] == PAGE_PIN, f"Changed Give.Collections pin {module[2]}")
        decoder_checks(d, keys, module)
        cases = oracle(d / "oracle", args.types.resolve())
        digits = run("dotnet", d / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(cases))
        require((len(cases), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        service = d / "shared"
        service.mkdir()
        app = [LIB / "Codec.gv", SAMPLE / "Parse.gv", DECODER, LIB / "Generation.gv"]
        modules = [*pin(service, LIBRARIES), *module]
        parts = [part for files in LIBRARIES.values() for part in files] + [PAGE]
        for label, rows, record in [("full", cases, False), ("records", records + extra, True)]:
            check(service, app, label, rows, modules, parts, record, search=False)
            verify((service / (label + ".back.json")).read_bytes(), keys)
        print("PASS source and pinned collection plus BCL, rejected stale pins, one lookup body and no runtime builder")


if __name__ == "__main__":
    main()
