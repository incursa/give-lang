# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Give radix formatting, canonical parsing and a consumer of the pinned module."""
from hashlib import sha256
from pathlib import Path
from random import Random
from tempfile import TemporaryDirectory

from Binary.check import LIB, project, run, serve

HERE = Path(__file__).resolve().parent / "Radix"
DIGITS = "0123456789abcdefghijklmnopqrstuvwxyz"


def spelling(n, radix):
    digits = []
    magnitude = abs(n)
    while magnitude:
        magnitude, digit = divmod(magnitude, radix)
        digits.append(DIGITS[digit])
    return ("-" if n < 0 else "") + ("".join(reversed(digits)) or "0")


def words():
    rng = Random(101)
    for signed in (False, True):
        suffix = "Int64" if signed else "UInt64"
        parser = "Give.Radix.TryParseRadix" + suffix
        formatter = "Give.Radix.FormatRadix" + suffix
        kind = "ParsedInteger" if signed else "ParsedWord"
        low, high = (-(1 << 63), (1 << 63) - 1) if signed else (0, (1 << 64) - 1)
        for base in range(2, 37):
            numbers = {low, low + 1, 0, 1, base - 1, base, base + 1, high - 1, high}
            numbers.update(rng.randint(low, high) for _ in range(24))
            if signed:
                numbers.update([-base, -1])
            for n in sorted(numbers):
                s = spelling(n, base)
                yield formatter, [n, base], s
                yield parser, [s, base], dict(type=kind, fields=dict(ok=True, value=str(n)))
            invalid = ["", " ", "1 ", " 1", "01", "00", "-0", "-01", "+1", "-", "--1", "1-",
                       "A", "ß", "１", "1\0", "1_1", "🙂", "9"*66, spelling(high + 1, base),
                       spelling(low - 1, base), (DIGITS + "!")[base]]
            for s in invalid:
                yield parser, [s, base], dict(type=kind, fields=dict(ok=False, value="0"))
        for base in (-2147483648, -1, 0, 1, 37, 2147483647):
            yield parser, ["0", base], None
            yield formatter, [0, base], None


def keys():
    rng = Random(102)
    for n in [0, 1, 35, 36, (1 << 64) - 1] + [rng.getrandbits(64) for _ in range(100)]:
        key = "k-" + spelling(n, 36)
        yield "StorageKey.FromId", [n], key
        yield "StorageKey.ToId", [key], n
    for s in ("", "k-", "k-00", "k-+1", "k-3w5e11264sgsg", "k-a\0", "k-Z", "K-0", "k-ß",
              "k-01", "k-🙂", "🙂k-", "k-" + "1"*14, "k-1 ", "x-1", "k-０"):
        yield "StorageKey.ToId", [s], None


def check(folder):
    library, client = HERE / "Radix.gv", HERE / "StorageKey.gv"
    rows = list(words())
    routes = [item for name in sorted({r[0] for r in rows})
              for item in ("--record-entry" if ".TryParse" in name else "--entry", name)]
    plan = folder / "radix.json"
    plan.write_bytes(run("dotnet", LIB, "package", *routes, library))
    serve(plan, rows)
    module = folder / "Give.Radix.module"
    source = project(folder, "Radix", library.read_text())
    module.write_bytes(run("dotnet", LIB, "pack", "Give.Radix", source))
    pin = sha256(module.read_bytes()).hexdigest()
    entries = ["--entry", "StorageKey.FromId", "--entry", "StorageKey.ToId"]
    original = run("dotnet", LIB, "package", *entries, library, client)
    linked = run("dotnet", LIB, "package", *entries, "--module", module, pin, client)
    if original != linked:
        raise AssertionError("Differing storage key implementations")
    run("dotnet", LIB, "package", *entries, "--module", module, "0"*64, client, reject=b"pin")
    plan = folder / "storage-keys.json"
    plan.write_bytes(linked)
    serve(plan, list(keys()))


if __name__ == "__main__":
    with TemporaryDirectory() as tmp:
        check(Path(tmp))
