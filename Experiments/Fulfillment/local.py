# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the local terminal and the editor's private, single-order protocol.

Use a directory created by check.py --out and build LocalRequests in Release first.
The receiver is in memory. Each launch starts with an empty journal.
"""
import argparse
from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
from struct import pack
import subprocess
from uuid import uuid4

HERE = Path(__file__).resolve().parent
DLL = HERE.parent / "LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
HOSTS = json.loads((HERE.parent / "Editor/client/localRequests.json").read_bytes())
HOST, = (h for h in HOSTS if h["entry"] == "Fulfillment.Api.Submit")
VERSION, = HOST["versions"]
HASHES = {**HOST["files"], **VERSION["pins"], "application.json": VERSION["package"]}


def require(condition, detail):
    if not condition:
        raise AssertionError(detail)


def invoke(data, *args, failure=None):
    proc = subprocess.run(["dotnet", DLL, *args], input=data, capture_output=True, timeout=20)
    if failure is None:
        require(proc.returncode == 0 and not proc.stderr, (args, proc.returncode, proc.stderr))
    else:
        require(proc.returncode == 1 and failure.encode() in proc.stderr, (args, proc.returncode, proc.stderr))
    return [json.loads(line) for line in proc.stdout.splitlines()]


def order(ident, sku=7, units=3):
    return b"submit " + b64encode(pack(">qHH", ident, sku, units))


def status(ident, state="Absent", sku=None, units=None, charge=None, receipt=None):
    return dict(id=str(ident), state=state, sku=sku, units=units, charge=charge, receipt=receipt)


def terminal(plans):
    app = plans / "application.json"
    pending = status(17, "Unknown", 7, 3, 27)
    saved = status(17, "Confirmed", 7, 3, 27, "101")
    absent = dict(error="MissingReceipt")
    repeated = dict(result="101")
    conflict = dict(error="DifferentOrder")
    total = 0
    for mode, proof, answer in [("--lose-reply", saved, repeated), ("--drop-write", pending, absent)]:
        # Same observation until a receipt exists. Today's payload cannot
        # replace the original charge, even after acknowledgement loss.
        lines = [order(17), b"status 17", order(17), order(17, units=2), b"reconcile 17",
                 b"status 17", order(17), order(17, sku=8), b"reconcile 17", order(18)]
        rows = invoke(b"\n".join(lines)+b"\n", app, mode)
        expected = [dict(error="OutcomeUnknown"), pending, absent, conflict, proof, proof, answer,
                    conflict, proof, dict(result="102" if mode == "--lose-reply" else "101")]
        require(rows == expected, (mode, rows))
        total += len(rows)

    max_id = 2**63-1
    cases = [(b"status 17", status(17)), (b"reconcile 17", status(17)),
             (order(17, units=6), dict(result="-1")), (b"status 17", status(17)),
             (order(17), repeated), (order(17), repeated), (b"reconcile 17", saved),
             (order(17, units=1), conflict), (order(19, 9, 2), dict(error="Overflow")),
             (b"status 19", status(19)), (order(19, 9, 1), dict(result="102")),
             (b"status 19", status(19, "Confirmed", 9, 1, 2**31-1, "102")),
             (order(max_id, 8, 100), dict(result="103")),
             (f"status {max_id}".encode(), status(max_id, "Confirmed", 8, 100, 0, "103")),
             (order(20, 65535, 65535), dict(result="-1"))]
    cases.extend((bad, dict(error="Contract")) for bad in
                 [order(0), order(-1), order(-(2**63)), order(1, 0), order(1, units=0)])
    cases.extend((bad, dict(error="InvalidCommand")) for bad in
                 [b"", b" ", b"status  17", b"status 017", b"status 0", b"status -1",
                  b"status 9223372036854775808", b"status 17\0", b"status 1\r7",
                  b"lookup 17", b"reconcile +17", b"submit !!!!AAAAAAAAAAAA", b"submit AAAAAAAAAAAAAA==",
                  b"submit " + b"\xff"*16, b"x"*8192 + order(17)])
    cases.append((b"status 17", saved))
    rows = invoke(b"\r\n".join(k for k, _ in cases)+b"\r\n", app)
    require(rows == [v for _, v in cases], rows)
    require(invoke(b"status 17\n" + order(17), app, failure="Incomplete command") == [status(17)],
            "partial submit response")
    require(not invoke(order(17)+b"\n", plans/"pure.json", failure="Local request stopped."),
            "accepted a quote-only application")
    return total + len(rows)


def editor(plans):
    contents = {name: (plans / name).read_bytes() for name in HASHES}
    require({name: sha256(data).hexdigest() for name, data in contents.items()} == HASHES, "fixture pins")
    files = {name: b64encode(data).decode() for name, data in contents.items() if name != "application.json"}
    run = str(uuid4())

    def request(values, commands, identity=run):
        return json.dumps(dict(run=identity, requestId="17", scenario="submit", files=values)).encode() + b"\n" + commands

    def demo(commands, failure=None):
        rows = invoke(request(files, commands), "--editor", failure=failure)
        first, *views = rows
        require(all(row["run"] == run and row["requestId"] == "17" and row["scenario"] == "submit" for row in rows) and first["stage"] == "ready" and
                first["canPublish"] and first["host"] == "Give.Fulfillment.Local" and first["entry"] == "Fulfillment.Api.Submit" and
                first["package"] == HASHES["application.json"] and first["hashes"] == HASHES, first)
        calls = [("Available", 4), ("UnitPrice", 6), ("Publish", 22)]
        require(first["operations"] == ["host.Fulfillment.Api."+name for name, _ in calls], first)
        require(len(first["sites"]) == 3, first)
        for (name, slot), site in zip(calls, first["sites"]):
            source = contents["Api.gv"].decode()
            index = source.index(name+"(" + ("order.id" if name == "Publish" else "order.sku"))
            require(site["file"] == "Api.gv" and site["method"] == first["entry"] and site["slot"] == slot and
                    site["provider"] == "host.Fulfillment.Api."+name and site["start"] == index and
                    site["length"] == source.index(")", index) + 1 - index, site)
        prefix = []
        for view in views:
            require(not view["truncated"] and view["events"][:len(prefix)] == prefix, view)
            prefix = view["events"]
        return [(v["stage"], v["finished"], v["calls"], v["writes"], v["publication"]) for v in views]

    held = ("held", False, 2, 0, "Checking")
    draining = ("draining", False, 2, 0, "Checking")
    canceled = ("canceled", True, 2, 0, "Absent")
    completed = ("completed", True, 3, 1, "Confirmed")
    cases = [(b"start\ncancel\ndrain\nclose\n", [held, draining, canceled], None),
             (b"start\nrelease\nclose\n", [held, completed], None),
             (b"start\n", [held], None), (b"start\ncancel\n", [held, draining], None),
             (b"close\n", [], None), (b"start\nrelease", [held], "Incomplete command"),
             (b"start\nrelease\nrelease\n", [held, completed], "Unexpected editor command"),
             (b"start\ncancel\nrelease\n", [held, draining], "Unexpected editor command"),
             (b"start\nstart\n", [held], "Unexpected editor command"),
             (b"release\n", [], "Unexpected editor command")]
    for commands, expected, failure in cases:
        rows = demo(commands, failure)
        require(rows == expected, (commands, rows))

    invalid = [request({}, b"start\n"), request(files, b"start\n", "17"),
               request(dict(files, extra=""), b"start\n"), b" "*32769+b"\nstart\n"]
    for name in files:
        invalid.append(request({**files, name: b64encode(contents[name]+b" ").decode()}, b"start\n"))
    for payload in invalid:
        require(not invoke(payload, "--editor", failure="Local request stopped."), "unexpected handshake")
    return len(cases), len(invalid)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--plans", type=Path, required=True)
    plans = parser.parse_args().plans.resolve()
    replies = terminal(plans)
    sessions, rejected = editor(plans)
    print(f"PASS local Fulfillment {replies} terminal replies, {sessions} editor sessions, {rejected} rejected handshakes")


if __name__ == "__main__":
    main()
