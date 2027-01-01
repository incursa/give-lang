# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-check emitted v6/v7 inputs and module boundaries through the installed command surfaces."""
import hashlib
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[1]
LIB = ROOT / "Library/bin/Release/net10.0/Monad.Library.dll"
RUN = ROOT / "RecordRunner/bin/Release/net10.0/RecordRunner.dll"


def call(tool, *args, data=b"", reject=False):
    p = subprocess.run(["dotnet", tool, *args], input=data, capture_output=True, timeout=45)
    if p.returncode != int(reject) or bool(p.stderr) != reject or (reject and p.stdout):
        raise AssertionError((args, p.returncode, p.stderr, p.stdout[:120]))
    return p.stdout


def check(condition):
    if not condition:
        raise AssertionError("Unexpected record input or connection")


with TemporaryDirectory(prefix="give records ") as folder:
    root = Path(folder)
    app = root / "app.json"
    wire = root / "wire.json"
    raw = call(LIB, "compose", ROOT / "RecordInputChecks/Application.json")
    wire.write_bytes(raw)
    doc = json.loads(raw)
    check(doc["schema"] == "give.composition.v2")
    check(json.loads(call(RUN, "--run-entry", wire, "Api.Total", "-", data=b"1.345")) == "1.445")
    pins = {part[key] for part in doc["parts"] for key in ("inputModule", "outputModule") if key in part}
    check(len(pins) == 1 and len(pins.pop()) == 64)
    doc["schema"] = "give.composition.v1"
    wire.write_text(json.dumps(doc))
    call(RUN, "--inspect-entry", wire, "Api.Total", reject=True)

    for name, source in {
        "Shared": "record Price {int n;} Price Make(int n){return Price(n);}",
        "Produce": "Price main(int n){return Make(n);}",
        "Consume": "int main(Price item){return item.n;}",
    }.items():
        (root / (name + ".gv")).write_text(source)
        (root / (name + ".gv.json")).write_text(json.dumps(
            dict(schema="give.project.v3", source=name + ".gv")))

    def package(name):
        data = call(LIB, "pack", name, root / "Shared.gv")
        (root / (name + ".json")).write_bytes(data)
        return dict(module=name + ".json", moduleSha256=hashlib.sha256(data).hexdigest())

    one, two = package("One"), package("Two")

    def compose(provider, reject=False):
        parts = [dict(name="Unit.Make", source="Produce.gv", **one),
                 dict(name="Unit.Use", source="Consume.gv", **provider)]
        app.write_text(json.dumps(dict(schema="give.application.v1", parts=parts,
            entries=[dict(name="Api.Test", calls=["Unit.Make", "Unit.Use"])])))
        return call(LIB, "compose", app, reject=reject)

    complete = compose(one)
    wire.write_bytes(complete)
    check(json.loads(call(RUN, "--run-entry", wire, "Api.Test", "-", data=b"42")) == "42")
    compose(two, reject=True)
    compose(dict(one, moduleSha256="0"*64), reject=True)
    part = next(p for p in json.loads(complete)["parts"] if p["name"] == "Unit.Use")
    check(part["inputModule"] == one["moduleSha256"] and part["plan"]["schema"] == "give.scalar.v6")
    wire.write_text(json.dumps(part["plan"]))
    valid = b'{"type":"Price","fields":{"n":"42"}}'
    check(json.loads(call(RUN, wire, "-", data=valid)) == "42")
    for bad in [valid.replace(b"Price", b"Other"), valid.replace(b'"n"', b'"m"'),
                valid.replace(b'"42"', b'"42","n":"1"'), valid.replace(b'"42"', b'42'),
                valid.replace(b'"42"', b'null'), valid.replace(b'"42"', b'"2147483648"'),
                valid.replace(b'"42"', b'"42","extra":"1"')]:
        call(RUN, wire, "-", data=bad, reject=True)
    subprocess.run(["node", "-e", """
        require(process.argv[1]);
        const bytes = require("node:fs").readFileSync(process.argv[2]);
        for (const proof of [true, false]) {
            const run = GiveScalar.read(bytes, {proof});
            if (run({type: "Price", fields: {n: 42n}}) !== 42n) throw Error("Wrong projection");
        }
    """, ROOT / "PipelineJS/scalar.js", wire], check=True, timeout=30)
    # Use the deployed runner on the actual application, including module pins.
    wire.write_bytes(call(LIB, "compose", ROOT / "IncursaTypes/Application.json"))
    quote = b'{"type":"Quote","fields":{"amount":"1345","amountScale":"3","rate":"75009","rateScale":"6"}}'
    check(json.loads(call(RUN, "--run-entry", wire, "Api.Price", "-", data=quote)) ==
          {"type": "Charge", "fields": {"cents":"134", "tenThousandths":"750", "chargeCents":"10"}})
    query = {"start":0, "end":2, "otherStart":1, "otherEnd":1, "thirdStart":2, "thirdEnd":4, "tick":2}
    payload = json.dumps({"type":"Query", "fields":{k:str(v) for k, v in query.items()}}).encode()
    values = json.loads(call(RUN, "--run-entry", wire, "Api.Query", "-", data=payload))["fields"]
    check(values["contains"] is False and values["overlaps"] is True and values["endInclusive"] == "1")

    manifest = root / "Bool.gv.json"
    manifest.write_text(json.dumps({"schema":"give.project.v3", "source":"Bool.gv"}))
    for source, valid, malformed in [
        ("bool main(bool b){return !b;}", b"false", [b"False", b"0", b'"false"']),
        ("record Flag{bool b;} bool main(Flag f){return !f.b;}",
         b'{"type":"Flag","fields":{"b":false}}',
         [b'{"type":"Flag","fields":{"b":"false"}}', b'{"type":"Flag","fields":{"b":0}}'])
    ]:
        (root / "Bool.gv").write_text(source)
        wire.write_bytes(call(LIB, "project-plan", manifest))
        check(json.loads(wire.read_bytes())["schema"] == "give.scalar.v7")
        check(json.loads(call(RUN, wire, "-", data=valid)) is True)
        for bad in malformed:
            call(RUN, wire, "-", data=bad, reject=True)
    print("PASS emitted record projections on .NET and JS, composition pins and input rejection")

    # A separately packaged domain type retains both child validators on entry.
    periods = ROOT.parent / "examples/periods"
    packed = call(LIB, "pack", "Incursa.Time", periods / "Periods.gv", periods / "Instants.gv")
    mod = root / "time.json"
    mod.write_bytes(packed)
    digest = hashlib.sha256(packed).hexdigest()
    produce = call(LIB, "link", mod, digest, periods / "Window.gv")
    consume = call(LIB, "link", mod, digest, periods / "Length.gv")
    check(json.loads(produce)["schema"] == json.loads(consume)["schema"] == "give.scalar.v8")
    wire.write_bytes(produce)
    value = call(RUN, wire, "-", data=b"25")
    check(json.loads(value)["fields"]["end"] == {"type":"Instant", "fields":{"ticks":"125"}})
    wire.write_bytes(consume)
    check(json.loads(call(RUN, wire, "-", data=value)) == "100")
    for bad in [value.replace(b"Instant", b"Other"), value.replace(b'"25"', b'"-1"'),
                value.replace(b'"125"', b'"10"'), value.replace(b'"ticks"', b'"other"')]:
        call(RUN, wire, "-", data=bad, reject=True)
    (root / "make.json").write_bytes(produce)
    subprocess.run(["node", "-e", """
        require(process.argv[1]);
        const fs = require("node:fs"), assert = require("node:assert/strict");
        for (const proof of [true, false]) {
            const make = GiveScalar.read(fs.readFileSync(process.argv[2]), {proof});
            const use = GiveScalar.read(fs.readFileSync(process.argv[3]), {proof});
            const period = make(25n);
            assert.equal(use(period), 100n);
            period.fields.start.fields.ticks = -1n;
            assert.throws(() => use(period), e => e.code === 4n);
        }
    """, ROOT / "PipelineJS/scalar.js", root / "make.json", wire], check=True, timeout=30)
    print("PASS v8 nested record inputs, pinned domain types and JS validator parity")
