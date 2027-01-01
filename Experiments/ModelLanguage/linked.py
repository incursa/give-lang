# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check the opt-in linked model against real Give services and independent request oracles."""
import argparse
import hashlib
import json
from pathlib import Path
import sys
from tempfile import TemporaryDirectory

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(HERE.parent / "LanguageBreadth"))
import reminders
from reminders import GIVE, HOST, LIBRARY, PIN, TIME, require, run

TOOL = HERE / "Tool/bin/Release/net10.0/ModelTool.dll"


def convert(source, dest, *, profile="linked", reject=None):
    require(not dest.exists(), dest)
    run("dotnet", TOOL, profile, source, dest, reject=reject)
    require(dest.exists() == (reject is None), dest)
    return dest


def round_trip(folder, name, original, profile="linked"):
    def at(suffix):
        return folder / (name + suffix)
    def recode(path, suffix):
        return convert(path, at(suffix), profile=profile)
    source = at(".json")
    source.write_bytes(original)
    text = recode(source, ".gasm")
    compact = recode(text, ".gmb")
    restored = recode(compact, "-decoded.json")
    canonical = recode(source, "-direct.gmb")
    listed = recode(canonical, "-decoded.gasm")
    again = recode(listed, "-listed.json")
    require(original == restored.read_bytes() == again.read_bytes(), name + " package changed")
    require(text.read_bytes() == listed.read_bytes(), name + " unstable listing")
    require(compact.read_bytes() == canonical.read_bytes(), name + " unstable compact program")
    for older in ("numeric", "owned"):
        convert(source, at("-unsupported.gasm"), profile=older, reject=b"linked scalar library")
        convert(compact, at("-unsupported.json"), profile=older, reject=b"profile")
    if profile == "text":
        convert(source, at("-unsupported.gasm"), profile="linked", reject=b"text profile")
        convert(compact, at("-unsupported.json"), profile="linked", reject=b"profile")
    print(f"PASS {name} complete package, text and compact · {len(original)}, "
          f"{text.stat().st_size}, {compact.stat().st_size} bytes")
    return text, restored


def edit(text, before, after):
    require(text.count(before) == 1, ("Expected once", before))
    return text.replace(before, after)


def reject_edits(listing, pairs):
    text = listing.read_text(encoding="utf8")
    path = listing.with_name("invalid.gasm")
    for before, after in pairs:
        path.write_text(edit(text, before, after), encoding="utf8")
        convert(path, path.with_suffix(".json"), reject=b"line ")


def schedule(folder, module):
    app = folder / "delays.json"
    app.write_bytes(run("dotnet", LIBRARY, "compose", reminders.HERE / "Parts.json"))
    source = reminders.HERE / "Schedule.gv"
    compiler = ["dotnet", LIBRARY, "package"]
    libraries = ["--library", app, "--module", module, PIN]
    listing, restored = round_trip(folder, "schedule", run(*compiler, "--legacy-text", *libraries, source))
    late = folder / "Late.gv"
    late.write_text(edit(source.read_text(), '"scheduled"', 'FormatInt(1 / Narrow(acknowledgement))'))
    _, failed = round_trip(folder, "late", run(*compiler, "--legacy-text", *libraries, late))
    _, typed = round_trip(folder, "typed-schedule", run(*compiler, *libraries, source), "text")
    _, typed_failed = round_trip(folder, "typed-late", run(*compiler, *libraries, late), "text")
    require(json.loads(typed.read_bytes())["library"] == json.loads(app.read_bytes()), "changed parser in text profile")
    require(json.loads(restored.read_bytes())["library"] == json.loads(app.read_bytes()), "lost parser")
    app.unlink()
    cases = list(reminders.delays())
    reminders.check_requests(restored, cases)
    reminders.check_requests(failed, cases, late=True)
    reminders.check_requests(typed, cases)
    reminders.check_requests(typed_failed, cases, late=True)
    # A single assembly edit changes only the paste policy. No application
    # compiler or input source is needed to load and run the edited listing.
    paste = folder / "paste.gasm"
    paste.write_text(edit(listing.read_text(), "lines.distinct(%4)", "copy(%4)"))
    changed = convert(paste, folder / "paste.gmb")
    service = convert(changed, folder / "paste.json")
    request = b'{"id":"p","entry":"Calendar.Api.Schedule","args":["PT1S\\nPT1S"],"policy":"allow","header":"25"}\n'
    for args in ([], ["--checked"]):
        response = json.loads(run("dotnet", HOST, "--serve", service, "--calendar", *args, data=request))
        require(response == dict(id="p", value="error 4", calls=["Admit"], failure=None, publication=None), response)
    reject_edits(listing, [
        ("lines.distinct(%4)", "i32.format(%4)"),
        ("fold.bytes DurationStep", "fold.count DurationStep"),
        ("fold.bytes DurationStep", "fold.bytes UnknownStep"),
        ("type t3 = \"view\"", "type t3 = \"bytes\""),
        ("route Reminders.ReadDelay(Delay.Decode)", "route Reminders.ReadDelay(Delay.Missing)"),
        ("use Reminders.ReadDelay(%1) when (+%3)", "use Reminders.ReadDelay(%1) when (-%3)"),
        ("previous %2", "previous %3"),
        ("complete (%9)", "complete ()"),
    ])
    print("PASS edited paste policy and eight rejected changes to types, scope, steps, ordering and completion")


def booking(folder, module):
    parts = folder / "elapsed.json"
    parts.write_bytes(run("dotnet", LIBRARY, "compose", TIME / "DurationParts.json"))
    original = run("dotnet", LIBRARY, "package", "--library", parts, "--module", module, PIN,
                   TIME / "Calendar.gv", TIME / "Booking.gv", TIME / "TimedBooking.gv")
    listing, restored = round_trip(folder, "booking", original)
    pins = [p["outputModule"] for p in json.loads(parts.read_bytes())["parts"] if "outputModule" in p]
    require(len(pins) == 1, pins)
    require(json.loads(restored.read_bytes())["library"] == json.loads(parts.read_bytes()), "changed library")
    parts.unlink()
    module.unlink()
    reject_edits(listing, [
        ('output "' + pins[0] + '"', 'output "' + 'f'*64 + '"'),
        ("@" + pins[0], "@" + 'a'*64),
    ])
    samples = (TIME / "timed.jsonl").read_bytes()
    for mode in ([], ["--checked"]):
        results = run("dotnet", HOST, "--serve", restored, "--calendar", *mode, data=samples)
        rows = list(map(json.loads, results.splitlines()))
        require([r["id"] for r in rows] == [json.loads(s)["id"] for s in samples.splitlines()], rows)
        require([r["value"] for r in rows] == ["9999990", "10000", None, "-1", "0", "4", "1", "2026-04"], rows)
        require([r["failure"] for r in rows] == [None, None, "Contract"] + [None]*5, rows)
        require([r["calls"] for r in rows] == [["Admit","Publish"]]*2 + [["Admit"]]*2 + [[]]*4, rows)
        require([r["publication"] for r in rows] == [dict(sequence=1,value="9999990"),
                dict(sequence=2,value="10000")] + [None]*6, rows)
    print("PASS checked and guided booking publications, denials, typed outcomes, month and mismatched pin rejections")


def check(folder):
    module = folder / "time.json"
    module.write_bytes(run(GIVE, "pack", "Incursa.Time", TIME / "Instants.gv", TIME / "Periods.gv"))
    require(hashlib.sha256(module.read_bytes()).hexdigest() == PIN, "Changed Period module")
    run(GIVE, "model", "linked", HERE / "examples/Quota.gasm", folder / "quota.json")
    response = json.loads(run(GIVE, "serve", folder / "quota.json",
                              data=b'{"id":"q","entry":"Quota.Count","args":["1"]}\n'))
    require(response["value"] == "2147483647" and not response["calls"], response)
    schedule(folder, module)
    booking(folder, module)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--keep", type=Path, help="Write the independent artifacts to a fresh directory")
    options = parser.parse_args()
    if options.keep:
        options.keep.mkdir(parents=True)
        check(options.keep.resolve())
    else:
        tmp = ROOT / "tmp"
        tmp.mkdir(exist_ok=True)
        with TemporaryDirectory(prefix="give-linked.", dir=tmp) as work:
            check(Path(work))
