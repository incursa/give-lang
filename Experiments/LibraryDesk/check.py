# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the fixed bookshop example using Release builds of Library and LocalRequests.

Only the temporary copies of the example, pins, table and expected cases are edited.
"""
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
LIB = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
DRIVER = HERE.parent / "LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
ENTRY = "Bookshop.Desk.Order"
READ = "host.Bookshop.Shelf.OnHand"


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def cli(*args, data=b"", reject=None):
    result = subprocess.run(["dotnet", *args], input=data, capture_output=True)
    if reject is None:
        require(result.returncode == 0, (args, result.stderr))
    else:
        require(result.returncode == 1 and not result.stdout and reject in result.stderr,
                (args, reject, result.returncode, result.stdout, result.stderr))
    return result.stdout


def compile_shelf(folder, target):
    shelf = folder / "Shelf.gv"
    desk = folder / "Desk.gv"
    module = folder / f"shelf-{target}.json"
    package = folder / f"order-{target}.json"
    module.write_bytes(cli(LIB, "pack", "Bookshop.Shelf", shelf))
    record = json.loads(module.read_bytes())
    require(record["schema"] == "give.module.v35" and record["reads"] == [
        dict(name=READ, inputs=["int"], output="int", effect="read")], record)
    flags = ("--module", module, digest(module))
    source = cli(LIB, "package", "--entry", ENTRY, shelf, desk)
    sealed = cli(LIB, "package", *flags, "--entry", ENTRY, desk)
    require(source == sealed, "source and pinned package differ")
    package.write_bytes(sealed)
    proof = json.loads(cli(LIB, "inspect-effects", package, ENTRY))
    require(proof.pop("packageSha256").lower() == digest(package), proof)
    require(proof["contract"]["operations"] == [
        dict(name=READ, inputs=["int"], output="int", effect="read", resource=None,
             groups=None, possible=True)], proof)
    return flags, digest(package), proof


def prepare(folder):
    for name in ("Shelf.gv", "Shelf.gv.json", "Desk.gv", "Desk.gv.json", "Desk.gv.tests.json", "stock.json"):
        shutil.copyfile(HERE / name, folder / name)
    initial, before, proof = compile_shelf(folder, 12)
    shelf = folder / "Shelf.gv"
    original = shelf.read_bytes()
    require(original.count(b"var target = 12;") == 1, "expected a single target declaration")
    shelf.write_bytes(original.replace(b"var target = 12;", b"var target = 15;"))
    edited, after, revised = compile_shelf(folder, 15)
    require(initial[-1] != edited[-1] and before != after and proof == revised,
            "edited rule must change both digests but preserve read evidence")
    for actual, stale in ((initial, edited), (edited, initial)):
        cli(LIB, "package", "--module", actual[1], stale[-1], "--entry", ENTRY, folder / "Desk.gv",
            reject=b"incorrect SHA-256 pin")
    return initial, before, edited, after


def verify(folder):
    base, before, edit, after = prepare(folder)
    desk = folder / "Desk.gv"
    cases = folder / "Desk.gv.tests.json"
    stock = folder / "stock.json"
    table = ("--table", stock)
    denied = b"Use --table and --allow-read"
    missing = b"No local row for host.Bookshop.Shelf.OnHand(7)"

    def driver(action, *options, shelf=None, reject=None):
        tail = (desk,) if shelf is None else (desk, "-")
        data = b"" if shelf is None else f"{shelf}\n".encode()
        return cli(DRIVER, "--package", action, "--entry", ENTRY, *options, *tail, data=data, reject=reject)

    def inspect(module, package, bound=True):
        report = json.loads(driver("inspect", *module, *(table if bound else ())))
        identity = dict(schema="give.local-binding.v1", host="Give.Local.Table", entry=ENTRY,
                        inputs=["int"], output="int",
                        source=dict(file=desk.name, sha256=digest(desk),
                                    projectSha256=digest(folder / "Desk.gv.json")),
                        modules=[dict(name="Bookshop.Shelf", sha256=module[-1])],
                        packageSha256=package,
                        read=dict(name=READ, inputs=["int"], output="int", effect="read"),
                        tableSha256=digest(stock) if bound else None)
        expected = sha256(json.dumps(identity, separators=(",", ":")).encode()).hexdigest() if bound else None
        require(report == dict(identity=identity, grantSha256=expected), report)
        return report["grantSha256"]

    def exercise(module, grant, target, rows, *, saved=False):
        # Approval applies only to this fixed in-memory test binding.
        options = (*module, *table, "--allow-read", grant)
        inputs = [1, 2, 3, 4, 5, 6, 0]
        answers = []
        for shelf in inputs:
            if shelf <= 0 or (shelf != 1 and rows[shelf] < 0):
                answers.append(dict(input=str(shelf), failure="Contract"))
                driver("run", *options, shelf=shelf, reject=b"Give failure: Contract.")
            else:
                count = 8 if shelf == 1 else rows[shelf]
                value = str(max(0, target - count))
                answers.append(dict(input=str(shelf), value=value))
                require(json.loads(driver("run", *options, shelf=shelf)) == value, shelf)
        expected = dict(schema="give.tests.v1", cases=answers)
        if saved:
            require(json.loads(cases.read_bytes()) == expected, "unexpected saved cases")
        else:
            cases.write_text(json.dumps(expected))
        result = driver("test", *options)
        require(b"7 cases, checked and prepared" in result, result)

    inspect(base, before, bound=False)
    original = inspect(base, before)
    approved = (*base, *table, "--allow-read", original)
    rows = {2: 12, 3: 5, 4: 0, 5: 18, 6: -1}
    document = json.loads(stock.read_bytes())
    require({r["input"]: r["value"] for r in document["rows"]} == rows, "unexpected stock table")
    exercise(base, original, 12, rows, saved=True)

    # Neither dormant demand nor a case predicting a failure authorizes a lookup.
    def predict(shelf, **outcome):
        cases.write_text(json.dumps(dict(schema="give.tests.v1", cases=[dict(input=str(shelf), **outcome)])))

    predict(1, value="4")
    driver("test", *base, *table, reject=denied)
    driver("run", *base, "--allow-read", original, shelf=1, reject=denied)
    driver("run", *base, *table, shelf=1, reject=denied)
    predict(0, failure="Contract")
    driver("test", *table, "--allow-read", original, reject=b"Missing import 'Bookshop.Shelf'")
    driver("test", *base, "--allow-read", original, reject=denied)
    for bad in ("", "xyz", "0" * 64, original[:-1]):
        driver("test", *base, *table, "--allow-read", bad, reject=denied)
    for actual, stale in ((base, edit), (edit, base)):
        driver("test", "--module", actual[1], stale[-1], *table, "--allow-read", original,
               reject=b"incorrect SHA-256 pin")
    predict(2, value="1")
    driver("test", *approved, reject=b"Expected 1, got 0.")
    predict(2, failure="Contract")
    driver("test", *approved, reject=b"Expected Contract, got 0.")
    predict(6, failure="Overflow")
    driver("test", *approved, reject=b"Expected Overflow, got Contract.")
    predict(7, failure="Contract")
    driver("test", *approved, reject=missing)
    driver("run", *approved, shelf=7, reject=missing)

    revised = inspect(edit, after)
    require(revised != original, "library edit did not invalidate approval")
    driver("run", *edit, *table, "--allow-read", original, shelf=2, reject=denied)
    exercise(edit, revised, 15, rows)

    # Change a row while holding source, pin and package constant.
    next(row for row in document["rows"] if row["input"] == 2)["value"] = 7
    stock.write_text(json.dumps(document))
    updated = inspect(base, before)
    require(updated != original, "table edit did not invalidate approval")
    driver("run", *approved, shelf=2, reject=denied)
    exercise(base, updated, 12, rows | {2: 7})

    for changes, refusal in (
        (dict(name="host.Other.Shelf.OnHand"), b"does not match the qualified read"),
        (dict(rows=[]), b"1..256 rows"),
        (dict(rows=[dict(input=n, value=0) for n in range(257)]), b"1..256 rows"),
        (dict(rows=document["rows"] * 2), b"distinct int inputs"),
    ):
        stock.write_text(json.dumps(document | changes))
        driver("inspect", *base, *table, reject=refusal)
    print("PASS Bookshop source and pins, checked and prepared cases, CLI outcomes, edits and refusals")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        verify(Path(temp))
