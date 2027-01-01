# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Bounded acceptance cases for Give's checked and prepared entry runners."""
from base64 import b64encode
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LIB = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
HOST = HERE.parent / "RequestHost/bin/Release/net10.0/RequestHost.dll"
MIN, MAX = -(1 << 31), (1 << 31) - 1
LONG_MIN, LONG_MAX = -(1 << 63), (1 << 63) - 1


def package(folder, source, *options):
    path = folder / (source.stem + ".json")
    path.write_bytes(subprocess.check_output(["dotnet", LIB, "package", *options, source], timeout=60))
    return path


def case(entry, args, result, calls=(), **fields):
    # All these entries return integers. A string expectation names a failure.
    cells = [str(v) if type(v) is int else v for v in args]
    return dict(entry=entry, args=cells, **fields), result, list(calls)


def compare(path, cases, *options):
    requests, expected = [], []
    sequence = 0
    for i, (request, result, calls) in enumerate(cases):
        requests.append(dict(id=str(i), **request))
        value = str(result) if isinstance(result, int) else None
        publication = None
        if "Publish" in calls and value is not None:
            sequence += 1
            publication = dict(sequence=sequence, value=value)
        expected.append(dict(id=str(i), value=value, failure=None if value is not None else result,
                             calls=calls, publication=publication))
    data = "".join(json.dumps(req) + "\n" for req in requests).encode()
    for mode in (["--checked"], []):
        cmd = ["dotnet", HOST, "--serve", path, *options, *mode]
        rows = subprocess.check_output(cmd, input=data, timeout=60).splitlines()
        if len(rows) != len(expected):
            raise AssertionError((cmd, len(rows), len(expected)))
        for request, want, raw in zip(requests, expected, rows):
            got = json.loads(raw)
            if want["failure"] in ("IterationLimit", "CallLimit"):
                got.pop("detail", None)  # Diagnostic wording is outside the contract.
            if got != want:
                raise AssertionError((cmd, request, want, got))
    return len(requests)


def division(folder):
    path = package(folder, HERE / "Division.gv")
    rows = []
    for x in (MIN, MIN + 1, -7, -1, 0, 1, 7, MAX):
        for y in (MIN, -3, -1, 0, 1, 3, MAX):
            if y == 0:
                raw = "DivisionByZero"
            else:
                magnitude = abs(x) // abs(y)
                quotient = -magnitude if (x < 0) != (y < 0) else magnitude
                raw = quotient if MIN <= quotient <= MAX else "Overflow"
            valid = isinstance(raw, int)
            rows.extend([
                case("Division.Raw", [x, y], raw),
                case("Division.Nonzero", [x, y], raw if y else "Contract"),
                case("Division.Exact", [x, y], raw if valid else "Contract"),
                case("Division.OrZero", [x, y], raw if valid else 0),
                case("Division.Demand", [False, x, y], 7),
                case("Division.Demand", [True, x, y], raw),
            ])
    # The Choose call fits. Starting Raw would consume another call.
    return compare(path, rows) + compare(path, [
        case("Division.Demand", [False, MIN, -1], 7),
        case("Division.Demand", [True, MIN, -1], "CallLimit"),
        case("Division.Demand", [False, MAX + 1, 0], "InvalidRequest"),
    ], "--call-limit", "1")


def savings(folder):
    original = package(folder, ROOT / "examples/learn/Savings.gv")
    tail = package(folder, HERE / "Tail.gv")

    def step(path, entry):
        doc = json.loads(path.read_bytes())
        definitions = {e["name"]: e["plan"] for b in doc["bodies"] for e in b["exports"]}
        loop, = [s["activity"]["name"] for s in definitions[entry]["steps"]
                 if s["activity"]["name"].startswith("Iterate.")]
        if doc["exports"] != [entry]:
            raise AssertionError(doc["exports"])
        return definitions[loop.removeprefix("Iterate.")]

    if step(original, "Savings.main") != step(tail, "Savings.Tail"):
        raise AssertionError("The seeded test no longer uses the same compiled loop step")
    last = MAX // 5
    prefix = 5 * (last - 1)
    if (last, prefix + 5, prefix + 10) != (429496729, 2147483645, 2147483650):
        raise AssertionError("Incorrect integer boundary")
    count = compare(original, [case("Savings.main", [n], 5 * max(n, 0))
                               for n in (MIN, -1, 0, 1, 2, 17, 100)], "--iteration-limit", "100")
    # Preserve the exact large inputs, with a hard cap before the first visit.
    count += compare(original, [case("Savings.main", [n], 0 if n <= 0 else "IterationLimit")
                                for n in (MIN, -1, 0, 1, last, last + 1)], "--iteration-limit", "0")
    return count + compare(tail, [
        case("Savings.Tail", [prefix, 1], 2147483645),
        case("Savings.Tail", [prefix, 2], "Overflow"),
        case("Savings.Tail", [2147483645, 1], "Overflow"),
    ], "--iteration-limit", "2")


def fastid(folder):
    route = "Incursa.Ids.FromGuid"
    path = package(folder, ROOT / "examples/fastid/Generation.gv", "--entry", route)
    if json.loads(path.read_bytes())["exports"] != [route]:
        raise AssertionError("Unexpected public FastId route")
    limit_max = (1 << 34) - 1
    zero = bytes(16)

    def guid(data, limit, expected):
        return case(route, [b64encode(data).decode("ascii"), limit], expected)

    rows = []
    # Any hash is reachable by choosing its little-endian bytes and a zero half.
    patterns = [zero, bytes(range(16)), b"\xff" * 16,
                bytes.fromhex("01020304050607081122334455667788")]
    patterns += [n.to_bytes(8, "little", signed=True) + bytes(8)
                 for n in (1, 1 << 30, LONG_MIN, LONG_MAX, -1)]
    for data in patterns:
        h = int.from_bytes(data[:8], "little") ^ int.from_bytes(data[8:], "little")
        seconds, entropy = divmod(h, 1 << 30)
        for limit in (0, 1, 123456, 1 << 33, limit_max):
            bits = (seconds % (limit + 1)) * (1 << 30) + entropy
            rows.append(guid(data, limit, bits if bits <= LONG_MAX else bits - (1 << 64)))
    count = compare(path, rows, "--iteration-limit", "16")
    count += compare(path, [guid(zero, 0, "IterationLimit")], "--iteration-limit", "15")
    invalid = [guid(bytes(n), 0, "Contract") for n in (0, 15, 17, 32)]
    invalid += [guid(zero, n, "Contract") for n in (LONG_MIN, -1, limit_max + 1, LONG_MAX)]
    invalid.append(case("Incursa.Ids.Constrain", [0, 0], "InvalidRequest"))
    return count + compare(path, invalid, "--iteration-limit", "0")


def visits(folder):
    path = package(folder, HERE / "Visits.gv")

    def book(extra, n, result, calls, header="unparseable", policy="allow"):
        return case("Calendar.Api.Book", [extra, n], result, calls.split(), policy=policy, header=header)

    count = compare(path, [
        book(True, MAX, -1, "Admit", policy="deny"),
        book(True, MAX, "Cancelled", "Admit", policy="cancel"),
        book(False, MAX, 7, "Admit Publish"),
        book(True, MIN, 0, "Admit Publish"),
        book(True, 0, 0, "Admit Publish"),
        book(True, 1, "IterationLimit", "Admit"),
        book(False, MAX + 1, "InvalidRequest", ""),
    ], "--calendar", "--iteration-limit", "0")
    return count + compare(path, [
        book(True, 1, "InvalidValue", "Admit Header"),
        book(True, 2, 6, "Admit Header Header Publish", "3"),
        book(True, 2, "Overflow", "Admit Header Header", str(LONG_MAX)),
        book(True, 3, "IterationLimit", "Admit Header Header", "2"),
        book(True, 1, -1, "Admit Header Publish", "-1"),
    ], "--calendar", "--iteration-limit", "2")


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        work = Path(directory)
        offline = work / "offline"
        offline.mkdir()
        for project in ("Library", "RequestHost"):
            subprocess.run(["dotnet", "build", HERE.parent / project, "-c", "Release", "-m:2",
                            "-nr:false", "-v:q", "-p:NuGetAudit=false", "--source", offline],
                           check=True, timeout=180)
        for suite in (division, savings, fastid, visits):
            print(f"PASS {suite.__name__} {suite(work)} requests per runner (checked and prepared)")
