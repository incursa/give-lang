# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Build Library in Release, then run check.py [--out NEW_DIRECTORY].

Compare the exact source and sealed Shipping library for both tariffs.
Only compiler evidence is checked here. No carrier is bound or invoked.
"""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
LIB = HERE.parent / "Library/bin/Release/net10.0/Give.Library.dll"
# Expected module and Counter.Quote package digests for each tariff.
RECEIPTS = {
    "initial": ("565303b38469223a3c93ea1bcdc722d04fe405d90cec769ad9e6f6a3198adc1f",
                "dd4958a7dff646b483cc3bb22c15d6fb2e5cb8a96dc875ae8e46d8f5dbc3b094"),
    "edited": ("0d183cd2930454b23bec8bf06c803c0ef86c5cbe4a9be5412ecf7b16261d55d5",
               "e13e7fd3c0b4680a5904d086b93fef12710e4a2c9fe302e3c81eaabfe1508ea3"),
}
QUOTE = ("--record-entry", "Counter.Quote")
PROJECTIONS = ("--entry", "Counter.Label", "--entry", "Counter.Offered")


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def cli(*args, reject=None):
    result = subprocess.run(["dotnet", LIB, *args], capture_output=True)
    if reject is None:
        require(result.returncode == 0, (args, result.stderr))
    else:
        require(result.returncode == 1 and not result.stdout and reject in result.stderr,
                (args, reject, result.stderr))
    return result.stdout


def proof(path, name):
    data = json.loads(cli("inspect-effects", path, name))
    require(data.pop("packageSha256").lower() == sha256(path.read_bytes()).hexdigest(), name)
    contract = data["contract"]
    possible = name != "Counter.Label"
    require(contract["export"] == name and contract["operations"] == [
        dict(name="host.Counter.Rate", inputs=["int"], output="int", effect="read",
             resource=None, groups=None, possible=possible)], contract)
    provider, = data["evidence"]
    require(provider["name"] == "host.Counter.Rate", provider)
    site, = provider["sites"]
    require(site["body"] == name and site["guards"] and site["possible"] is possible, site)
    return data


def build(folder, weight):
    folder.mkdir()
    for file in ("Counter.gv", "Counter.gv.json"):
        shutil.copyfile(HERE / file, folder / file)
    module = folder / "weight.json"
    module.write_bytes(cli("pack", "Shipping", weight))
    pin = sha256(module.read_bytes()).hexdigest()
    proofs = {}
    for output, entries, client in (
        ("application.json", QUOTE, folder / "Counter.gv"),
        ("projections.json", PROJECTIONS, HERE / "Projections.gv"),
    ):
        source = cli("package", *entries, weight, client)
        sealed = cli("package", "--module", module, pin, *entries, client)
        require(source == sealed, (folder, output, "source and pin differ"))
        path = folder / output
        path.write_bytes(sealed)
        for name in entries[1::2]:
            proofs[name] = proof(path, name)
    receipt = pin, sha256((folder / "application.json").read_bytes()).hexdigest()
    require(receipt == RECEIPTS[folder.name], (folder, receipt))
    return proofs


def tariff_change(before, after):
    # Only the round-up bias and divisor in Shipping.Fee may change.
    model = json.loads(before.read_bytes())
    fee, = (export for body in model["bodies"] for export in body["exports"]
            if export["name"] == "Shipping.Fee")
    constants = [step["activity"] for step in fee["plan"]["steps"]
                 if step["activity"]["name"] == "Const" and step["activity"]["literal"] in (499, 500)]
    require([cell["literal"] for cell in constants] == [499, 500], before)
    for cell in constants:
        cell["literal"] -= 250
    require(model == json.loads(after.read_bytes()), (after, "unexpected tariff delta"))


def verify(out):
    initial, edited = out / "initial", out / "edited"
    first = build(initial, HERE / "Weight.gv")
    second = build(edited, HERE / "edited/Weight.gv")
    require(first == second, "effect evidence changed beyond the package digest")
    for name in ("application.json", "projections.json"):
        tariff_change(initial / name, edited / name)
    cli("package", *QUOTE, "--module", initial / "weight.json", reject=b"--module FILE SHA256")
    for entries, client in ((QUOTE, HERE / "Counter.gv"), (PROJECTIONS, HERE / "Projections.gv")):
        cli("package", *entries, "--module", initial / "weight.json", "", client, reject=b"incorrect SHA-256 pin")
        cli("package", *entries, client, reject=b"Missing import 'Shipping'")
        for actual, stale in ((initial, edited), (edited, initial)):
            cli("package", "--module", actual / "weight.json", RECEIPTS[stale.name][0],
                *entries, client, reject=b"incorrect SHA-256 pin")
    print("PASS Shipping 500 g -> 250 g, source and pins, stale and missing imports, three effect proofs")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, help="keep both builds under a new directory")
    args = parser.parse_args()
    if args.out is None:
        with TemporaryDirectory() as tmp:
            verify(Path(tmp))
    else:
        args.out.mkdir(parents=True)
        verify(args.out.resolve())
