# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run with python3 -B after building Library and RequestHost in Release.

Use --baseline only on phase29 to verify the original dependency link refusal.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from string import ascii_uppercase, digits as decimal_digits
from tempfile import TemporaryDirectory

from check import EXPERIMENTS, LIB, run, serve
from templates import DIGITS_PIN, SERIES_PIN, refused


def oracle(skip_one):
    # Define the decoder alphabet independently by filtering ASCII. Digit
    # itself accepts uppercase letters only, including three input aliases.
    symbols = decimal_digits + "".join(c for c in ascii_uppercase if c not in "ILOU")
    positions = {key: i for i, key in enumerate(symbols)}
    if skip_one:
        del positions["1"]
    aliases = {"O": "0", "I": "1", "L": "1"}
    inputs = [chr(i) for i in range(128)] + ["é", "０", "🎸", chr(0x10ffff)]
    return [(c, str(positions.get(aliases.get(c, c), -1)), None) for c in inputs]


def probe(work, baseline):
    def save(name, data):
        path = work / name
        path.write_bytes(data)
        return path

    def source(name, data):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, data)

    def pack(name, path, *deps):
        data = run(LIB, "pack", *deps, name, path)
        return save(name + ".module", data), sha256(data).hexdigest()

    def package(route, sources, pins, rows):
        plain = run(LIB, "package", "--entry", route, *sources)
        sealed = run(LIB, "package", *pins, "--entry", route, sources[-1])
        if plain != sealed:
            raise AssertionError((route, "source and pinned packages differ"))
        return serve(save(route + ".package", sealed), route, rows)

    original = (EXPERIMENTS / "ArrayExamples/Series.gv").read_bytes()
    alphabet = source("Alphabet.gv", (EXPERIMENTS.parent / "examples/fastid/array/Alphabet.gv").read_bytes())
    client = source("Decoder.gv", b"""namespace Decoder;
import Incursa.FastDigits;
public int main(char c) { return Digit(c); }
""")
    # Change only the write at address 1 in a temporary copy. The unmodified
    # FastId builder now leaves that cell at -1 for '1', 'I' and 'L'.
    write = b"return Series<T>(ReplaceAt(xs.values, n, value));"
    if original.count(write) != 1:
        raise AssertionError("Expected exactly one Change implementation")
    changed = original.replace(write, b"if (n == 1) { return xs; }\n    " + write)

    def exercise(series, deps, module, skip_one):
        root, pin = module
        info = json.loads(root.read_bytes())
        if (info["schema"] != "give.module.v22" or info["sources"] != [alphabet.read_text(encoding="utf-8")]
                or info["dependencies"] != [dict(name="Collections", sha256=deps[-1])]):
            raise AssertionError("Expected the unchanged FastId source with its exact Series dependency")
        rows = oracle(skip_one)
        count = package("Incursa.FastDigits.Digit", [series, alphabet], deps, rows)
        count += package("Decoder.main", [series, alphabet, client], [*deps, "--module", root, pin], rows)
        args = ["link", *deps, root, pin, client]
        if baseline:
            refused("MS5299 Template libraries require a package consumer before scalar relocation.", *args)
        else:
            linked = save("Decoder.linked", run(LIB, *args))
            count += serve(linked, "Decoder.main", rows, scalar=True)
        return count

    series = source("Series.gv", original)
    deps = ["--module", *pack("Collections", series)]
    module = pack("Incursa.FastDigits", alphabet, *deps)
    if (deps[-1], module[1]) != (SERIES_PIN, DIGITS_PIN):
        raise AssertionError(("Unexpected Series or FastId pin", deps[-1], module[1]))
    refused("MS5299 Missing pinned module 'Collections' for 'Incursa.FastDigits'.", "link", *module, client)
    count = exercise(series, deps, module, skip_one=False)

    # Reuse the same paths. A fresh leaf pin cannot authorize an old importer.
    series = source("Series.gv", changed)
    deps = ["--module", *pack("Collections", series)]
    stale = "MS5299 Stale pin for module 'Collections' imported by 'Incursa.FastDigits'."
    refused(stale, "link", *deps, *module, client)
    refused(stale, "package", *deps, "--module", *module, client)
    updated = pack("Incursa.FastDigits", alphabet, *deps)
    refused("MS5299 Oversize module or incorrect SHA-256 pin.", "link", *deps, *module, client)
    return count + exercise(series, deps, updated, skip_one=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", action="store_true")
    baseline = parser.parse_args().baseline
    with TemporaryDirectory() as directory:
        replies = probe(Path(directory), baseline)
    print("PASS FastId", "baseline refusals" if baseline else "dependency links",
          "and stale pins,", replies, "checked and prepared replies")
