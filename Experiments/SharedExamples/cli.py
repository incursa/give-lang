# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build and serve two ordinary clients of the same source dependency."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
PAGE = ROOT / "examples/collections/Page.gv"
SHIPPING = HERE / "Shipping.gv"
GAUGES = HERE / "Gauges.gv"
QUOTE, TOTAL = "Shipping.Quote", "Gauges.CorrectedTotal"


def give(*args, frames=b"", reject=None):
    run = subprocess.run([ROOT / "give", *args], cwd=ROOT, input=frames, capture_output=True)
    if run.returncode != int(bool(reject)) or bool(run.stderr) != bool(reject):
        raise AssertionError((args, run.returncode, run.stderr.decode(), run.stdout[:200]))
    if reject and (run.stdout or reject not in run.stderr.decode()):
        raise AssertionError((args, run.returncode, run.stderr.decode(), run.stdout[:200]))
    return run.stdout


def exercise(package):
    cases = [
        (QUOTE, ["pickup"], "0", None),
        (QUOTE, ["ground"], "120", None),
        (QUOTE, ["rail"], "230", None),
        (QUOTE, ["train"], "270", None),
        (QUOTE, ["overnight"], "820", None),
        (QUOTE, ["unknown"], "-1", None),
        (TOTAL, ["0", "11"], "44", None),
        (TOTAL, ["2", "4"], "28", None),
        (TOTAL, ["7", "0"], "26", None),
        (TOTAL, ["-1", "95"], "33", None),
        (TOTAL, ["8", "95"], "33", None),
        (TOTAL, ["2", "2147483647"], None, "Overflow"),
        (TOTAL, ["2", "9"], "33", None),
    ]
    requests, expected = [], []
    for i, (entry, args, value, failure) in enumerate(cases):
        requests.append(json.dumps(dict(id=str(i), entry=entry, args=args)))
        expected.append(dict(id=str(i), value=value, failure=failure, calls=[], publication=None))
    frames = ("\n".join(requests) + "\n").encode()
    for mode in (["--checked"], []):
        raw = give("serve", package, *mode, frames=frames)
        replies = [json.loads(line) for line in raw.splitlines()]
        if replies != expected:
            raise AssertionError((mode, replies, expected))
    print(f"PASS {package.name}, {len(cases)} CLI requests each in checked and prepared modes")


def pack(directory):
    # Give pack requires an adjacent project. Preserve the source bytes.
    page = directory / PAGE.name
    page.write_bytes(PAGE.read_bytes())
    page.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=page.name)))
    wire = give("pack", "Give.Collections", page)
    if json.loads(wire)["schema"] != "give.module.v12":
        raise AssertionError("Expected a v12 template module")
    module = directory / "collections.json"
    module.write_bytes(wire)
    return module, sha256(wire).hexdigest()


def main():
    with TemporaryDirectory() as directory:
        root = Path(directory)
        direct = root / "direct.json"
        pinned = root / "pinned.json"
        clients = [SHIPPING, GAUGES]
        give("check", "--package", *clients, PAGE)
        direct.write_bytes(give("package", *clients, PAGE))
        if sorted(json.loads(direct.read_bytes())["exports"]) != sorted([QUOTE, TOTAL]):
            raise AssertionError("Unexpected public entries")
        module, pin = pack(root)
        pinned.write_bytes(give("package", "--module", module, pin, *clients))
        if direct.read_bytes() != pinned.read_bytes():
            raise AssertionError("Source and module produced different executable bytes")
        print(f"PASS module {pin}, identical packages {sha256(direct.read_bytes()).hexdigest()}")
        exercise(direct)
        exercise(pinned)
        give("check", "--package", GAUGES, reject="MS5299")
        give("check", "--package", "--module", module, "0" * 64, *clients, reject="SHA-256")
        print("PASS missing dependency and incorrect pin refusals")


if __name__ == "__main__":
    main()
