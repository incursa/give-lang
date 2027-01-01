# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Publish two dense frozen lookups through the ordinary scalar CLI."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
from struct import pack
from tempfile import TemporaryDirectory

from check import GIVE, ROOT, require, run


def local(path):
    # Scalar projects have one source. Keep the real library bodies, exposing only main.
    header, body = (ROOT / "examples" / path).read_text().split("\n", 1)
    require(header.startswith("namespace "), f"Unexpected namespace in {path}")
    return body.replace("\npublic ", "\nprivate ")


DIGIT = """
private FrozenDictionary<char,int> Build(string keys) {
    var table = StartFrozen<char,int>();
    var position = 0;
    foreach (var key in Require(Length(keys) == 32, keys)) {
        var digit = key >= '0' && key <= '9';
        var letter = key >= 'A' && key <= 'Z' && key != 'I' && key != 'L' && key != 'O' && key != 'U';
        table = AddFrozen<char,int>(table, Require(digit || letter, key), position);
        position = position + 1;
    }
    return table;
}
private const FrozenDictionary<char,int> Positions = Freeze<char,int>(Build(EncodingAlphabet()));
private int Digit(char c) {
    var key = if (c == 'O') { '0' } else { if (c == 'I' || c == 'L') { '1' } else { c } };
    return FrozenGetOr<char,int>(Positions, key, -1);
}
public int main(char c) { return Digit(c); }
"""

SIGNED = """
private const FrozenDictionary<int,int> Saved = Freeze<int,int>(
    AddFrozen<int,int>(AddFrozen<int,int>(AddFrozen<int,int>(StartFrozen<int,int>(),
        -2147483646,0),-2147483648,2147483647),-2147483645,-2147483648));
public int main(int key) { return FrozenGetOr<int,int>(Saved, key, -1); }
"""


def verify(work, name, body, port, offsets, rows, native):
    source = work / (name + ".gv")
    source.write_text("namespace Probe;\n" + local("collections/FrozenDictionary.gv") + "\n" + body)
    source.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": source.name}))
    plan = work / (name + ".json")
    plan.write_bytes(run(GIVE, "plan", source))
    kernel = work / (name + "-kernel")
    run(GIVE, "compile", "--target", "cil,wasm", source, kernel)
    api = json.loads((kernel / "api.json").read_bytes())
    image = (kernel / "GiveNumeric.dll").read_bytes()
    require(api["leaves"] == [port] and api["output"] == "int" and api["method"] == "Run" and
            api["planSha256"] == sha256(plan.read_bytes()).hexdigest() and
            api["assemblySha256"] == sha256(image).hexdigest(),
            f"{name} scalar ABI or build identity changed")
    # Check the actual static one-based index, including zero slots for holes.
    # A linear scan would otherwise give the same answers.
    cells = pack(f"<I{len(offsets)}i", len(offsets), *offsets)
    start = image.find(cells) - 40  # GIVECOL1 magic and type digest precede the count
    require(start >= 0 and image.startswith(b"GIVECOL1", start), f"{name} missing dense index in CIL")
    payload = "\n".join(str(key) for key, _ in rows).encode()

    def compare(label, *command):
        lines = run(*command, data=payload).decode().splitlines()
        require(len(lines) == len(rows), f"{name} {label} row count")
        for (key, expected), actual in zip(rows, lines):
            wanted = "5,0" if expected is None else f"0,{expected}"
            require(actual == wanted, f"{name} {label} key {key} got {actual}, expected {wanted}")

    compare("checked", GIVE, "batch", plan)
    # Bind NumericHost's static Run call to the actual CLI output. Both cells
    # use signed decimal framing. Keep each host's build intermediates separate.
    (kernel / "PublishedCells.g.cs").write_text(
        'internal static class PublishedCells { internal const string Unsigned = "00"; }\n')
    app = work / (name + "-jit")
    run("dotnet", "build", ROOT / "Experiments/NumericHost", "-c", "Release", "-m:2", "-nr:false",
        "-p:KernelDir=" + str(kernel), "--artifacts-path", work / (name + "-obj"), "-o", app)
    require(sha256((app / "GiveNumeric.dll").read_bytes()).hexdigest() == api["assemblySha256"] and
            not list(app.glob("Monad.*")), "Static host did not bind the standalone CLI assembly")
    compare("jit", "dotnet", app / "GiveApp.dll")
    if native:
        out = work / (name + "-aot")
        run(GIVE, "publish", plan, "aot", out)
        require(json.loads((out / "api.json").read_bytes()) == api, f"{name} native build identity changed")
        require(not list(out.glob("*.dll")), "Expected a standalone native host")
        compare("aot", out / "GiveApp")
    print(f"PASS {name} {len(rows)} rows per checked/jit" + ("/aot" if native else ""))


def test(work, native):
    alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
    digits = {ord(c): i for i, c in enumerate(alphabet)}
    offsets = [digits.get(k, -1) + 1 for k in range(ord("0"), ord("Z") + 1)]
    digits.update({ord("O"): 0, ord("I"): 1, ord("L"): 1})
    chars = [*range(128), 0xd7ff, 0xe000, 0x10000, 0x10ffff]
    rows = [(n, digits.get(n, -1)) for n in chars]
    rows.extend((n, None) for n in (-1, 0xd800, 0xdfff, 0x110000))
    rows.extend([(ord("Z"), 31), (ord("U"), -1)])
    verify(work, "Digit", local("fastid/dictionary/Encoding.gv") + DIGIT, "char", offsets, rows, native)

    low, high = -(2**31), 2**31 - 1
    # The opposite endpoint must miss before subtracting the negative base.
    signed = [(low - 1, None), (low, high), (low + 1, -1), (low + 2, 0), (low + 3, low),
              (low + 4, -1), (0, -1), (high, -1), (high + 1, None), (low, high)]
    verify(work, "Signed", SIGNED, "int", [2, 0, 1, 3], signed, native)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--aot", action="store_true")
    with TemporaryDirectory() as temp:
        test(Path(temp), parser.parse_args().aot)
