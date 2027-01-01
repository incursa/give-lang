# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check inference on the real FastId alphabet. Build Library and RequestHost in Release."""
from hashlib import sha256
import json
from pathlib import Path
from tempfile import TemporaryDirectory

from check import DICT, HOST, LIB, ROOT, execute, require
from shipping import PIN

SOURCE = ROOT / "examples/fastid/dictionary"
ENTRY = "Incursa.FastDigits.Digit"
ENCODING_PIN = "52630554a5c3c42fefd2f19923ca7d09311a8c811b2f1ba52f2ee0dce55859c9"
PACKAGE_PIN = "e67ce267390687cc4f272a2746c6cd646f32e02791556d544ab341e042c844cf"
BUILD_VISITS = 32 + sum(range(32))


def digits(package):
    alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"
    expected = {c: n for n, c in enumerate(alphabet)}
    expected.update(O=0, I=1, L=1)
    expected.update({c: -1 for c in ("U", "?", "a", "🚲")})
    batch = "".join(json.dumps(dict(id=c, entry=ENTRY, args=[c])) + "\n" for c in expected).encode()
    for mode in (["--checked"], ["--workers", "2"]):
        pending = {c: dict(id=c, value=str(n), failure=None, calls=[], publication=None)
                   for c, n in expected.items()}
        result = execute(HOST, "--serve", package, "--iteration-limit", "32", *mode, data=batch)
        for line in result.splitlines():
            row = json.loads(line)
            require(row == pending.pop(row["id"]), (mode, row))
        require(not pending, pending)
    return 2 * len(expected)


def check(folder):
    def pack(name, source, pin):
        data = execute(LIB, "pack", name, source)
        require(sha256(data).hexdigest() == pin, (name, "module pin changed"))
        path = folder / (name + ".module")
        path.write_bytes(data)
        return ["--module", path, pin]

    encoding = SOURCE / "Encoding.gv"
    direct = [DICT, encoding]
    pinned = pack("Collections", DICT, PIN) + pack("Incursa.Encoding", encoding, ENCODING_PIN)
    client = folder / "Alphabet.gv"
    (folder / "Alphabet.gv.json").write_bytes((SOURCE / "Alphabet.gv.json").read_bytes())
    original = (SOURCE / client.name).read_bytes()

    def build(inputs, limit=BUILD_VISITS, reject=None):
        return execute(LIB, "package", "--entry", ENTRY, "--const-iterations", str(limit),
                       *inputs, client, reject=reject)

    def omit(*names):
        source = original
        for name in names:
            explicit = (name + "<char,int>(").encode()
            require(source.count(explicit) == 1, name)
            source = source.replace(explicit, (name + "(").encode())
        return source

    baseline = None
    inferred = omit("Add", "GetOr")
    for source in (original, omit("Add"), omit("GetOr"), inferred):
        client.write_bytes(source)
        for inputs in (direct, pinned):
            data = build(inputs)
            if baseline is None:
                require(sha256(data).hexdigest() == PACKAGE_PIN, "explicit package changed")
                baseline = data
            require(data == baseline, ("digit package changed", source, inputs))
            build(inputs, BUILD_VISITS - 1, reject="GV2080")

    # Keep both Require expressions. Compare direct arguments and local bindings
    # on the fully inferred source, then make each guard fail independently.
    text = inferred.decode()
    for declaration in ("char", "var"):
        control = text.replace(
            "table = Add(table, Require(digit || letter, key), position);",
            f"{declaration} symbol = Require(digit || letter, key); table = Add(table, symbol, position);")
        require(control != text, "guarded argument changed")
        client.write_text(control, encoding="utf-8")
        require(build(pinned) == baseline, ("local changed package", declaration))
    for guard, invalid in (("Length(keys) == 32", "Length(keys) == 31"), ("<= '9'", "<= '8'")):
        client.write_text(text.replace(guard, invalid), encoding="utf-8")
        build(direct, reject="GV2015")

    # All eight images are identical. Execute that image just once per host mode.
    package = folder / "digits.package"
    package.write_bytes(baseline)
    print("PASS digits, 8 identical packages, 528/527 budgets, 4 guard controls,", digits(package), "replies")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(directory))
