# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Standalone template links. Build Library and RequestHost in Release first.

Run python3 -B Experiments/TypesBcl/ArrayDomainProbes/templates.py from the root.
Use --baseline only to reproduce the pre-linker rejection on the original compiler.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from check import EXPERIMENTS, LIB, run, serve


SERIES_PIN = "d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335"
DIGITS_PIN = "e0d9b9578a46e6b01c1e1aa493c58a24c6d0ad0df9f9ab702ac5258c7e80f271"
REFUSAL = "MS5299 Template libraries require a package consumer before scalar relocation."


def refused(message, *args):
    result = subprocess.run(["dotnet", LIB, *args], input=b"", capture_output=True, timeout=120)
    if result.returncode != 1 or result.stdout or result.stderr.decode().strip() != message:
        raise AssertionError((args, message, result.returncode, result.stderr[:800], result.stdout[:100]))


def probe(work, baseline):
    def save(name, data):
        path = work / name
        path.write_bytes(data)
        return path

    def source(name, data):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, data)

    def pack(namespace, file, *dependencies):
        data = run(LIB, "pack", *dependencies, namespace, file)
        return save(namespace + ".module", data), sha256(data).hexdigest()

    def package(route, sources, modules, rows):
        direct = run(LIB, "package", "--entry", route, *sources)
        pinned = run(LIB, "package", *modules, "--entry", route, sources[-1])
        if direct != pinned:
            raise AssertionError((route, "source and sealed packages differ"))
        return serve(save(route + ".package", pinned), route, rows)

    def link(route, client, rows, *modules):
        args = ["link", *modules, client]
        if baseline:
            refused(REFUSAL, *args)
            return 0
        linked = run(LIB, *args)
        return serve(save(route + ".linked", linked), route, rows, scalar=True)

    series = source("Series.gv", (EXPERIMENTS / "ArrayExamples/Series.gv").read_bytes())
    alphabet = source("Alphabet.gv", (EXPERIMENTS.parent / "examples/fastid/array/Alphabet.gv").read_bytes())
    library = pack("Collections", series)
    dependencies = ["--module", *library]
    digits = pack("Incursa.FastDigits", alphabet, *dependencies)
    if (library[1], digits[1]) != (SERIES_PIN, DIGITS_PIN):
        raise AssertionError(("Unexpected Series or FastId module", library[1], digits[1]))

    revise = source("Revise.gv", b"""namespace Revise;
import Collections;

public int main(int index) {
    var prior = Push<int>(Push<int>(Start<int>(), 7), 11);
    var next = Change<int>(prior, index, 20);
    return next.values[index] - prior.values[index];
}
""")
    stop = source("Stop.gv", r"""namespace Stop;
import Collections;

public string main(int index) {
    var stops = Push<string>(Push<string>(Start<string>(), "🚆"), "dock\r\nA");
    return Read<string>(stops, index, "missing");
}
""".encode())
    count = 0
    for route, client, rows in [
        ("Revise.main", revise, [(-1, None, "Bounds"), (0, "13", None), (1, "9", None), (2, None, "Bounds")]),
        ("Stop.main", stop, [(-1, "missing", None), (0, "🚆", None), (1, "dock\r\nA", None), (2, "missing", None)]),
    ]:
        count += package(route, [series, client], dependencies, rows)
        count += link(route, client, rows, *library)

    # The client needs the public template headers from the second pin even
    # when the first pin provides an ordinary fallback function.
    if not baseline:
        prior = source("Prior.gv", b"namespace Prior;public int Previous(int n){return n-1;}")
        previous = pack("Prior", prior)
        mixed = source("Mixed.gv", b"""namespace Mixed;
import Collections;
import Prior;
public int main(int n){return Read<int>(Start<int>(), 0, Previous(n));}
""")
        rows = [(-2147483648, None, "Overflow"), (0, "-1", None), (42, "41", None)]
        count += package("Mixed.main", [series, prior, mixed], [*dependencies, "--module", *previous], rows)
        for root, sibling in ((library, previous), (previous, library)):
            count += link("Mixed.main", mixed, rows, "--module", *sibling, *root)
        refused("MS5299 The consumer must directly import 'Prior'.",
                "link", *dependencies, *previous, revise)

    # Ordinary v12 templates also keep the miss expression lazy.
    page = source("Page.gv", (EXPERIMENTS.parent / "examples/collections/Page.gv").read_bytes())
    fixed = pack("Give.Collections", page)
    if fixed[1] != "8f4d8a3282b6fe8b110ccec41ffa3bf550458a291fd47718b352858f77cb883a":
        raise AssertionError(("Unexpected Page module", fixed[1]))
    price = source("Price.gv", b"""namespace Price;
import Give.Collections;
public int main(int i) {
    var page = Page<int>(0, 10, 20, 30, 40, 50, 60, 70);
    return At<int>(With<int>(page, 3, 42), i, 1 / 0);
}
""")
    rows = [(-1, None, "DivisionByZero"), (0, "0", None), (3, "42", None), (7, "70", None),
            (8, None, "DivisionByZero")]
    count += package("Price.main", [page, price], ["--module", *fixed], rows)
    count += link("Price.main", price, rows, *fixed)

    # Test the real client, then a separate public main using only its exported Digit.
    keys = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
    aliases = {"I": "1", "L": "1", "O": "0"}
    rows = [(c, str(keys.find(aliases.get(c, c))), None) for c in keys + "ILOU/:a🎸"]
    count += package("Incursa.FastDigits.Digit", [series, alphabet], dependencies, rows)
    decoder = source("Decoder.gv", b"""namespace Decoder;
import Incursa.FastDigits;
public int main(char c) { return Digit(c); }
""")
    count += package("Decoder.main", [series, alphabet, decoder], [*dependencies, "--module", *digits], rows)
    # The decoder imports only the concrete wrapper. Its own template dependency
    # is still required at exactly the version recorded when the wrapper was packed.
    count += link("Decoder.main", decoder, rows, *dependencies, *digits)

    # A standalone link needs main. Keep the original FastId source intact
    # and append just the adapter in the temporary consumer.
    adapter = source("Adapted.gv", alphabet.read_bytes() + b"\npublic int main(char c) { return Digit(c); }\n")
    count += package("Incursa.FastDigits.main", [series, adapter], dependencies, rows)
    count += link("Incursa.FastDigits.main", adapter, rows, *library)

    # Repack at the same path. A fresh pin can admit the changed Series alone,
    # but it cannot satisfy the original FastId dependency declaration.
    changed = source("Series.gv", series.read_bytes().replace(b"n < 0", b"n < 1"))
    revision = pack("Collections", changed)
    if revision[1] == SERIES_PIN:
        raise AssertionError("Series edit did not change the pin")
    for command in ("link", "package"):
        prefix = [] if command == "link" else ["--module"]
        refused("MS5299 Oversize module or incorrect SHA-256 pin.", command, *prefix, *library, revise)
        refused("MS5299 Stale pin for module 'Collections' imported by 'Incursa.FastDigits'.",
                command, "--module", *revision, *prefix, *digits, decoder)
    changed_rows = [(0, "missing", None), (1, "dock\r\nA", None)]
    count += package("Stop.main", [changed, stop], ["--module", *revision], changed_rows)
    count += link("Stop.main", stop, changed_rows, *revision)
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", action="store_true")
    baseline = parser.parse_args().baseline
    with TemporaryDirectory() as directory:
        replies = probe(Path(directory), baseline)
    print("PASS", "baseline link refusals" if baseline else "template links",
          "and stale pins,", replies, "checked and prepared replies")
