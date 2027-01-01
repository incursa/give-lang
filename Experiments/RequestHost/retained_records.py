# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Full records are an explicit publication boundary on an otherwise lazy graph."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
from random import Random
from subprocess import run as process
from tempfile import TemporaryDirectory

from preview import ROOT, HOST, SOURCES, MAX_TICK, require, run
from records import LIB, frame, record

TOOL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
IDS = ROOT / "examples/fastid"
SOURCES_ID = [IDS / f"{part}.gv" for part in ("Codec", "Parse", "Generation")]
PARSE, DECODE = "Incursa.Ids.TryParse", "Incursa.Ids.TryDecode"
SELECT = ["--record-entry", PARSE, "--record-entry", DECODE]


def package(*args, reject=None):
    return run("dotnet", LIB, "package", *args, rejection=reject)


def project(folder, name, text):
    path = folder / (name + ".gv")
    path.write_text(text)
    return path


def rejected(*args, data=b""):
    p = process(args, capture_output=True, input=data, timeout=45, cwd=ROOT)
    require(p.returncode == 1 and not p.stdout and p.stderr and b"Unhandled exception" not in p.stderr,
            (args, p.returncode, p.stdout[:100], p.stderr[:300]))


def models(folder, name, data):
    source, text, compact, result = [folder / (name + ext) for ext in (".json", ".gasm", ".gmb", ".round.json")]
    source.write_bytes(data)
    require(json.loads(data)["schema"] == "give.entries.v9", name)
    for a, b in [(source, text), (text, compact), (compact, result)]:
        run("dotnet", TOOL, "records", a, b)
    require(data == result.read_bytes(), name)
    require(text.read_text().startswith("give.model.0 checked.records.1\n") and
            compact.read_bytes()[:5] == b"GML\0\x09", name)
    return source, text, compact, result


def exercise(path, observations, *args):
    cases = list(observations)
    payload = b"\n".join(frame(i, *values, entry=entry) for i, (entry, values, _, _) in enumerate(cases))
    for mode in [("--checked",), ("--proof-slots", "0"), ()]:
        out = run("dotnet", HOST, "--serve", path, "--workers", "4", *args, *mode, data=payload)
        outstanding = {str(i): case for i, case in enumerate(cases)}
        for line in out.splitlines():
            answer = json.loads(line)
            entry, values, value, failure = outstanding.pop(answer["id"])
            require(answer.get("value") == value and answer["failure"] == failure and
                    answer["calls"] == [] and answer["publication"] is None, (mode, entry, values, answer, value))
        require(not outstanding, list(outstanding)[:8])


def independent(folder):
    # A hand-authored binary. One two-field product, no scalar library, one
    # public definition, a constant, checked addition and a local constructor.
    binary = (b"GML\0\x09\x01\x06Reader\x04Pair\x02\x05first\0\x06second\0"
              b"\0\0\0\0\x01\x0bReader.Next\x01\x01\0\x06\x03"
              b"\0\0\x02\x05\0\x02\x01\x02\x3c\x06\x02\x01\x03\x04\0")
    artifact = folder / "independent.gmb"
    artifact.write_bytes(binary)
    expected = ROOT / "Experiments/ModelLanguage/examples/Result.gasm"
    listing, result = folder / "independent.gasm", folder / "independent.json"
    run("dotnet", TOOL, "records", artifact, listing)
    require(listing.read_bytes() == expected.read_bytes(), "independent listing")
    run("dotnet", TOOL, "records", expected, result)
    exercise(result, [("Reader.Next", ["41"], record("Pair", first="41", second="42"), None),
                      ("Reader.Next", [str(2**31-1)], None, "Overflow")])
    source = project(folder, "Pair", """namespace Reader; public record Pair { int first; int second; }
        public Pair Next(int n) { return Pair(n, n + 1); }""")
    require(result.read_bytes() == package("--record-entry", "Reader.Next", source), "source disagreement")
    bad = folder / "wrong.gasm"
    bad.write_bytes(expected.read_bytes().replace(b" -> Reader.Pair", b" -> i32"))
    rejected("dotnet", TOOL, "records", bad, folder / "wrong.json")
    print("PASS independent compact bytes, editable listing, source and checked overflow")


def fastid(folder):
    data = package(*SELECT, *SOURCES_ID)
    require(data == package("--record-entry", DECODE, "--record-entry", PARSE, *reversed(SOURCES_ID)), "order")
    original = json.loads(package(*SOURCES_ID))
    require(PARSE not in original["exports"] and DECODE not in original["exports"] and
            original["schema"] != "give.entries.v9" and "recordResults" not in original, "implicit record grant")
    document = json.loads(data)
    require(document["exports"] == [DECODE, PARSE], "implicit scalar grant")
    contract = "record.ParsedId.ok.bool.value.long.encoded.text@unit.Incursa.Ids"
    require(document["recordResults"] ==
            [dict(name=n, inputs=["text"], output=contract) for n in (DECODE, PARSE)], "signature")
    direct, text, compact, restored = models(folder, "ids", data)
    summary = json.loads(run("dotnet", LIB, "inspect-route", direct, PARSE))
    require(summary["recordResult"] == document["recordResults"][1] and summary["output"] == contract, summary)
    package("--entry", PARSE, *SOURCES_ID, reject=b"--record-entry")
    package("--catalog", *SELECT, *SOURCES_ID, reject=b"Catalog")
    package("--record-entry", PARSE, *SELECT, *SOURCES_ID, reject=b"distinct")
    package("--record-entry", "Incursa.Ids.Encode", *SOURCES_ID, reject=b"record result")
    package("--record-entry", "Incursa.Ids.ReadDecimal", *SOURCES_ID, reject=b"inaccessible")

    def parsed(n, code, ok=True):
        return record("ParsedId", ok=ok, value=str(n), encoded=code)

    # Independent 8-by-8 transpose. No Give implementation or C# source required.
    def encode(value):
        raw = sum(((value >> i) & 1) << ((i % 8) * 8 + i // 8) for i in range(64))
        result = ""
        while raw or not result:
            result = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"[raw % 32] + result
            raw >>= 5
        return result

    rng = Random(832)
    cases = [
        (PARSE, ["80"], parsed(80, "8004000000"), None),
        (DECODE, ["80"], parsed(2, "80"), None),
        (PARSE, ["a\n"], parsed(16777472, "A\n"), None),
        (PARSE, ["_"], parsed(0, "0", False), None),
        (PARSE, [None], None, "InvalidRequest"),
        ("Incursa.Ids.Encode", ["1"], None, "InvalidRequest")
    ]
    for n in [0, 1, 2, -1, -(2**63), 2**63-1] + [rng.randrange(-(2**63), 2**63) for _ in range(128)]:
        code = encode(n)
        cases += [(PARSE, [str(n)], parsed(n, code), None), (DECODE, [code.lower()], parsed(n, code), None)]
    exercise(restored, cases)
    module = folder / "ids.module.json"
    units = []
    for part in SOURCES_ID:
        unit = project(folder, part.stem, part.read_text())
        Path(str(unit) + ".json").write_text(json.dumps(dict(schema="give.project.v3", source=unit.name)))
        units.append(unit)
    module.write_bytes(run("dotnet", LIB, "pack", "Incursa.Ids", *units))
    pin = sha256(module.read_bytes()).hexdigest()
    # The sealed module itself grants no host route, even with a valid pin.
    client = project(folder, "Client", """
        namespace Receiver; import Incursa.Ids;
        public record Outcome { string spelling; bool parsed; long number; }
        public Outcome Read(string input) {
            var result = TryParse(input);
            return Outcome(result.encoded, result.ok, result.value);
        }
    """)
    args = ["--module", module, pin, client]
    package(*SELECT, *args, reject=b"inaccessible")
    package("--record-entry", "Receiver.Read", "--module", module, "0"*64, client, reject=b"pin")
    client_data = package("--record-entry", "Receiver.Read", *args)
    pinned = models(folder, "receiver", client_data)[-1]
    exercise(pinned, [("Receiver.Read", ["80"], record("Outcome", spelling="8004000000", parsed=True, number="80"), None),
                      (PARSE, ["80"], None, "InvalidRequest")])
    foreign = project(folder, "Foreign", """namespace Receiver; import Incursa.Ids;
        public ParsedId Read(string input){return TryParse(input);}""")
    package("--record-entry", "Receiver.Read", *args[:-1], foreign, reject=b"GV4011")

    for item in (direct, text, compact):
        rejected("dotnet", TOOL, "blocks", item, folder / "bad.json")
    # Try real relabeling as opposed to only requesting the wrong reader.
    for ext, body in [("gasm", text.read_bytes().replace(b"checked.records.1", b"checked.blocks.1")),
                      ("gmb", b"GML\0\x08" + compact.read_bytes()[5:])]:
        bad = folder / ("old." + ext)
        bad.write_bytes(body)
        rejected("dotnet", TOOL, "blocks", bad, folder / "bad.json")
    require(not (folder / "bad.json").exists(), "partial conversion")
    corruptions = [
        lambda doc: doc.update(schema="give.entries.v8"),
        lambda doc: doc.update(schema="give.entries.v99"),
        lambda doc: doc.pop("recordResults"),
        lambda doc: doc.update(recordResults=[]),
        lambda doc: doc.update(recordResults=None),
        lambda doc: doc["recordResults"].pop(),
        lambda doc: doc["recordResults"].__setitem__(0, None),
        lambda doc: doc["recordResults"].__setitem__(0, doc["recordResults"][1]),
        lambda doc: doc["recordResults"][0].update(inputs=["long"]),
        lambda doc: doc["recordResults"][0].update(output=contract.replace(".long", ".int")),
        lambda doc: doc["recordResults"][0].update(output=contract.replace(".ok", ".done")),
        lambda doc: doc["recordResults"][0].update(output=contract.replace(".Ids", ".Spoof")),
        lambda doc: doc["recordResults"][0].update(name="Incursa.Ids.ReadDecimal"),
        lambda doc: doc["recordResults"][0].update(extra=True),
    ]
    bad = folder / "tampered.json"
    for mutate in corruptions:
        changed = deepcopy(document)
        mutate(changed)
        bad.write_text(json.dumps(changed))
        rejected("dotnet", HOST, "--serve", bad, data=frame(0, "0", entry=PARSE))
    bad.write_bytes(data.replace(b"@unit.Incursa.Ids", b"@unit.Other.Group"))
    rejected("dotnet", HOST, "--serve", bad)
    bad.write_bytes(data.replace(b'"give.entries.v9"', b'"give.entries.v8"').split(b',"recordResults":')[0]+b'}')
    rejected("dotnet", HOST, "--serve", bad)
    print("PASS FastId record routes, 274 observations per execution mode, pins, model profiles and stale signatures")


def demand(folder):
    source = project(folder, "Local", """
        namespace Local;
        public record Part { int first; int second; requires Positive; }
        public record Reply { Part p; long id; }
        private bool Positive(int first, int second) { return first >= 0; }
        public Reply Whole(int n, int divisor) { return Reply(Part(n, 8 / divisor), Widen(n)); }
        public int Only(int n, int divisor) { return Whole(n, divisor).p.first; }
        public int Inspect(Reply item) { return item.p.first; }
    """)
    ordinary = package(source)
    require(json.loads(ordinary)["exports"] == ["Local.Only"], "old defaults")
    package("--record-entry", "Local.Inspect", source, reject=b"scalar arguments")
    package("--entry", "Local.Inspect", source, reject=b"callable")
    data = package("--entry", "Local.Only", "--record-entry", "Local.Whole", source)
    path = models(folder, "local", data)[-1]
    exercise(path, [
        ("Local.Whole", ["2", "0"], None, "DivisionByZero"),
        ("Local.Only", ["2", "0"], "2", None),
        ("Local.Whole", ["-1", "0"], None, "Contract"),
        ("Local.Only", ["-1", "0"], None, "Contract"),
        ("Local.Whole", ["2", "4"], record("Reply", p=record("Part", first="2", second="2"), id="2"), None)
    ])
    data = package("--record-entry", "Incursa.Time.FromTicks", SOURCES / "Periods.gv", SOURCES / "Instants.gv")
    times = models(folder, "times", data)[-1]
    exercise(times, [
        ("Incursa.Time.FromTicks", ["2", "1"], None, "Contract"),
        ("Incursa.Time.FromTicks", ["0", str(MAX_TICK+1)], None, "Contract"),
        ("Incursa.Time.FromTicks", ["2", "4"], record("Period", start=record("Instant", ticks="2"),
                                                    end=record("Instant", ticks="4")), None)
    ])
    for private in ["internal", "private"]:
        hidden = project(folder, "Hidden", f"namespace Local; {private} record Part {{ int n; }} "
                         "public record Box { Part item; } public Box Read(int n) { return Box(Part(n)); }")
        package("--record-entry", "Local.Read", hidden, reject=b"GV4011")
    hidden = project(folder, "Hidden", "namespace Local; public record Box{view item;} "
                     "public Box Read(bytes b){return Box(b[0..]);}")
    package("--record-entry", "Local.Read", hidden, reject=b"GV4004")
    print("PASS public and nested validation, private and borrowed rejections, lazy projections and complete result demand")


def staged(folder):
    source = project(folder, "Booking", """
        namespace Calendar.Api;
        ordered calendar bool Admit();
        ordered calendar long Publish(long ticks);
        public record Booking { string note; long total; }
        public Booking Save(long n, string note) {
            if (Admit()) {
                var ack = Publish(n);
                return Booking(note, Widen(60) / n);
            } else { return Booking("denied", -1); }
        }
    """)
    name = "Calendar.Api.Save"
    data = package("--record-entry", name, source)
    path = models(folder, "booking", data)[-1]
    rows = [("deny", "0", ""), ("allow", "2", "ok"), ("allow", "0", "ok"),
            ("cancel", "3", ""), ("allow", "2", "x" * 200), ("allow", "5", "ok")]
    payload = b"\n".join(json.dumps(dict(id=str(i), entry=name, policy=policy, args=[n, text])).encode()
                         for i, (policy, n, text) in enumerate(rows))
    rejected("dotnet", HOST, "--serve", path, data=payload)
    for mode in [[], ["--checked"]]:
        out = run("dotnet", HOST, "--serve", path, "--calendar", "--result-bytes", "100", *mode, data=payload)
        answers = [json.loads(line) for line in out.splitlines()]
        require([a["failure"] for a in answers] == [None, None, "DivisionByZero", "Cancelled", "ResultLimit", None], answers)
        require([a["publication"] for a in answers] ==
                [None, dict(sequence=1, value="2"), None, None, None, dict(sequence=2, value="5")], answers)
        require(all(a["value"] is None for a in answers if a["failure"]), answers)
        require(answers[0]["value"] == record("Booking", note="denied", total="-1") and
                answers[5]["value"] == record("Booking", note="ok", total="12"), answers)
        require([r["calls"] for r in answers] ==
                [["Admit"] if i in [0,3] else ["Admit","Publish"] for i in range(len(rows))], answers)
    print("PASS cancellation, failed field and result size rejection discard staged values before commit")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give public records ") as tmp:
        independent(Path(tmp))
        fastid(Path(tmp))
        demand(Path(tmp))
        staged(Path(tmp))
