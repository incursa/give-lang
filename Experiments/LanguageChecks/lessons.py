# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify both Language 101 library exercises with the published project formats.

Requires Release builds of Library and LocalRequests. Work on disposable copies
so edits never change the examples used in the desktop and deployment suites.
"""
from fractions import Fraction
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
LEARN = ROOT / "examples/learn"
COMPILER = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
LIMIT = 1 << 31


def run(*args, reject=None):
    result = subprocess.run(["dotnet", *args], capture_output=True)
    ok = result.returncode == 0 if reject is None else (
        result.returncode == 1 and not result.stdout and reject.encode() in result.stderr)
    if not ok:
        raise AssertionError((args, reject, result.returncode, result.stdout[:120], result.stderr[:800]))
    return result.stdout


def copy(name, folder):
    for path in (LEARN / name).glob("*.gv*"):
        shutil.copyfile(path, folder / path.name)


def pack(file, namespace, expected):
    data = run(COMPILER, "pack", namespace, file)
    pin = sha256(data).hexdigest()
    if pin != expected:
        raise AssertionError((namespace, pin))
    module = file.with_name(pin + ".json")
    module.write_bytes(data)
    return "--module", module, pin


def compare(library, doc, name, pin, reject=None):
    args = (COMPILER, "package", "--entry", name)
    source = run(*args, library, doc, reject=reject)
    sealed = run(*args, *pin, doc, reject=reject)
    if source != sealed:
        raise AssertionError(name + " source/pin mismatch")
    return sealed


def expected(n, value):
    if isinstance(value, int) and not -LIMIT <= value < LIMIT:
        value = "Overflow"
    key = "failure" if isinstance(value, str) else "value"
    return {"input": str(n), key: str(value)}


def saved(doc, name, pin, outcome, update=False):
    path = doc.with_suffix(".gv.tests.json")
    cases = json.loads(path.read_bytes())
    rows = [int(row["input"]) for row in cases["cases"]]
    want = dict(schema="give.tests.v1", cases=[expected(n, outcome(n)) for n in rows])
    if update:
        path.write_text(json.dumps(want))
    elif cases != want:
        raise AssertionError((name, cases, want))
    result = run(RUNNER, "--package", "test", "--entry", name, *pin, doc)
    if f"{len(rows)} cases, checked and prepared".encode() not in result:
        raise AssertionError(result)


def tiles(folder):
    copy("TileShop", folder)
    library = folder / "Packing.gv"
    original = pack(library, "TileShop.Packing", "b29493a0a2dc9664a479eff3b2997262b958b6b45bf0601ebe93222af2a0c67c")
    library.write_text(library.read_text().replace("return 12;", "return 10;"))
    revised = pack(library, "TileShop.Packing", "a67c5aa6f15996f57cf8a3e2e3cbbead0411663a03129352944454aec61c0ea5")
    for client, cents in (("Warehouse", 1), ("Till", 725)):
        doc = folder / (client + ".gv")
        entry = "TileShop." + client + ".main"
        args = (RUNNER, "--package", "test", "--entry", entry)
        compare(LEARN / "TileShop/Packing.gv", doc, entry, original)
        compare(library, doc, entry, revised)

        def cost(n, size):
            boxes, tail = divmod(n, size)
            return "Contract" if n < 0 else (boxes + bool(tail)) * cents

        saved(doc, entry, original, lambda n: cost(n, 12))
        run(*args, "--module", revised[1], original[2], doc, reject="incorrect SHA-256 pin")
        run(*args, *revised, doc, reject=f"Expected {cents}, got {2*cents}")
        saved(doc, entry, revised, lambda n: cost(n, 10), update=True)


def temperature(folder):
    copy("Temperature", folder)
    library = folder / "ThermalUnits.gv"
    pin = pack(library, "ThermalUnits", "0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9")
    for kind, other, offset, column in (("Reading", "Difference", 32, 36), ("Difference", "Reading", 0, 39)):
        doc = folder / (kind + ".gv")
        entry = kind + "NominalClient.main"
        compare(library, doc, entry, pin)
        saved(doc, entry, pin, lambda n: int((Fraction(n, 10) * Fraction(9, 5) + offset) * 10))
        text = doc.read_text()
        doc.write_text(text.replace(f"Celsius{kind}Tenths", f"Celsius{other}Tenths"))
        compare(library, doc, entry, pin, reject=f"(5,{column}): error MS3058")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="Give lessons ") as tmp:
        tiles(Path(tmp))
        temperature(Path(tmp))
    print("PASS two libraries, four pure callers, stale pins, incorrect expectations and unit swaps")
