# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check ordinary Give parsers against .NET and canonical decimal spellings."""
from base64 import b64encode
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
from random import Random
import re
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
MODEL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
TYPES = [prefix + str(width) for width in (8, 16, 32, 64) for prefix in ("Int", "UInt")]


def run(*args, data=b""):
    return subprocess.run(["dotnet", *args], input=data, stdout=subprocess.PIPE,
                          cwd=ROOT, check=True, timeout=180).stdout


def inputs():
    yield from ["", "+", "-", "0", "-0", "-00", "+000", "0001", "0.00", "1e3", "1_0",
                "1,000", "0xff", "(1)", "−1", "１０", "١", "𝟘", "80", "1\0 ", "1 \0\0",
                "9" * 200, "0" * 300 + "42", "\0", "true", "false", "TRUE", "False", "aBcD",
                "🎸", "é", "e\u0301", "a\n", "💡\0", bytes(range(256)).hex()]
    for width in (8, 16, 32, 64):
        for boundary in (-(1 << (width-1)), 1 << (width-1), 1 << width):
            for delta in (-2, -1, 0, 1):
                n = boundary + delta
                yield str(n)
                yield f" {n:+025d}\t\0"
    for code in [*range(128), 0x85, 0xa0, 0x2007, 0x2028, 0x3000, 0xfeff, 0x10ffff]:
        yield chr(code)
        yield chr(code) + "3"
        yield "3" + chr(code)
    for left, digits, right in product(["", " ", "+", "- ", "\t-", "\0", "++"],
                                       ["0", "9", "00", "1 2"], ["", " ", "\0", "\0\t", "\r\n\0"]):
        yield left + digits + right
    rng = Random(20261215)
    for _ in range(128):
        n = rng.getrandbits(rng.randrange(1, 66))
        yield str(n if rng.randrange(2) else -n)


def cases():
    samples = list(dict.fromkeys(inputs()))
    rows = json.loads(run("fsi", "--exec", HERE / "Oracle.fsx", data=json.dumps(samples).encode()))
    if len(rows) != len(samples) or any(len(row) != len(TYPES) for row in rows):
        raise RuntimeError("Incomplete .NET integer oracle")
    for s, row in zip(samples, rows):
        for name, decimal in zip(TYPES, row):
            yield name, "", s, decimal is not None, decimal or "0"
            # The invariant integer formatter emits the unique canonical form.
            ok = decimal == s
            yield name, "Strict", s, ok, decimal if ok else "0"
        yield "Char", "", s, len(s) == 1, s if len(s) == 1 else "\0"
        yield "Bool", "", s, s in ("true", "false"), s == "true"
        yield "Bit", "", s, s in ("0", "1"), "1" if s == "1" else "0"
        ok = re.fullmatch(r"(?:[0-9a-fA-F]{2})*", s) is not None
        yield "Hex", "", s, ok, b64encode(bytes.fromhex(s)).decode() if ok else ""


def verify(plan, cases, *options):
    pending = {str(i): case for i, case in enumerate(cases)}
    frames = "".join(json.dumps(dict(id=i, entry="Incursa.Parsing.TryParse" + name + suffix,
                                    args=[s])) + "\n" for i, (name, suffix, s, _, _) in pending.items())
    for line in run(HOST, "--serve", plan, *options, data=frames.encode()).splitlines():
        actual = json.loads(line)
        name, suffix, s, ok, v = pending.pop(actual["id"])
        value = dict(type="Parsed" + name, fields=dict(ok=ok, value=v))
        expected = dict(id=actual["id"], failure=None, calls=[], publication=None, value=value)
        if actual != expected or type(actual["value"]["fields"]["value"]) is not type(v):
            raise RuntimeError((name, suffix, repr(s[:100]), expected, actual))
    if pending:
        raise RuntimeError(f"Missing {len(pending)} replies")
    print("PASS", plan.name, *options, len(cases), "replies", flush=True)


def pinned_consumer(d, samples):
    for name in ("Integers.gv", "Scalars.gv", "Read.gv"):
        source = ("namespace Consumer; import Incursa.Parsing;\n"
                  "public ParsedInt64 main(string s) { return TryParseInt64(s); }\n"
                  if name == "Read.gv" else (HERE / name).read_text())
        (d / name).write_text(source)
        (d / (name + ".json")).write_text(json.dumps({"schema": "give.project.v3", "source": name}))
    module = d / "library.json"
    module.write_bytes(run(LIB, "pack", "Incursa.Parsing", d / "Integers.gv", d / "Scalars.gv"))
    pin = sha256(module.read_bytes()).hexdigest()
    linked = d / "linked.json"
    linked.write_bytes(run(LIB, "link", module, pin, d / "Read.gv"))
    bad = subprocess.run(["dotnet", LIB, "link", module, "0" * 64, d / "Read.gv"],
                         cwd=ROOT, capture_output=True, timeout=60)
    if bad.returncode == 0 or bad.stdout or b"incorrect SHA-256 pin" not in bad.stderr:
        raise RuntimeError("Expected stale module pin rejection")
    subset = [case for case in samples if case[:2] == ("Int64", "")]
    subset.extend([("Int64", "", "0" * 65536 + "7", True, "7"),
                   ("Int64", "", "1" + " " * 65536 + "x", False, "0")])
    for mode in (["--checked"], []):
        verify(linked, subset, "--scalar", "Incursa.Parsing.TryParseInt64", *mode)


def main():
    for project in ("Library", "RequestHost", "ModelLanguage/Tool"):
        run("build", ROOT / "Experiments" / project, "-c", "Release", "-v:q")
    samples = list(cases())
    entries = sorted({"Incursa.Parsing.TryParse" + n + suffix for n, suffix, *_ in samples})
    options = [arg for entry in entries for arg in ("--record-entry", entry)]
    with TemporaryDirectory(dir=HERE) as tmp:
        d = Path(tmp)
        plan, text, compact, restored = (d / f for f in ("parse.json", "parse.gasm", "parse.gmb", "back.json"))
        plan.write_bytes(run(LIB, "package", *options, HERE / "Integers.gv", HERE / "Scalars.gv"))
        for src, dst in ((plan, text), (text, compact), (compact, restored)):
            run(MODEL, "recovery", src, dst)
        if plan.read_bytes() != restored.read_bytes():
            raise RuntimeError("Model changed during conversion")
        print("PASS", len(entries), "parsers, JSON / text / compact bytes",
              *(p.stat().st_size for p in (plan, text, compact)), flush=True)
        verify(plan, samples, "--checked")
        verify(restored, samples, "--workers", "4")
        pinned_consumer(d, samples)


if __name__ == "__main__":
    main()
