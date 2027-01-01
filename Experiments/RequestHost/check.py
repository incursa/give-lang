# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise source packages, inspection and the long-lived host through their public CLIs."""
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SAMPLE = ROOT / "examples/service"
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"


def run(tool, *args, data=b"", reject=False):
    proc = subprocess.run(["dotnet", tool, *args], input=data, capture_output=True, timeout=30)
    if proc.returncode != int(reject) or bool(proc.stderr) != reject or (reject and proc.stdout):
        raise AssertionError((args, proc.returncode, proc.stderr, proc.stdout[:120]))
    return proc.stdout


with tempfile.TemporaryDirectory() as tmp:
    path = Path(tmp) / "routes.json"
    raw = run(LIB, "package", SAMPLE / "Api.gv", SAMPLE / "Math.gv")
    path.write_bytes(raw)
    run(LIB, "inspect-route", path, "Pricing.Math.Scale", reject=True)
    for route, possible in (("Total", False), ("Sale", True)):
        info = json.loads(run(LIB, "inspect-route", path, "Store.Api." + route))
        header = "host.Store.Api.Header"
        if [h["possible"] for h in info["hostCalls"] if h["name"] == header] != [possible]:
            raise AssertionError(info)
        if header not in {r["name"] for r in info["requirements"]}:
            raise AssertionError("Dormant hook escaped preflight")

    fixture = (SAMPLE / "requests.txt").read_bytes()
    fixture += b"Store.Api.Status|deny||\nStore.Api.Total|allow|2147483647|unused\ninvalid\n"
    records = [json.loads(line) for line in run(HOST, path, data=fixture).splitlines()]
    expected = [
        (85, None, "ABP"), (65, None, "ABP"), (108, None, "ABHP"),
        (None, "UnauthorizedAccessException", "A"), (204, None, "A"),
        (None, "FormatException", "ABH"), (None, "OperationCanceledException", "A"),
        (47, None, "ABP"), (None, "UnauthorizedAccessException", "A"),
        (None, "OverflowException", "AB"), (None, "InvalidDataException", ""),
    ]
    published = 0
    names = dict(A="Authorize", B="Body", H="Header", P="Publish")
    for i, (record, (result, error, trace)) in enumerate(zip(records, expected, strict=True), 1):
        published += trace.count("P")
        calls = ["host.Store.Api." + names[c] for c in trace]
        if record != dict(sequence=i, result=result, error=error, observed=calls, publications=published):
            raise AssertionError((i, record))

    doc = json.loads(raw)
    doc["exports"].remove("Store.Api.Total")
    path.write_text(json.dumps(doc))
    run(HOST, path, data=fixture, reject=True)
    path.write_bytes(raw.replace(b'host.Store.Api.Header', b'host.Store.Api.Other'))
    run(HOST, path, data=fixture, reject=True)
    path.write_bytes(raw[:-1])
    run(HOST, path, data=fixture, reject=True)

print("PASS package CLI and 11 requests including cancellation, strict completion and failure recovery")

with tempfile.TemporaryDirectory() as tmp:
    folder = Path(tmp)
    billing = ROOT / "examples/billing"
    library = folder / "library.json"
    library.write_bytes(run(LIB, "compose", billing / "Money.json"))
    files = [billing / "Limits.gv", billing / "Billing.gv"]
    path = folder / "program.json"
    run(LIB, "package", *files, reject=True)
    raw = run(LIB, "package", "--library", library, *files)
    path.write_bytes(raw)
    fixture = (billing / "requests.txt").read_bytes()
    results = run(HOST, "--billing", path, data=fixture)
    if results != run(HOST, "--billing-checked", path, data=fixture):
        raise AssertionError("Specialization changed observable work")
    rows = [json.loads(row) for row in results.splitlines()]
    expected = [
        ("1.445", 1, None, None), ("0", 1, None, None),
        (None, 1, "Money.Parse", "ContractException"), ("-1.445", 2, None, None),
        (None, 2, "Money.Fee", "OverflowException"), ("107.50", 3, None, None),
    ]
    for i, (row, (result, posted, failed, error)) in enumerate(zip(rows, expected, strict=True), 1):
        calls = ["Admit"] if i == 2 else ["Admit", "Amount"] if failed else ["Admit", "Amount", "Post"]
        if row != dict(sequence=i, result=result, calls=calls, posted=posted, failed=failed, error=error):
            raise AssertionError(row)
    for route, proven in (("Tax", True), ("AnyTax", False)):
        analysis = json.loads(run(LIB, "inspect-route", path, "Store.Billing." + route))
        checks = {c["check"]["operation"]: c["check"]["proven"] for c in analysis["proof"]["checks"]}
        if checks != {"Require": proven, "Add": True}:
            raise AssertionError(checks)
    plan = json.loads(raw)
    if plan["schema"] != "give.entries.v2":
        raise AssertionError("Expected linked schema")
    charge = json.loads(run(LIB, "inspect-route", path, "Store.Billing.Charge"))
    if {c["entry"] for c in charge["scalarCalls"]} != {"Money.Parse", "Money.Format", "Money.AddFee", "Money.Fee"}:
        raise AssertionError(charge)
    for mutate in [
        lambda d: d.pop("library"),
        lambda d: d.update(schema="give.entries.v1"),
        lambda d: d.update(proof=True),
        lambda d: d["exports"].append("Store.Billing.WithFee"),
        lambda d: d["library"]["entries"].pop(),
        lambda d: next(p for p in d["library"]["parts"] if p["name"] == "Money.Fee").update(inputModule="0"*64),
    ]:
        changed = json.loads(raw)
        mutate(changed)
        path.write_text(json.dumps(changed))
        run(HOST, "--billing", path, data=fixture, reject=True)
    path.write_bytes(raw.replace(b'"Field.1"', b'"Field.99"'))
    run(HOST, "--billing", path, data=fixture, reject=True)

print("PASS typed billing, scoped proofs, ordered publication, failure and package preflight")
