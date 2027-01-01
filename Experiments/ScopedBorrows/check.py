# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross the public model and service boundaries without enabling any trial grammar there."""
import base64
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / "ExpressionChecks"))
from block_models import HOST
from indexing import LIBRARY, TOOL, check, run, source

STUDY = HERE / "Study/bin/Release/net10.0/ScopedStudy.dll"
LABELS = HERE / "Examples/Labels.gvs"
OBLIGATIONS = HERE / "Examples/Obligations.gvs"


def study(*args, reject=None):
    return run("dotnet", STUDY, *args, reject=reject).strip()


def production(folder):
    # These diagnostics describe what would have to change for a real port.
    cases = [
        ("Helper", """view Body(view data) { return data[1..]; }
public int main(bytes data) { return ByteCount(Body(data[..])); }""", None, "GV4002"),
        ("Record", """record Label { int key; view body; }
Label Read(bytes data) { return Label(data[0], data[1..]); }
public int main(bytes data) { return ByteCount(Read(data).body); }""", "GV2004", "GV4004"),
        ("Capture", """public int main(bytes data) {
    var part = data[1..]; var get = (int i) => part[i]; return get(0);
}""", "GV2038", "GV2038"),
        ("Owned", """public int main(bytes data) {
    var part = Retain(data[1..]); var get = (int i) => part[i]; return get(0);
}""", None, None),
        ("Escape", "public view main(bytes data) { return data[..]; }", "GV2005", "GV4002")
    ]
    for name, body, single, package in cases:
        path = source(folder, name, "namespace " + name + ";\n" + body)
        for mode, failure in (("project-plan", single), ("package", package)):
            payload = run("dotnet", LIBRARY, mode, path, reject=failure)
            if not failure:
                doc = json.loads(payload)
                check("schema" in doc and b"scoped" not in payload.lower(), name)
    print("PASS existing helper, capture and record boundaries, explicit owned capture, no exported view")


def model(folder, name, text, profile="views"):
    path, binary, decoded, assembly, replay = (
        folder / (name + "." + ext) for ext in ("gasm", "gmb", "json", "roundtrip.gasm", "roundtrip.gmb"))
    path.write_bytes(text.rstrip() + b"\n")
    for before, after in ((path, binary), (binary, decoded), (decoded, assembly), (assembly, replay)):
        run("dotnet", TOOL, profile, before, after)
    check(assembly.read_bytes() == path.read_bytes() and binary.read_bytes() == replay.read_bytes(),
          ("model changed", name))
    package = json.loads(decoded.read_bytes())
    check(b'"scoped"' not in decoded.read_bytes() and b'"Label"' not in decoded.read_bytes(), name)
    check(package["schema"].startswith("give.entries."), package["schema"])
    return decoded


def serve(package, name, inputs, mode):
    requests = [dict(id=str(i), entry="Scope." + name, args=args) for i, args in enumerate(inputs)]
    wire = b"".join(json.dumps(r).encode() + b"\n" for r in requests)
    output = run("dotnet", HOST, "--serve", package, "--workers", "4", *mode, data=wire)
    rows = [json.loads(line) for line in output.splitlines()]
    check(len(rows) == len(inputs) and {r["id"] for r in rows} == {q["id"] for q in requests}, "incomplete replay")
    check(all(not r["calls"] and r["publication"] is None for r in rows), "unexpected authority")
    return [(row["value"], row["failure"]) for row in sorted(rows, key=lambda r: int(r["id"]))]


def encode(data):
    return base64.b64encode(data).decode("ascii")


def verify(folder):
    inspect = study("show", LABELS, "Inspect")
    first = model(folder, "source", inspect)
    other = model(folder, "direct", (HERE / "Examples/Inspect.gasm").read_bytes())
    check(first.read_bytes() != other.read_bytes(), "expected separate implementations")
    before = model(folder, "before", study("before", LABELS, "Later", "bytesToKeep"))
    after = model(folder, "after", study("after", LABELS, "Later", "bytesToKeep"), "owned")
    refused = folder / "no-downgrade.gmb"
    run("dotnet", TOOL, "format", before, refused, reject="views profile")
    check(not refused.exists(), "mismatched profile produced output")
    for verb, rule, value, error in (
        ("after", "First", "-", "still needs borrowed input"),
        ("before", "Later", "-", "still needs borrowed input"),
        ("after", "DeferredNumber", "-", "still needs borrowed input"),
        ("after", "Later", "label", "owned scalar"),
        ("after", "Later", "wrong", "No local value")):
        study(verb, LABELS, rule, value, reject=error)
    study("after", OBLIGATIONS, "Validated", "-", reject="borrowed input")
    study("before", OBLIGATIONS, "OptionalCopy", "selected", reject="unused computation")
    study("show", OBLIGATIONS, "LeakNested", reject="Cannot publish")
    study("run", LABELS, "Inspect", "07", "300", "true", reject="Bounds")
    study("run", LABELS, "Inspect", "", "-1", "true", reject="InvalidValue")
    study("run", LABELS, "Inspect", "64", "-1", "true", reject="Contract")
    study("defer", LABELS, "Later", "bytesToKeep", "07", "0", reject="InvalidValue")
    check(study("run", LABELS, "Inspect", "07", "300", "false") == b"7", "dormant slice")
    check(study("defer", LABELS, "Later", "bytesToKeep", "072A2B", "2") == b"42", "copy before release")
    check(study("defer", LABELS, "DeferredNumber", "number", "07", "300") == b"8", "number before release")
    check(study("defer", OBLIGATIONS, "Outer", "-", "", "-1") == b"17", "discarded field")

    inputs, windows, answers, selected, resumed = [], [], [], [], []
    for size in [0, 1, 2, 4, 9]:
        for tag in [0, 7, 99, 100, 253]:
            data = bytes([tag, *range(42, 42 + size)])[:size]
            for length in [-2**31, -1, 0, 1, 2, size - 1, size, 2**31 - 1]:
                error = "InvalidValue" if not data else "Contract" if tag >= 100 else None
                bounds = error or ("Bounds" if length < 0 or length > size - 1 else None)
                args = [encode(data), str(length)]
                for detail in (True, False):
                    inputs.append([*args, detail])
                    failure = bounds if detail else error
                    answers.append((None if failure else str(length if detail else tag), failure))
                windows.append(args)
                selected.append((None if bounds else encode(data[1:length + 1]), bounds))
                if not bounds:
                    resumed.append(("42", None) if length else (None, "InvalidValue"))
    for mode in (["--checked"], []):
        for artifact in (first, other):
            check(serve(artifact, "Inspect", inputs, mode) == answers, (artifact, mode))
        rows = serve(before, "Later", windows, mode)
        check(rows == selected, "wrong preparation or failure order")
        kept = [[value] for value, failure in rows if not failure]
        check(serve(after, "Later", kept, mode) == resumed, "resumed with wrong result or failure")
    print("PASS scoped CLI and portable models,", 2 * len(inputs) + len(windows) + len(resumed),
          "requests per mode, owned snapshots only at resume")


if __name__ == "__main__":
    with TemporaryDirectory() as temp:
        production(Path(temp))
        verify(Path(temp))
