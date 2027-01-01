# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise reviewed relinking before the request host consumes any input."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory, TemporaryFile

ROOT = Path(__file__).resolve().parents[2]
GIVE = [ROOT / "give"]
LIB = ["dotnet", ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"]
HOST = ["dotnet", ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll", "--serve"]
APP = ROOT / "examples/reminders"
PERIODS = ROOT / "examples/periods"
PIN = "704b19c4f8ab23ae25c839fa4b5ca59ca8a8345679780215f5be07182d340548"


def encode(value):
    return json.dumps(value, separators=(",", ":")).encode()


def invoke(tool, *args, data=b"", reject=False):
    # A seekable stdin distinguishes early rejection from reading and
    # silently dropping a request. The child shares the open file offset.
    with TemporaryFile(dir=work, buffering=0) as stream:
        stream.write(data)
        stream.seek(0)
        p = subprocess.run([*tool, *args], cwd=work, stdin=stream, capture_output=True, timeout=120)
        if reject:
            if p.returncode != 1 or p.stdout or not p.stderr.strip() or stream.tell():
                raise AssertionError((args, p.returncode, p.stdout[:160], p.stderr[:320], stream.tell()))
            if isinstance(reject, str) and reject.encode() not in p.stderr:
                raise AssertionError((args, reject, p.stderr[:320]))
        elif p.returncode or p.stderr:
            raise AssertionError((args, p.returncode, p.stderr[:320]))
        return p.stdout


def save(name, data):
    (work / name).write_bytes(data)
    return name


def ceiling(*files):
    return [arg for file in files for arg in ("--ceiling", file)]


def contract(package, entry, *prior, tool=LIB):
    return invoke(tool, "inspect-effects", package, entry, *ceiling(*prior), "--contract")


def replies(*args, data, tool=HOST):
    return [json.loads(line) for line in invoke(tool, *args, data=data).splitlines()]


def reply(key, value, calls=(), receipt=None, failure=None):
    return dict(id=key, value=value, failure=failure, calls=list(calls), publication=receipt)


with TemporaryDirectory(prefix="give-relink-") as folder:
    work = Path(folder)
    # Public launcher first. Use the same compiled endpoints for repeated controls.
    delays = save("delays.json", invoke(GIVE, "compose", APP / "Parts.json"))
    module = save("time.json", invoke(LIB, "pack", "Incursa.Time", PERIODS / "Instants.gv", PERIODS / "Periods.gv"))
    assert sha256((work / module).read_bytes()).hexdigest() == PIN
    service = save("service.json", invoke(LIB, "package", "--library", delays, "--module", module, PIN,
                                          APP / "Schedule.gv"))
    preview, schedule = "Calendar.Api.Preview", "Calendar.Api.Schedule"
    clean = save("preview.json", contract(service, preview))
    bare = contract(service, schedule, tool=GIVE)
    reviewed = save("schedule.json", bare)
    report = invoke(LIB, "inspect-effects", service, schedule)
    doc = json.loads(report)
    assert json.loads(bare)["schema"] == "give.effects.v1"
    assert bare == encode(doc["contract"]) == contract(service, schedule, reviewed, tool=GIVE)
    assert sha256(bare).hexdigest().upper() == doc["contractSha256"]
    operations = doc["contract"]["operations"]
    assert [op["name"].split(".")[-1] for op in operations] == ["Admit", "Header", "Publish"]
    reordered = dict(reversed(doc["contract"].items()))
    reordered["operations"] = operations[::-1]
    other = save("reordered.json", json.dumps(reordered, indent=2).encode())

    requests = (APP / "requests.jsonl").read_bytes()
    expected = replies("serve", service, "--calendar", data=requests, tool=GIVE)
    assert len(expected) == 11
    assert expected[0] == reply("check", "ready")
    assert expected[3] == reply("later", "scheduled", ["Admit", "Header", "Publish"],
                                {"sequence": 2, "value": "10000025"})
    assert expected[-2:] == [reply("no", "denied", ["Admit"]),
                             reply("cancelled", None, ["Admit"], failure="Cancelled")]
    assert replies("serve", service, "--calendar", *ceiling(other, clean), "--checked",
                   data=requests, tool=GIVE) == expected
    assert replies(service, *ceiling(clean), "--calendar", *ceiling(reviewed), data=requests) == expected
    invoke(GIVE, "serve", service, "--calendar", *ceiling(clean), data=requests, reject=True)
    invoke(HOST, service, "--calendar", *ceiling(reviewed, other), data=requests, reject="distinct")
    invoke(HOST, service, *ceiling(clean, reviewed), data=requests, reject="host.Calendar.Api.Admit")
    envelope = save("report.json", report)
    stale = save("old.json", encode(dict(doc["contract"], schema="give.effects.v0")))
    extra = save("extra.json", encode(dict(doc["contract"], export="Calendar.Api.Other")))
    for files in [(clean, clean), (reviewed, other, clean), (reviewed, clean, extra),
                  (clean, extra), (clean, envelope), (clean, stale)]:
        invoke(HOST, service, "--calendar", *ceiling(*files), data=requests, reject=True)

    # Cross the former combined file budget, then corrupt the final byte.
    padded = [save("wide-" + f, (work / f).read_bytes().ljust(8 << 20)) for f in (clean, reviewed)]
    assert replies(service, "--calendar", *ceiling(*padded), data=requests) == expected
    with (work / padded[1]).open("ab") as stream:
        stream.write(b" ")
    assert replies(service, "--calendar", *ceiling(*padded), data=requests) == expected
    with (work / padded[1]).open("ab") as stream:
        stream.write(b"!")
    invoke(HOST, service, "--calendar", *ceiling(*padded), data=requests, reject=True)

    # A real private edit makes a previously ignored callback argument live.
    source = b"""namespace Calendar.Api;
ordered calendar bool Admit();
read long Header();
private long Choose(long original, long extra) { return original; }
public long Check(long n) {
    if (Admit()) { return Choose(n, Header()); }
    return n;
}
"""

    def build(name, src):
        return save(name + ".json", invoke(LIB, "package", save(name + ".gv", src)))

    dormant = build("Dormant", source)
    active = build("Active", source.replace(b"return original;", b"return original+extra;"))
    narrower = build("Narrow", source.replace(b"Choose(n, Header())", b"n"))
    check = "Calendar.Api.Check"
    cold = save("cold.json", contract(dormant, check))
    hot = save("hot.json", contract(active, check))
    assert json.loads((work / cold).read_bytes())["operations"][-1]["possible"] is False
    assert contract(narrower, check, cold) == contract(narrower, check)
    payload = encode(dict(id="test", entry=check, args=["4"], policy="allow", header="6")) + b"\n"
    for flags in ([], ["--checked"]):
        for package, review, answer, calls in [
            (active, hot, "10", ["Admit", "Header"]), (dormant, hot, "4", ["Admit"]),
            (dormant, cold, "4", ["Admit"]), (narrower, cold, "4", ["Admit"])]:
            assert replies(package, "--calendar", *flags, *ceiling(review), data=payload) == [
                reply("test", answer, calls)]
        invoke(HOST, active, "--calendar", *flags, *ceiling(cold), data=payload, reject="Previously dormant")
    invoke(LIB, "inspect-effects", active, check, *ceiling(cold), "--contract", reject="Previously dormant")
    # Review must finish before provider checks. An approved name cannot
    # supply an absent binding or change the provider's receiver.
    invoke(HOST, active, *ceiling(cold), data=payload, reject="Previously dormant")
    foreign = build("Foreign", source.replace(b"ordered calendar", b"ordered other"))
    approval = save("foreign-review.json", contract(foreign, check))
    invoke(HOST, foreign, "--calendar", *ceiling(approval), data=payload, reject="host.Calendar.Api.Admit")

    pure = build("Pure", b"namespace Pure; public int main(int n){return n+1;}")
    route = "Pure.main"
    review = save("pure-review.json", contract(pure, route))
    frame = encode(dict(id="pure", entry=route, args=["4"])) + b"\n"
    invoke(HOST, pure, "--ceiling", data=frame, reject="--ceiling")
    assert replies(pure, *ceiling(review), data=frame) == [reply("pure", "5")]
    for change in (dict(inputs=["long"]), dict(output="long")):
        bad = save("bad.json", encode(dict(json.loads((work / review).read_bytes()), **change)))
        invoke(HOST, pure, *ceiling(bad), data=frame, reject="signature")
    save("Pure.gv.json", encode(dict(schema="give.project.v3", source="Pure.gv")))
    plan = save("plan.json", invoke(LIB, "project-plan", "Pure.gv"))
    catalog = save("catalog.json", invoke(LIB, "package", "--catalog", "Pure.gv"))
    for file, options in [(catalog, ["--catalog"]), (plan, ["--scalar", route])]:
        assert replies(file, *options, data=frame) == [reply("pure", "5")]
        invoke(HOST, file, *options, *ceiling(review), data=frame, reject="--ceiling")
    print("PASS reviewed service startup, relinks, exact coverage, policies, pure and calendar routes")
