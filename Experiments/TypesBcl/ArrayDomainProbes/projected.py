# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Projected foreach over Series<T> in a standalone FastId consumer.

Build Library and RequestHost in Release, then run this file with python3 -B.
--baseline checks the phase30 wrapper link and field traversal refusals.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from check import EXPERIMENTS, LIB, run, serve
from templates import DIGITS_PIN, SERIES_PIN, refused


REFERENCE = b"""namespace Reference;
import Incursa.FastDigits;
public int main(string text) {
    var seen = int[]();
    foreach (var c in text) {
        var d = Digit(c);
        if (d >= 0) { seen = Append(seen, d); }
    }
    var last = -1;
    foreach (int x in seen) { last = x; }
    return last;
}
"""
WRAPPER = b"""namespace Trails;
import Collections;
import Incursa.FastDigits;

private T LastOr<T>(Series<T> xs, T fallback) {
    var a = fallback;
    foreach (T x in xs.values) { a = x; }
    return a;
}
public int Recent(string text) {
    var seen = Start<int>();
    foreach (var c in text) {
        var d = Digit(c);
        if (d >= 0) { seen = Push<int>(seen, d); }
    }
    return LastOr<int>(seen, -1);
}
"""
ENTRY = b"\npublic int main(string input) { return Recent(input); }\n"
CLIENT = b"""namespace App;
import Trails;
public int main(string input) { return Recent(input); }
"""


def rows(first):
    # Digit accepts uppercase aliases. Discard unsupported characters and
    # select the final supported symbol, or the first after the wrapper edit.
    alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
    aliases = {"O": "0", "I": "1", "L": "1"}
    tests = ["", "U", "🎸u", "0", "I", "L", "O", "Z", "1A", "ABU", "U3/", "A🎸0",
             "ILOU", "Zab", "i\n7\rO", alphabet, "a10ILOUc", "Z" * 33 + "8"]

    def expected(text):
        for c in text if first else reversed(text):
            key = aliases.get(c, c)
            if key in alphabet:
                return str(alphabet.index(key))
        return "-1"
    return [(s, expected(s), None) for s in tests]


def reject(message, *args):
    result = subprocess.run(["dotnet", LIB, *args], input=b"", capture_output=True, timeout=120)
    if result.returncode != 1 or result.stdout or message not in result.stderr.decode():
        raise AssertionError((args, message, result.returncode, result.stderr[:800]))


def probe(work, baseline):
    def save(name, data):
        path = work / name
        path.write_bytes(data)
        return path

    def source(name, data):
        save(name + ".json", json.dumps(dict(schema="give.project.v3", source=name)).encode())
        return save(name, data)

    def pack(name, file, *imports):
        data = run(LIB, "pack", *imports, name, file)
        return save(name + ".module", data), sha256(data).hexdigest()

    def package(route, files, pins, cases):
        plain = run(LIB, "package", "--entry", route, *files)
        sealed = run(LIB, "package", *pins, "--entry", route, files[-1])
        if plain != sealed:
            raise AssertionError((route, "source and pinned packages differ"))
        return serve(save(route + ".package", sealed), route, cases)

    series = source("Series.gv", (EXPERIMENTS / "ArrayExamples/Series.gv").read_bytes())
    alphabet = source("Alphabet.gv", (EXPERIMENTS.parent / "examples/fastid/array/Alphabet.gv").read_bytes())
    leaf = pack("Collections", series)
    digits = pack("Incursa.FastDigits", alphabet, "--module", *leaf)
    if (leaf[1], digits[1]) != (SERIES_PIN, DIGITS_PIN):
        raise AssertionError(("Unexpected Series or FastId pin", leaf[1], digits[1]))
    pins = ["--module", *leaf, "--module", *digits]

    def link(route, file, cases, *modules):
        data = run(LIB, "link", *modules, file)
        return serve(save(route + ".linked", data), route, cases, scalar=True)

    def private_helper(module, imports, value):
        # A direct import grants neither the template grammar nor a callable
        # LastOr. The untyped call reaches name resolution independently.
        for name, message in [("LastOr<int>", "MS2001: Join separate comparisons"),
                              ("LastOr", "MS5106: Unknown data operation or helper 'LastOr'.")]:
            code = f"""namespace Leak;
import Trails;
{imports}
public int main(int n) {{ return {name}({value}, n); }}
"""
            caller = source("Leak.gv", code.encode())
            reject(message, "link", *pins, *module, caller)
            reject(message, "package", *pins, "--module", *module, "--entry", "Leak.main", caller)

    decoder = ["--module", *leaf, *digits]
    reference = source("Reference.gv", REFERENCE)
    count = package("Reference.main", [series, alphabet, reference], pins, rows(False))
    count += link("Reference.main", reference, rows(False), *decoder)
    client = source("App.gv", CLIENT)
    # Keep the pre-projection ABI. Moving the field access to the caller
    # leaves the generic foreach iterating an ordinary array parameter.
    legacy = WRAPPER.replace(b"Series<T> xs", b"T[] xs").replace(
        b"in xs.values", b"in xs").replace(b"LastOr<int>(seen,", b"LastOr<int>(seen.values,")
    wrapper = source("Trail.gv", legacy)
    previous = pack("Trails", wrapper, *pins)
    if previous[1] != "f97767a8c123769315ff478e6cab159f85ef1553a9359625bca64eabd5584436":
        raise AssertionError(("v24 wrapper changed", previous[1]))
    count += package("App.main", [series, alphabet, wrapper, client], [*pins, "--module", *previous], rows(False))

    # A module with a private generic is also a scalar link target. The
    # caller imports Trails alone and must supply both transitive pins.
    if baseline:
        refused("MS5299 Template libraries require a package consumer before scalar relocation.",
                "link", *pins, *previous, client)
        wrapper = source("Trail.gv", WRAPPER)
        direct = source("Direct.gv", WRAPPER + ENTRY)
        for args in [("package", "--entry", "App.main", series, alphabet, wrapper, client),
                     ("pack", *pins, "Trails", wrapper), ("link", "--module", *leaf, *digits, direct)]:
            reject("GV2082: Iterate the array alias", *args)
        return count
    count += link("App.main", client, rows(False), *pins, *previous)
    private_helper(previous, "", "int[]()")

    # Switch to an early return over an alias, then withdraw Recent from
    # imports while retaining a working main in the declaring namespace.
    edited = WRAPPER.replace(b"var a = fallback;", b"var values = xs.values;").replace(
        b"in xs.values) { a = x; }\n    return a;", b"in values) { return x; }\n    return fallback;")
    hidden = (edited.replace(b"public int Recent", b"private int Recent")
              + b"\npublic int Replacement(string s) { return Recent(s); }\n")
    for body in (WRAPPER, edited, hidden):
        wrapper = source("Trail.gv", body)
        direct = source("Direct.gv", body + ENTRY)
        cases = rows(body != WRAPPER)
        count += package("Trails.main", [series, alphabet, direct], pins, cases)
        count += link("Trails.main", direct, cases, *decoder)
        module = pack("Trails", wrapper, *pins)
        info = json.loads(module[0].read_bytes())
        if info["schema"] != "give.module.v26" or info["dependencies"] != [
                dict(name="Collections", sha256=SERIES_PIN), dict(name="Incursa.FastDigits", sha256=DIGITS_PIN)]:
            raise AssertionError((info["schema"], info["dependencies"]))
        refused("MS5299 Oversize module or incorrect SHA-256 pin.",
                "package", *pins, "--module", *previous, "--entry", "App.main", client)
        refused("MS5299 Oversize module or incorrect SHA-256 pin.", "link", *pins, *previous, client)
        if body == WRAPPER:
            private_helper(module, "import Collections;", "Start<int>()")
        previous = module
        files = [series, alphabet, wrapper, client]
        sealed = [*pins, "--module", *module]
        if body == hidden:
            message = "MS5106: Unknown data operation or helper 'Recent'."
            reject(message, "package", "--entry", "App.main", *files)
            reject(message, "package", *sealed, "--entry", "App.main", client)
            reject(message, "link", *pins, *module, client)
            files[-1] = source("App.gv", CLIENT.replace(b"Recent", b"Replacement"))
        count += package("App.main", files, sealed, cases)
        count += link("App.main", client, cases, *pins, *module)
    return count


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", action="store_true")
    baseline = parser.parse_args().baseline
    with TemporaryDirectory() as directory:
        replies = probe(Path(directory), baseline)
    print("PASS", "projection refusals" if baseline else "projected Series traversal and access withdrawal",
          replies, "checked and prepared replies")
