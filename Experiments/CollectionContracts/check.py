# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the two concrete Give traversals with exact and one-short visit budgets."""
from collections import defaultdict
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
DICT = ROOT / "examples/collections/Dictionary.gv"
SOURCES = [DICT, HERE / "Receipts.gv", HERE / "Meter.gv", HERE / "Zones.gv"]


def require(ok, detail):
    if not ok:
        raise AssertionError(detail)


def execute(*args, data=b"", reject=None):
    run = subprocess.run(["dotnet", *args], cwd=ROOT, input=data, capture_output=True)
    if reject:
        require(run.returncode == 1 and not run.stdout and f"error {reject}:" in run.stderr.decode(),
                (args, reject, run.stderr))
    else:
        require(run.returncode == 0, (args, run.stderr, run.stdout[:500]))
    return run.stdout


def negative(folder):
    path = folder / "Invalid.gv"
    original = (HERE / "Zones.gv").read_text(encoding="utf-8")
    for code, body in [
        ("GV2090", "return Count(Standard.values);"),
        ("MS5108", "return GetOr<string, int>(Standard, 7, 0);"),
        ("MS5108", "return Size<string, int>(7);"),
        ("MS5105", "for(var i=0;i<3;i++){var n=i;} return i;"),
        ("GV2034", "var n=0; foreach(var item in Standard){n=n+1;} return n;"),
    ]:
        path.write_text(original + "\npublic int Invalid() {" + body + "}\n", encoding="utf-8")
        execute(LIB, "package", DICT, HERE / "Receipts.gv", path, reject=code)
    print("PASS private storage, wrong key, wrong receiver, escaped index and unsupported foreach rejected")


def cases():
    # Exact charged visits, entry, arguments, result, failure.
    maximum = 2147483647
    yield 0, "Meter.SizeOf", [maximum, 2], 2, None
    yield 0, "Meter.SizeOf", [2, -1], None, "Contract"
    yield 0, "Meter.Reading", [7, 3, 2], 9, None
    for length, index in [(0, 0), (2, -1), (2, 2)]:
        yield 0, "Meter.Reading", [7, length, index], None, "Contract"
    yield 0, "Meter.Reading", [maximum, 2, 1], None, "Overflow"
    yield 0, "Meter.Bill", [7, 0, 1], "", None
    yield 0, "Meter.Bill", [7, 3, 0], "", None
    yield 1, "Meter.Bill", [maximum, 2, 1], "[0=2147483647]", None
    yield 2, "Meter.Bill", [7, 3, 15], "[0=7][1=8]", None
    yield 3, "Meter.Bill", [7, 3, 30], "[0=7][1=8][2=9]", None
    yield 2, "Meter.Bill", [1500000000, 3, maximum], None, "Overflow"

    yield 0, "Zones.SizeOf", [True], 0, None
    yield 0, "Zones.SizeOf", [False], 3, None
    for visits, empty, key, price in [
        (0, True, "Z", None), (1, False, "Z", 2), (2, False, "local", 0),
        (3, False, "A", 4), (3, False, "a", None), (3, False, "", None),
    ]:
        yield visits, "Zones.Has", [empty, key], price is not None, None
        yield visits, "Zones.Price", [empty, key, -7], -7 if price is None else price, None
    yield 0, "Zones.Bill", [True, 2], "", None
    yield 0, "Zones.Bill", [False, 0], "", None
    yield 1, "Zones.Bill", [False, 2], "[Z=2]", None
    yield 3, "Zones.Bill", [False, 3], "[Z=2][local=0][A=4]", None
    yield 3, "Zones.Bill", [False, 8], "[Z=2][local=0][A=4]", None


def serve(path, mode):
    batches = defaultdict(list)
    for visits, entry, args, value, fault in cases():
        batches[visits].append((entry, args, value, fault))
        if visits:
            batches[visits - 1].append((entry, args, None, "IterationLimit"))

    def wire(v):
        return str(v) if type(v) is int else v

    for limit, batch in sorted(batches.items()):
        expected = {}
        requests = []
        for entry, args, value, fault in batch:
            key = str(len(expected))
            requests.append(json.dumps(dict(id=key, entry=entry, args=list(map(wire, args)))))
            expected[key] = dict(id=key, value=wire(value), failure=fault, calls=[], publication=None)
        data = ("\n".join(requests) + "\n").encode()
        output = execute(HOST, "--serve", path, "--iteration-limit", str(limit), *mode, data=data)
        for line in output.splitlines():
            actual = json.loads(line)
            want = expected.pop(actual["id"])
            if want["failure"] == "IterationLimit":
                require(actual.pop("detail", ""), actual)
            require(actual == want, (limit, requests[int(actual["id"])], want, actual))
        require(not expected, ("missing replies", expected))
    print("PASS", "checked" if mode else "prepared", sum(map(len, batches.values())), "replies")


def main():
    with TemporaryDirectory() as temp:
        folder = Path(temp)
        path = folder / "collection.json"
        path.write_bytes(execute(LIB, "package", *SOURCES))
        negative(folder)
        serve(path, ["--checked"])
        serve(path, [])


if __name__ == "__main__":
    main()
