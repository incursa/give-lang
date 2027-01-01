# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare indexed and single-pass FastId decoders on the same C# and service cases."""
import argparse
from base64 import b64encode
from hashlib import sha256
import json
import re
import string
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from compare import PARTS, ROOT, SOURCE, oracle, project, require, run, serve
from rewrite import count_lines, record_cases

BCL = ROOT / "Experiments/TypesBcl"
LIBRARIES = {
    "Incursa.Parsing": [BCL / "Parsing/Integers.gv", BCL / "Parsing/Scalars.gv"],
    "Give.Binary": [BCL / "Binary/Endian.gv"],
    "Give.Characters": [BCL / "Characters/Characters.gv"],
}
LIB = SOURCE / "library"
SCALARS = SOURCE / "scalars"
ORIGINAL = [LIB / (name + ".gv") for name in PARTS]
DLL = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
MODEL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"


def pin(d, libraries):
    args = []
    for name, parts in libraries.items():
        sources = []
        for part in parts:
            copy = d / part.name
            project(copy, part.read_text())
            sources.append(copy)
        module = d / (name + ".json")
        module.write_bytes(run("dotnet", DLL, "pack", name, *sources))
        args.extend(["--module", module, sha256(module.read_bytes()).hexdigest()])
    return args


def check(d, app, label, rows, pinned, sources, record, search, *, table=None):
    roots = sorted({case["entry"] for case in rows})
    options = [arg for name in roots for arg in ("--record-entry" if record else "--entry", name)]
    client = app if record else [*app, SOURCE / "Api.gv"]
    path, text, binary, restored = [d / (label + ext) for ext in (".json", ".gasm", ".gmb", ".back.json")]
    path.write_bytes(run("dotnet", DLL, "package", *options, *sources, *client))
    require(json.loads(path.read_bytes())["exports"] == roots, f"{label} exported unexpected routes")
    require(path.read_bytes() == run("dotnet", DLL, "package", *options, *pinned, *client),
            f"{label} package differs across dependency forms")
    for old, new in ((path, text), (text, binary), (binary, restored)):
        run("dotnet", MODEL, "characters" if table is None else "bytes", old, new)
    require(path.read_bytes() == restored.read_bytes(), f"{label} failed model round trip")
    plans = [item for body in json.loads(path.read_bytes())["bodies"] for item in body["exports"]]
    slots = sum(len(item["plan"]["steps"]) for item in plans)
    if table is not None:
        ops = [step["activity"] for item in plans for step in item["plan"]["steps"]]
        require([a["bytes"] for a in ops if a["name"] == "Bytes"] == [b64encode(table).decode("ascii")],
                "Expected one immutable copy of the derived alphabet")
        require(not any(a["name"] in ("Unhex", "ReplaceByte", "ConcatBytes") for a in ops),
                "Unexpected runtime table construction")
    if d.name == "table":
        decoders = [item["name"] for item in plans for step in item["plan"]["steps"]
                    if step["activity"]["name"] == "Unhex"]
        require(decoders == ["Incursa.Ids.TryDecode"], f"Expected one table producer outside the loop: {decoders}")
    print(d.name, label, "activities", slots, "JSON / text / compact bytes",
          *(p.stat().st_size for p in (path, text, binary)))
    for mode in (True, False):
        serve(restored, rows, mode, command=("dotnet", HOST, "--serve"))
    if not record:
        return
    check_visits(restored, rows, search)
    for i in range(2, len(pinned), 3):
        bad = list(pinned)
        bad[i] = "0" * 64
        result = subprocess.run(["dotnet", DLL, "package", *options, *bad, *client], cwd=ROOT,
                                capture_output=True, timeout=60)
        require(result.returncode == 1 and b"incorrect SHA-256 pin" in result.stderr and not result.stdout,
                (bad[i-1], result.returncode, result.stderr[:200]))


def check_visits(path, rows, search):
    # Count outer visits, alphabet scans (if any) and the 64-bit transpose.
    # Require success at the exact budget and exhaustion one visit below it.
    entry = "Incursa.Ids.TryDecode"
    expected = {c["args"][0]: c["value"] for c in rows if c["entry"] == entry}
    for spelling, outer, scans, transpose in [
        ("!ZZZ", 1, 0, 0), ("Z", 1, 32, 64), ("O", 1, 0, 64),
        ("80", 2, 0, 64), ("U", 1, 32, 0), ("FZZZZZZZZZZZZ", 13, 16 + 12 * 32, 64),
        (" FZZZZZZZZZZZZ", 0, 0, 0),
    ]:
        count = outer + transpose + (scans if search else 0)
        payload = json.dumps(dict(id="0", entry=entry, args=[spelling])).encode()
        for mode in (["--checked"], ["--workers", "4"]):
            for budget in range(max(0, count - 1), count + 1):
                row = json.loads(run("dotnet", HOST, "--serve", path, *mode, "--iteration-limit", str(budget),
                                     data=payload))
                if budget == count:
                    require(row["failure"] is None and row["value"] == expected[spelling], (spelling, budget, row))
                else:
                    require(row["failure"] == "IterationLimit" and row["value"] is None, (spelling, budget, row))
        print("PASS", path.parent.name, repr(spelling), "visits", count)


def check_table():
    # Derive the 26 bytes from the encoder, independently of the Give decoder.
    alphabet, = re.findall(r'const string Alphabet = "([0-9A-Z]+)"', (LIB / "Codec.gv").read_text())
    require(len(set(alphabet)) == len(alphabet) == 32, "Crockford alphabet must contain 32 distinct digits")
    values = dict(zip(alphabet, range(32)))
    values.update(I=1, L=1, O=0)
    expected = bytes(values.get(c, 255) for c in string.ascii_uppercase)
    literal, = re.findall(r'Unhex\("([0-9A-Fa-f]+)"\)', (SCALARS / "table/Parse.gv").read_text())
    require(bytes.fromhex(literal) == expected, "A–Z lookup differs from encoder and alias rules")
    return expected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--types", type=Path, default=ROOT.parent / "types")
    args = parser.parse_args()
    table = check_table()
    for name in ("Library", "RequestHost", "ModelLanguage/Tool"):
        subprocess.run(["dotnet", "build", ROOT / "Experiments" / name, "-c", "Release", "-v:q"],
                       cwd=ROOT, check=True, timeout=180)
    with TemporaryDirectory() as temp:
        d = Path(temp)
        cases = oracle(d / "oracle", args.types.resolve())
        digits = run("dotnet", d / "oracle/bin/Release/net10.0/Oracle.dll", "--digits")
        extra = list(record_cases(json.loads(line) for line in digits.splitlines()))
        records = list(record_cases(cases))
        require((len(cases), len(records), len(extra)) == (4609, 3096, 792), "Unexpected C# corpus size")
        print("C# full / typed / extra typed", len(cases), len(records), len(extra))
        for version in ("indexed", "direct", "alphabet", "table", "frozen", "built"):
            directory = d / version
            directory.mkdir()
            libraries = dict(LIBRARIES)
            search = version == "alphabet"
            if search:
                libraries["Give.Characters"] = [*libraries["Give.Characters"], BCL / "Characters/Search.gv"]
            app = ORIGINAL
            if version == "table":
                app = [LIB / "Codec.gv", SCALARS / "table/Parse.gv", LIB / "Generation.gv"]
            elif version != "indexed":
                digit = SCALARS / {"direct":"Direct.gv", "alphabet":"search/Alphabet.gv",
                                   "frozen":"frozen/Alphabet.gv", "built":"built/Alphabet.gv"}[version]
                app = [LIB / "Codec.gv", SCALARS / "Parse.gv", digit, LIB / "Generation.gv"]
            print(version, "application lines", sum(map(count_lines, app)))
            modules = pin(directory, libraries)
            parts = [part for files in libraries.values() for part in files]
            expected = table if version in ("frozen", "built") else None
            check(directory, app, "full", cases, modules, parts, False, search, table=expected)
            check(directory, app, "records", records + extra, modules, parts, True, search, table=expected)
            if version == "built":
                for label in ("full", "records"):
                    require((directory / (label + ".gmb")).read_bytes() == (d / "frozen" / (label + ".gmb")).read_bytes(),
                            f"{label} model differs between a literal and the encoder-derived lookup")
        for directory in (SOURCE, SOURCE / "primitives", SOURCE / "library"):
            counts = [count_lines(directory / (p + ".gv")) for p in PARTS]
            print(directory.name, *counts, "total application lines", sum(counts))


if __name__ == "__main__":
    main()
