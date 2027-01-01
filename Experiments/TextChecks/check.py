# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare generated text programs with an independent oracle, the CLI and Wasm."""

import argparse
import base64
import binascii
import json
from pathlib import Path
import random
import re
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TEXT = ROOT / "Experiments" / "Text"
LIMIT = 1 << 20
LINES = 1 << 16
SEED = 20261212
# ECMAScript WhiteSpace and LineTerminator. Python's default strip also removes U+0085.
SPACE = ("\t\n\v\f\r \u00a0\u1680" + "".join(map(chr, range(0x2000, 0x200B)))
         + "\u2028\u2029\u202f\u205f\u3000\ufeff")


class Rejected(Exception):
    """The text contract rejects this input or an intermediate value."""


def units(text):
    return len(text.encode("utf-16-be")) // 2


def validate(value):
    if isinstance(value, list):
        if len(value) > LINES or sum(map(units, value)) > LIMIT:
            raise Rejected
    elif (units(value) if isinstance(value, str) else len(value)) > LIMIT:
        raise Rejected


def apply(op, a, b=None):
    match op:
        case "Trim":
            return a.strip(SPACE)
        case "Utf8":
            return a.encode("utf-8")
        case "DecodeUtf8":
            return a.decode("utf-8")
        case "Hex":
            return a.hex()
        case "Unhex":
            if len(a) % 2 or not re.fullmatch("[0-9a-fA-F]*", a):
                raise Rejected
            return bytes.fromhex(a)
        case "Base64":
            return base64.b64encode(a).decode("ascii")
        case "Unbase64":
            data = base64.b64decode(a.encode("ascii"), validate=True)
            if base64.b64encode(data).decode("ascii") != a:
                raise Rejected
            return data
        case "SplitLines":
            return re.split(r"\r\n|[\r\n]", a)
        case "TrimLines":
            return [line.strip(SPACE) for line in a]
        case "NonEmpty":
            return [line for line in a if line]
        case "Distinct":
            return list(dict.fromkeys(a))
        case "Reverse":
            return a[::-1]
        case "Sort":
            return sorted(a, key=lambda line: line.encode("utf-16-be"))
        case "JoinLines":
            return "\n".join(a)
        case "Concat" | "ConcatBytes" | "AppendLines":
            return a + b
        case _:
            raise AssertionError(f"Unknown oracle operation {op}")


def expected(steps, result, text):
    # This plan comes from the fixture generator, never from app.json.
    try:
        validate(text)
        slots = [text]
        for op, *operands in steps:
            value = apply(op, *(slots[i] for i in operands))
            validate(value)
            slots.append(value)
        output = slots[result]
        if not isinstance(output, str):
            raise AssertionError("Fixture did not produce text")
        return output
    except (Rejected, UnicodeError, binascii.Error):
        return None


def render(steps, result):
    names = ["source"]
    lines = ["text main(text source) {"]
    for op, *refs in steps:
        name = f"v{len(names)}"
        args = ", ".join(names[i] for i in refs)
        lines.append(f"    var {name} = {op}({args});")
        names.append(name)
    return "\n".join([*lines, f"    return {names[result]};", "}", ""])


def chain(*ops):
    return [(op, i) for i, op in enumerate(ops)]


def programs():
    rng = random.Random(SEED)
    alphabet = ["\0", "é", "e\u0301", "😀", "\U0010ffff", "\ue000", "\ufeff", "Z", "\r", "\n",
                "\r\n", "\u2028", "\u0085", "\u200b", "\u3000"]
    samples = ["", "\ufeff\ufeffA\0😀", "X\r\n\r\nY\rZ\n", "\r\r\n\n", SPACE + "X" + SPACE,
               "\u0085\u200b\u180e", "\ue000\n😀\né\ne\u0301\n😀\n\U0010ffff\n\n "]
    samples += ["".join(rng.choices(alphabet, k=n)) for n in (3, 11, 29, 73)]
    yield "identity", [], samples + ["\u0800" * LIMIT, "\u0800" * (LIMIT + 1)]
    yield "trim", chain("Trim"), samples
    yield "utf8", chain("Utf8", "DecodeUtf8"), samples
    yield "format", [("Utf8", 0), ("Hex", 1), ("Base64", 1), ("Concat", 2, 3)], samples
    yield "unhex", chain("Unhex", "Hex"), [
        "", "00Ff", "Aa", "0", "0x01", "aa bb", "aa\n", "abcdefg0", "＋0", "１２", "😀"]
    yield "decode", chain("Unhex", "DecodeUtf8"), [
        "efbbbf41", "efbfbdf09f9880", "f48fbfbf", "00", "80", "c080", "e08080", "eda080",
        "f0808080", "f4908080", "f09f98", "ff", "c3", "e228a1"]
    yield "base64", chain("Unbase64", "Hex"), [
        "", "Zg==", "Zm8=", "Zm9v", "/w==", "+/8=", "Zg", "Zg=", "Zh==", "Zm9=", "/x==",
        "Zg===", "Zm9v=", "Z g==", "Zg==\n", "Zg==AA==", "____", "AA-A", "A===", "😀"]
    yield "newlines", chain("SplitLines", "JoinLines"), samples
    yield "filter", chain("SplitLines", "NonEmpty", "Distinct", "JoinLines"), samples
    yield "ordered", chain("SplitLines", "TrimLines", "NonEmpty", "Distinct", "Sort", "JoinLines"), samples
    # The original collection is reused after sorting and reversing two branches.
    yield "fork", [("SplitLines", 0), ("Sort", 1), ("Reverse", 1), ("AppendLines", 2, 3),
                   ("AppendLines", 4, 1), ("JoinLines", 5)], samples
    yield "reuse", [("Utf8", 0), ("ConcatBytes", 1, 1), ("DecodeUtf8", 2),
                    ("Trim", 0), ("Concat", 4, 3)], samples
    yield "bytesFork", [("Trim", 0), ("Utf8", 0), ("Utf8", 1), ("ConcatBytes", 3, 2),
                        ("DecodeUtf8", 4)], [" a ", "\ufeff😀", "b\n"]
    for i in range(6):
        ops = rng.sample(["TrimLines", "NonEmpty", "Distinct", "Sort", "Reverse"], k=4)
        yield f"order{i}", chain("SplitLines", *ops, "JoinLines"), [samples[6], samples[-1]]

    # Use a shortening consumer after expansion to catch final-result-only validation.
    yield "textUnits", chain("Trim"), ["😀" * (LIMIT // 2), "😀" * (LIMIT // 2) + " "]
    yield "byteUnits", chain("Utf8", "DecodeUtf8"), ["😀" * (LIMIT // 4), "😀" * (LIMIT // 4) + "x"]
    yield "textDouble", [("Concat", 0, 0), ("Trim", 1)], [" " * (LIMIT // 2 + i) for i in (0, 1)]
    yield "byteDouble", chain("Utf8") + [("ConcatBytes", 1, 1), ("DecodeUtf8", 2)], [
        "é" * (LIMIT // 4 + i) for i in (0, 1)]
    yield "hexUnits", chain("Utf8", "Hex", "Unhex", "DecodeUtf8"), ["a" * (LIMIT // 2 + i) for i in (0, 1)]
    yield "base64Units", chain("Utf8", "Base64", "Unbase64", "DecodeUtf8"), [
        "a" * (LIMIT * 3 // 4 + i) for i in (0, 1)]
    yield "lineCount", chain("SplitLines", "NonEmpty", "JoinLines"), ["\n" * (LINES - 1), "\r\n" * LINES]
    repeat = [("SplitLines", 0), ("AppendLines", 1, 1)]
    yield "lineDouble", repeat + [("Distinct", 2), ("JoinLines", 3)], [
        "\n" * (LINES // 2 - 1), "\n" * (LINES // 2), "z" * (LIMIT // 2), "z" * (LIMIT // 2 + 1)]
    yield "joinUnits", repeat + [("JoinLines", 2)], ["z" * (LIMIT // 2 - 1), "z" * (LIMIT // 2)]
    yield "steps256", chain(*(["Trim"] * 256)), ["\ufeff  bounded 🐝  "]


def invalid_programs():
    body = "text main(text source){var x = %s;return x;}"
    for i, expr in enumerate(["Trim()", "Trim(source,source)", "Concat(source)", "Trim(absent)",
                              "Trim(SplitLines(source))", "Hex(source)", "SplitLines(source)", "Unknown(source)",
                              "ConcatBytes(source,source)", "Trim(source", "Trim(x)"]):
        yield f"expression{i}", body % expr
    yield "serial", "serial " + body % "Trim(source)"
    yield "signature", "text main(bytes source){var x=Hex(source);return x;}"
    yield "cycle", body % "Loop(source)" + " text Loop(text p){var y=Loop(p);return y;}"
    yield "unusedBad", body % "Trim(source)" + " text Bad(text x){var b=Missing(x);return b;}"
    yield "duplicate", "text main(text s){var x=Trim(s);var x=Trim(s);return x;}"
    yield "steps257", render(chain(*(["Trim"] * 257)), 257)
    # The main body fits. Calling the helper twice expands to 258 operations.
    helper = render(chain(*(["Trim"] * 129)), 129).replace("text main(", "text Large(")
    yield "expanded", ("text main(text s){var x=Large(s);var y=Large(x);return y;}\n" + helper)
    yield "indirectCycle", (body % "A(source)" + " text A(text s){var a=B(s);return a;}"
                            + " text B(text s){var b=A(s);return b;}")


def check_oracle():
    # Pin tricky semantics with literals independent of Python's codec and sort defaults.
    vectors = [
        (chain("Unbase64", "Hex"), "Zg==", "66"),
        (chain("Unbase64", "Hex"), "Zh==", None),
        (chain("Unhex", "DecodeUtf8"), "efbbbf00", "\ufeff\0"),
        (chain("Unhex", "DecodeUtf8"), "eda080", None),
        (chain("Trim"), "\ufeff\u0085 \n", "\u0085"),
        (chain("SplitLines", "Sort", "JoinLines"), "\ue000\r\n😀\rA\n", "\nA\n😀\n\ue000"),
        (chain("SplitLines", "Distinct", "JoinLines"), "é\ne\u0301\né", "é\ne\u0301"),
    ]
    for steps, text, want in vectors:
        if expected(steps, len(steps), text) != want:
            raise AssertionError(f"Oracle mismatch for {steps} on {text!r}")


def helpers():
    source = """text main(text source) {
    var buf = Encode(source);
    var left = Base64(buf);
    var right = Hex(buf);
    var both = Pair(right, left);
    var rows = Rows(both);
    var joined = JoinLines(rows);
    var alias = joined;
    var ignored = Reverse(rows);
    return alias;
}
bytes Encode(text data) { var buffer = Utf8(data); return buffer; }
text Pair(text a, text b) { var result = Concat(a, b); return result; }
lines Rows(text data) { var items = SplitLines(data); return items; }
"""
    steps = [("Utf8", 0), ("Base64", 1), ("Hex", 1), ("Concat", 3, 2), ("SplitLines", 4),
             ("JoinLines", 5), ("Reverse", 5)]
    return source, steps, 6, ["", "é😀", "\ufeffa\r\nb"]


def invoke(command, data=b"", reject=False, context=""):
    run = subprocess.run(command, input=data, capture_output=True, timeout=60)
    if run.returncode != int(reject) or (reject and (run.stdout or not run.stderr.strip())):
        raise AssertionError(f"{context}: expected status {int(reject)}, got {run.returncode} "
                             f"running {command}, stdout={run.stdout[:100]!r}, stderr={run.stderr[:600]!r}")
    return run.stdout


def plan(path, source, steps, result):
    app = json.loads(path.read_bytes())
    actual = [(s["op"], s["left"], s.get("right")) for s in app["steps"]]
    wanted = [(op, args[0], args[1] if len(args) == 2 else None) for op, *args in steps]
    if (app["source"], actual, app["result"]) != (source, wanted, result):
        raise AssertionError(f"{path}: expected slots {wanted} -> {result}, received {actual} -> {app['result']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--no-build", action="store_true", help="Use the existing Release build of Text.")
    parser.add_argument("--filter", nargs="+", metavar="PROGRAM",
                        help="Run selected generated programs plus the helper, nested call and rejection checks.")
    args = parser.parse_args()
    check_oracle()
    project = TEXT / "Text.csproj"
    if not args.no_build:
        subprocess.run(["dotnet", "build", project, "-c", "Release"], check=True, timeout=180)
    cli = ["dotnet", TEXT / "bin" / "Release" / "net10.0" / "Monad.Text.dll"]
    scratch = ROOT / "tmp"
    scratch.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=scratch, prefix="text-checks-") as tmp:
        root = Path(tmp)
        count = rejected = modules = 0
        operations = set()

        def check(name, source, steps, result, inputs):
            nonlocal count, rejected, modules
            path = root / (name + ".msf")
            path.write_bytes(source.encode())
            out = root / name
            invoke([*cli, "build", path, out])
            plan(out / "app.json", source, steps, result)
            cases = []
            for i, text in enumerate(inputs):
                want = expected(steps, result, text)
                context = f"{name}[{i}]"
                actual = invoke([*cli, "run", path], text.encode(), want is None, context)
                if want is not None and actual != want.encode():
                    raise AssertionError(f"{context}: expected {want[:80]!r} ({units(want)} units), "
                                         f"got {actual[:120]!r} ({len(actual)} bytes)")
                cases.append([text, want])
                count += 1
                rejected += want is None

            # UTF-16 alone can express isolated surrogates. The raw CLI gets malformed bytes below.
            if name == "identity":
                cases.extend([[s, None] for s in ("\ud800", "x\udfff", "\udc00\ud800")])
            payload = json.dumps(dict(steps=steps, result=result, cases=cases)).encode("ascii")
            invoke(["node", HERE / "wasm.cjs", TEXT / "browser.js", out / "app.wasm"], payload, context=name)
            operations.update(step[0] for step in steps)
            modules += 1

        pending = set(args.filter or ())
        for name, steps, inputs in programs():
            if args.filter and name not in pending:
                continue
            pending.discard(name)
            check(name, render(steps, len(steps)), steps, len(steps), inputs)
        if pending:
            parser.error("Unknown generated programs: " + ", ".join(sorted(pending)))
        check("helpers", *helpers())
        check("nested", "text main(text source){var x = Trim(Trim(source));return x;}",
              chain("Trim", "Trim"), 2, ["", "  nested  ", "\ufeff\tvalue\n"])
        check("unused", "text main(text source){var x=Unhex(source);return source;}",
              [("Unhex", 0)], 0, ["ff", "xz"])
        malformed = ["80", "c080", "eda080", "e0a0", "e228a1", "f0808080", "f4908080", "f09f98", "ff"]
        if args.filter and "identity" not in args.filter:
            (root / "identity.msf").write_bytes(render([], 0).encode())
        for raw in malformed:
            invoke([*cli, "run", root / "identity.msf"], bytes.fromhex(raw), True, raw)

        invalid = 0
        for name, source in invalid_programs():
            path = root / (name + ".msf")
            path.write_bytes(source.encode())
            out = root / name
            invoke([*cli, "build", path, out], reject=True, context=name)
            if (out / "app.json").exists() or (out / "app.wasm").exists():
                raise AssertionError(f"{name}: invalid program emitted artifacts")
            invalid += 1

        if not args.filter and len(operations) != 17:
            raise AssertionError(f"Incomplete operation coverage: {operations}")
        surrogates = 3 if not args.filter or "identity" in args.filter else 0
        print(f"PASS seed={SEED}, {modules} Wasm modules, {len(operations)} operations, "
              f"{count} paired cases ({rejected} rejected), {len(malformed)} raw UTF-8 and "
              f"{surrogates} UTF-16 rejections, {invalid} invalid programs")


if __name__ == "__main__":
    main()
