# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Replay FastId through a fixed-size collection written in Give."""
import argparse
import json
from pathlib import Path
import re
import string
import subprocess
from tempfile import TemporaryDirectory

from compare import ROOT, SOURCE, oracle, require, run, serve
from library import DLL, HOST, LIB, LIBRARIES, SCALARS, check, pin
from rewrite import record_cases

SAMPLE = SOURCE / "seventh"
DECODER = SAMPLE / "Alphabet.gv"
PREFIX = "Incursa.FastDigits."
PAGES = ["First", "Second", "Third", "Fourth"]


def verify_pages(data, keys):
    # Independently derive all 32 payloads in the decoder's dense address order.
    addresses = "".join(c for c in string.ascii_uppercase if c not in "ILOU") + string.digits
    expected = [keys.index(c) for c in addresses]
    plans = {x["name"]: x["plan"] for body in json.loads(data)["bodies"] for x in body["exports"]
             if x["name"].startswith(PREFIX)}
    actual = []
    for name in PAGES:
        plan = plans[PREFIX + name]
        by_id = {s["activity"]["id"]: s["activity"] for s in plan["steps"]}
        record = by_id[plan["result"]]
        require(record["name"] == "Record" and len(record["inputs"]) == 8, name)
        for slot in record["inputs"]:
            require(by_id[slot]["name"] == "Const", (name, slot))
            actual.append(by_id[slot]["literal"])
    require(actual == expected, (actual, expected))
    for helper in ("Build", "Checked", "Position", "With"):
        name = PREFIX + helper
        require(not any(n == name or n.startswith((name + ".", name + "_of_")) for n in plans), f"Runtime builder {name}")
    require(not any(s["activity"]["name"].startswith("host.") for plan in plans.values()
                    for s in plan["steps"]), "Unexpected host call")


def digit_cases(keys):
    for c in [*map(chr, range(128)), "Ａ", "🎸"]:
        canonical = {"I": "1", "L": "1", "O": "0"}.get(c, c)
        yield dict(entry=PREFIX + "Digit", args=[c], value=str(keys.find(canonical)))


def reject(code, *args):
    p = subprocess.run(["dotnet", DLL, "package", *args], cwd=ROOT, capture_output=True, timeout=60)
    require(p.returncode == 1 and code.encode() in p.stderr and not p.stdout, (code, p.stderr[:400]))


def second_type(folder, text):
    # Exercise these same declarations with a second type and runtime updates.
    source = folder / "Letters.gv"
    source.write_text(text + """
private const Page<char> Letters = Page<char>('a', 'b', 'c', 'd', 'e', 'f', 'g', 'h');
private const char Mark = At<char>(Letters, 2, '?');
public char Replace(int i, int j) {
    return At<char>(With<char>(Letters, i, Mark), j, '?');
}
""")
    path = folder / "letters.json"
    path.write_bytes(run("dotnet", DLL, "package", source))
    rows = []
    for i in range(-1, 9):
        for j in range(-1, 9):
            expected = "?" if not 0 <= j < 8 else "c" if i == j else "abcdefgh"[j]
            rows.append(dict(entry=PREFIX + "Replace", args=[str(i), str(j)], value=expected))
    for mode in (True, False):
        serve(path, rows, mode, command=("dotnet", HOST, "--serve"))


def decoder_checks(folder, keys):
    text = DECODER.read_text()
    require(text.count('"' + keys + '"') == 1, "Decoder input must match the encoder alphabet")
    second_type(folder, text)
    current = folder / "Alphabet.gv"
    plan = folder / "digits.json"
    for alphabet in (keys, keys[::-1]):
        current.write_text(text.replace(keys, alphabet))
        data = run("dotnet", DLL, "package", "--const-iterations", "528", current)
        verify_pages(data, alphabet)
        plan.write_bytes(data)
        rows = list(digit_cases(alphabet))
        for mode in (True, False):
            serve(plan, rows, mode, command=("dotnet", HOST, "--serve"))
    reject("GV2080", "--const-iterations", "527", DECODER)
    for broken in (keys[1:], keys[1] + keys[1:], keys[:-1] + "U", keys + "A"):
        current.write_text(text.replace(keys, broken))
        reject("GV2015", current)
    print("PASS alphabet and reverse, duplicate, missing, excluded, extra, iteration boundary 527/528")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    args = parser.parse_args()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-m:2", "-nr:false", "-v:q")
    keys, = re.findall(r'const string Alphabet = "([0-9A-Z]+)"', (LIB / "Codec.gv").read_text())
    client = SAMPLE / "Parse.gv"
    require(client.read_text().replace("import Incursa.FastDigits;\n", "") == (SCALARS / "Parse.gv").read_text(),
            "Parser differs beyond its decoder import")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp", prefix="seventh-") as temp:
        d = Path(temp)
        decoder_checks(d, keys)
        service = d / "seventh"
        service.mkdir()
        cases = oracle(d / "oracle", args.types.resolve())
        digits = run("dotnet", d / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(cases))
        require((len(cases), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        app = [LIB / "Codec.gv", client, DECODER, LIB / "Generation.gv"]
        modules = pin(service, LIBRARIES)
        parts = [part for files in LIBRARIES.values() for part in files]
        for label, rows, record in [("full", cases, False), ("records", records + extra, True)]:
            check(service, app, label, rows, modules, parts, record, search=False)
            verify_pages((service / (label + ".back.json")).read_bytes(), keys)
        print("PASS source vs pinned BCL packages, rejected stale pins and restored page values")


if __name__ == "__main__":
    main()
