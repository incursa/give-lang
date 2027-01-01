# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Author Lines.gasm's compact and JSON peers independently with --compact or
--json. With no flags, build just the converter and host and test all three.
"""
import base64
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
TOOL = HERE / "Tool/bin/Release/net10.0/ModelTool.dll"
HOST = HERE.parent / "RequestHost/bin/Release/net10.0/RequestHost.dll"
VALUES = ["one", "two", "\ufeff💡", "\u00e9", "e\u0301", "a\r\nb\0", '"\\', ""]
MIB = 1 << 20


def payload(items):
    return b"".join(len(data).to_bytes(4, "little") + data
                    for data in (s.encode("utf-8") for s in items))


def count(n):
    # Outer GML counts are unsigned varints. Inner lengths are fixed-width.
    return bytes([n]) if n < 128 else bytes([128 | (n & 127)]) + count(n >> 7)


def compact(*definitions):
    # Profile 14, no records, descriptors, parts, routes or imports.
    return b"GML\0\x0e\0\0\0\0\0" + count(len(definitions)) + b"".join(definitions)


def constant(name, data):
    key = name.encode("ascii")
    return (count(len(key)) + key + bytes([1, 0, 5, 1, 96, 5])
            + count(len(data)) + data + bytes([1, 0]))


def choice(data, dormant=False, other=b""):
    # %1 is either an i32 argument or a constant zero. Slot %2 is guarded
    # by +%1, slot %3 by -%1. The guard references use zigzag encoding.
    prefix = (b"\x0dLines.Dormant" + bytes([1, 0, 5, 4, 0, 0, 0]) if dormant
              else b"\x0cLines.Choose" + bytes([1, 1, 0, 5, 3]))
    return (prefix + bytes([128 | 96, 5]) + count(len(data)) + data + bytes([1, 1, 2])
            + bytes([128 | 96, 5]) + count(len(other)) + other + bytes([1, 1, 1])
            + bytes([1, 5, 3, 1, 2, 3, 4, 0]))  # select, result, no completion roots


def binary():
    return compact(constant("Lines.Blank", payload([""])), choice(payload(VALUES)))


def package():
    def step(slot, name, items=None, guards=()):
        form = {"Parameter": "argument", "Select": "select", "Lines": "constant"}[name]
        activity = dict(id=slot, form=form, name=name, type="int" if name == "Parameter" else "lines",
                        inputs=[1, 2, 3] if name == "Select" else [], guards=list(guards), after=[],
                        effect="pure", resource=None, literal=0 if name == "Parameter" else None)
        if items is not None:
            activity["bytes"] = base64.b64encode(payload(items)).decode("ascii")
        return dict(activity=activity, previous=None)

    def body(name, steps):
        plan = dict(steps=steps, result=len(steps), roots=[len(steps)])
        return dict(schema="monad.computation.v5", exports=[dict(name=name, plan=plan)])

    return dict(schema="give.entries.v14", exports=["Lines.Blank", "Lines.Choose"], bodies=[
        body("Lines.Blank", [step(1, "Lines", [""])]),
        body("Lines.Choose", [step(1, "Parameter"), step(2, "Lines", VALUES, [1]),
                              step(3, "Lines", [], [-1]), step(4, "Select")])])


def convert(folder, source, data, target, profile="lines", reject=False):
    path, out = folder / ("in." + source), folder / ("out." + target)
    path.write_bytes(data)
    proc = subprocess.run(["dotnet", TOOL, profile, path, out], capture_output=True, timeout=60)
    if reject:
        if (proc.returncode != 1 or proc.stdout or not proc.stderr.startswith(b"give model:")
                or out.exists()):
            raise AssertionError((profile, source, data[:90], proc.returncode, proc.stderr[:300]))
        return
    if proc.returncode or proc.stdout or proc.stderr:
        raise AssertionError((profile, source, data[:90], proc.returncode, proc.stderr[:300]))
    result = out.read_bytes()
    out.unlink()
    return result


def round_trips(folder):
    fixtures = {"gasm": (HERE / "examples/Lines.gasm").read_bytes(), "gmb": binary(),
                "json": json.dumps(package()).encode()}
    for source, data in fixtures.items():
        for target, expected in fixtures.items():
            actual = convert(folder, source, data, target)
            if target == "json":
                actual, expected = json.loads(actual), package()
            if actual != expected:
                raise AssertionError((source, target, str(actual)[:300]))
    model = folder / "lines.json"
    model.write_bytes(convert(folder, "gmb", binary(), "json"))
    cases = [("Lines.Blank", [], [""]), ("Lines.Choose", ["0"], []),
             ("Lines.Choose", ["1"], VALUES), ("Lines.Choose", ["-1"], VALUES)]
    requests = "".join(json.dumps(dict(id=str(i), entry=name, args=args)) + "\n"
                       for i, (name, args, _) in enumerate(cases))
    result = subprocess.run(["dotnet", HOST, "--serve", model, "--checked"], input=requests.encode(),
                            capture_output=True, check=True, timeout=30)
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    expected = [dict(id=str(i), value=value, failure=None, calls=[], publication=None)
                for i, (_, _, value) in enumerate(cases)]
    if rows != expected:
        raise AssertionError(rows)
    return fixtures


def bytes_control(folder):
    # The original header, opcode and octets do not change in profile 13.
    old = b"\x0bBinary.Test" + bytes([1, 0, 4, 1, 95, 4, 3, 0, 255, 65, 1, 0])
    original = b"GML\0\r\0\0\0\0\0\x01" + old
    listing = (HERE / "examples/Binary.gasm").read_bytes()
    if convert(folder, "gasm", listing, "gmb", "bytes") != original:
        raise AssertionError("Changed profile 13")
    mixed = compact(old, constant("Lines.Blank", payload([""])))
    doc = convert(folder, "gmb", mixed, "json")
    if ([b["schema"] for b in json.loads(doc)["bodies"]] != ["monad.computation.v4", "monad.computation.v5"]
            or convert(folder, "json", doc, "gmb") != mixed):
        raise AssertionError("Mixed Bytes and Lines changed a body version or payload")


def corruptions(fixtures):
    raw, text = fixtures["gmb"], fixtures["gasm"]
    for extension, data in fixtures.items():
        yield extension, data, "bytes"
    for extension, data, old in (
            ("gmb", raw, raw[:4] + b"\r" + raw[5:]),
            ("gasm", text, text.replace(b"checked.lines.1", b"checked.bytes.1")),
            ("json", fixtures["json"], fixtures["json"].replace(b"give.entries.v14", b"give.entries.v13"))):
        if data == old:
            raise AssertionError("Profile mutation missed")
        for profile in ("lines", "bytes"):
            yield extension, old, profile

    # A bytes-only definition still needs its own label.
    yield "gasm", (HERE / "examples/Binary.gasm").read_bytes().replace(
        b"checked.bytes.1", b"checked.lines.1"), "lines"
    marker = bytes([96, 5, 4])
    for damaged in (raw[:-1], raw + b"\0", raw.replace(marker, bytes([95, 5, 4])),
                    raw.replace(marker, bytes([96, 4, 4])), raw.replace(marker, b"\x60\x05\x84\0"),
                    raw.replace(marker, b"\x60\x05" + count(MIB + 1))):
        if damaged == raw:
            raise AssertionError("Opcode mutation missed")
        yield "gmb", damaged, "lines"

    # Outer framing stays valid. The bad literal is never demanded.
    for block in (b"\0", b"\0\0\0", b"\xff" * 4, b"\0\0\0\x01a", b"\x02\0\0\0a",
                  payload(["ok"]) + b"\0", b"\x01\0\0\0\x80", b"\x02\0\0\0\xc0\x80",
                  b"\x03\0\0\0\xed\xa0\x80", b"\x04\0\0\0\xf4\x90\x80\x80",
                  b"\x01\0\0\0\xc3\x01\0\0\0\xa9"):
        yield "gmb", compact(choice(block, dormant=True)), "lines"

    for value in (b'lines "00000000"', b'lines(1)', b'lines("a",)', b'lines("a" "b")',
                  b'lines("\\ud800")', b'lines("\xff")'):
        yield "gasm", text.replace(b'lines("")', value), "lines"
    yield "json", fixtures["json"].replace(b"monad.computation.v5", b"monad.computation.v4"), "lines"
    doc = package()
    doc["bodies"][1]["exports"][0]["plan"]["steps"][1]["activity"]["inputs"] = [1]
    yield "json", json.dumps(doc).encode(), "lines"
    for change in [dict(bytes=None), dict(bytes="AAAAAB=="), dict(bytes="AAAAAA== "),
                   dict(bytes="AAAAAA"), dict(bytes="AQAAAP8="), dict(literal=0),
                   dict(text=""), dict(name="Bytes"), dict(type="bytes"), {}]:
        doc = package()
        activity = doc["bodies"][0]["exports"][0]["plan"]["steps"][0]["activity"]
        if change:
            activity.update(change)
        else:
            del activity["bytes"]
        yield "json", json.dumps(doc).encode(), "lines"


def limits(folder):
    # Both sides must be well formed so rejection isolates the quota.
    many = b"\0" * (4 * 65536)
    full = payload(["x" * (MIB - 4)])
    large = [constant(f"Lines.Full{i}", full) for i in range(8)]
    for good, bad in [
        (compact(constant("Lines.Many", many)), compact(constant("Lines.Many", many + bytes(4)))),
        (compact(choice(full, dormant=True)), compact(choice(full, dormant=True, other=bytes(4)))),
        (compact(*large), compact(*large, constant("Lines.More", bytes(4))))
    ]:
        if convert(folder, "gmb", good, "gmb") != good:
            raise AssertionError("Changed compact data at quota")
        convert(folder, "gmb", bad, "json", reject=True)


def check(folder):
    feed = folder / "offline"
    feed.mkdir()
    for project in (HERE / "Tool", HERE.parent / "RequestHost"):
        subprocess.run(["dotnet", "build", project, "-c", "Release", "-m:2", "-nr:false", "-v:q",
                        "-p:NuGetAudit=false", "--source", feed], check=True, timeout=180)
    bytes_control(folder)
    fixtures = round_trips(folder)
    dormant = compact(choice(payload(VALUES), dormant=True))
    if convert(folder, "gmb", dormant, "gmb") != dormant:
        raise AssertionError("Lost a dormant operand")
    rejected = 0
    for source, data, profile in corruptions(fixtures):
        convert(folder, source, data, "gmb" if source == "json" else "json", profile, reject=True)
        rejected += 1
    limits(folder)
    print(f"PASS Lines, 9 conversions, 4 checked calls, {rejected} rejected inputs, "
          "dormant guard and 3 quota pairs")


if __name__ == "__main__":
    if sys.argv[1:] == ["--compact"]:
        sys.stdout.buffer.write(binary())
    elif sys.argv[1:] == ["--json"]:
        print(json.dumps(package(), indent=2))
    elif not sys.argv[1:]:
        with TemporaryDirectory() as tmp:
            check(Path(tmp))
    else:
        sys.exit("Usage: lines.py [--compact | --json]")
