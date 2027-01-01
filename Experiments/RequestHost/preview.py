# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Run the same pinned module in the CLI and in a multi-entry, multi-worker service."""
import hashlib
import json
from pathlib import Path
import random
import select
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
GIVE = ROOT / "give"
SOURCES = ROOT / "examples/periods"
HOST = ROOT / "Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll"
MAX_TICK = 3155378975999999999


def require(valid, message):
    if not valid:
        raise RuntimeError(message)


def run(*args, data=b"", rejection=None):
    result = subprocess.run(args, cwd=ROOT, capture_output=True, input=data, timeout=120)
    if rejection:
        require(result.returncode != 0 and rejection in result.stderr and not result.stdout, result.stderr)
    else:
        require(result.returncode == 0, result.stderr)
    return result.stdout


def build(folder):
    module = folder / "time.json"
    library = ("Incursa.Time", SOURCES / "Periods.gv", SOURCES / "Instants.gv")
    require(b"PASS" in run(GIVE, "check", "--pack", *library), "library check")
    module.write_bytes(run(GIVE, "pack", *library))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    scalar, entries = folder / "cli.json", folder / "service.json"
    scalar.write_bytes(run(GIVE, "link", module, pin, SOURCES / "Intersection.gv"))
    units = SOURCES / "Calendar.gv", SOURCES / "Booking.gv"
    run(GIVE, "check", SOURCES / "Intersection.gv", rejection=b"GV4012")
    require(b"PASS" in run(GIVE, "check", "--link", module, pin, SOURCES / "Intersection.gv"), "link check")
    require(b"4 entries" in run(GIVE, "check", "--package", "--module", module, pin, *units), "package check")
    entries.write_bytes(run(GIVE, "package", "--module", module, pin, *units))
    run(GIVE, "package", "--module", module, "0" * 64, *units, rejection=b"pin")
    book = json.loads(run(GIVE, "inspect-route", entries, "Calendar.Api.Book"))
    require(book["version"] == "give.entries.v3", book)
    require("Incursa.Time.Period.SharedTicks" in book["dependencies"], book)
    steps = {s["name"].split(".")[-1]: s for s in book["steps"]}
    require(not steps["Header"]["possible"] and steps["Publish"]["guards"] and
            steps["Publish"]["previous"] == steps["Admit"]["slot"] and
            steps["Publish"]["slot"] in book["completion"] and
            steps["Publish"]["slot"] != book["result"], book)
    return scalar, entries


def orders():
    rng = random.Random(243934)
    cases = [(2, 12, 5, 14), (2, 2, 1, 3), (0, MAX_TICK, 0, MAX_TICK),
             (2, 5, 5, 7), (-1, 0, 2, 3), (2, MAX_TICK + 1, 2, 3)]
    for i in range(256):
        values = [rng.randrange(0, 8640000) for _ in range(4)]
        if i % 2 == 0:
            values[:2] = sorted(values[:2])
            values[2:] = sorted(values[2:])
        cases.append(tuple(values))
    return cases


def scenarios():
    expected = {}

    def add(route, args, value=None, failure=None, policy=None, calls=()):
        n = str(len(expected))
        payload = dict(id=n, entry="Calendar.Api." + route, args=list(map(str, args)))
        if policy:
            payload.update(policy=policy, header="not-a-number")
        if type(value) is int:
            value = str(value)
        expected[n] = (payload, value, failure, list(calls))

    for a, b, c, d in orders():
        valid = 0 <= a <= b <= MAX_TICK and 0 <= c <= d <= MAX_TICK
        overlap = max(0, min(b, d) - max(a, c)) if valid else None
        error = None if valid else "Contract"
        add("Overlap", [a, b, c, d], overlap, error)
        add("Book", [a, b, c, d], overlap, error, "allow", ("Admit", "Publish") if valid else ("Admit",))
        add("Book", [a, b, c, d], -1, policy="deny", calls=("Admit",))
        add("Book", [a, b, c, d], failure="Cancelled", policy="cancel", calls=("Admit",))
        good = 0 <= a <= b <= MAX_TICK
        add("Duration", [a, b], b-a if good else None, None if good else "Contract")
        good = good and 0 <= c <= MAX_TICK
        add("Contains", [a, b, c], a <= c < b if good else None, None if good else "Contract")
    add("Bad", [], failure="InvalidRequest")
    add("Duration", ["1\0", "2"], failure="InvalidRequest")
    add("Duration", ["1", 2**63], failure="InvalidRequest")
    add("Duration", [1], failure="InvalidRequest")
    return expected


def calendar_cases():
    durations = [("PT0S", "0", 0), ("pt0.001s", "10000", 0), ("PT-2M", "-1200000000", 0),
                 ("P1DT-24H", "0", 0), ("P1W2DT3H4M5.125S", "7886451250000", 0),
                 ("PT922337203685.477S", "9223372036854770000", 0),
                 ("P999999999W", None, 1), ("PT922337203685.478S", None, 1)]
    for raw in ("", "P", "PT", "P1M", "P1Y", "PT.SECONDS", "ø", "PT1H2H", "P1WT", "P2D3W",
                "PT1S2H", "PT.5S", "PT1.2345S", "PT1S\0", "P" + "0" * 127 + "D"):
        durations.append((raw, None, 4))
    rng = random.Random(3726)
    for _ in range(120):
        days, hours, minutes, seconds, millis = (rng.randrange(n) for n in (8, 24, 60, 60, 1000))
        ticks = ((((days * 24 + hours) * 60 + minutes) * 60 + seconds) * 1000 + millis) * 10000
        durations.append((f"P{days}DT{hours}H{minutes}M{seconds}.{millis:03}S", str(ticks), 0))
    months = [("24-2", "0024-02"), ("0001-1", "0001-01"), ("9999-12", "9999-12"),
              ("0000-02", None), ("2024-13", None), ("2024-0", None), ("123-4", None),
              ("12-١", None), ("2024-03-05", None)]
    return dict(durations=durations, months=months)


def timed_bookings(folder):
    composition = folder / "elapsed.json"
    composition.write_bytes(run(GIVE, "compose", SOURCES / "DurationParts.json"))
    module = folder / "time.json"
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    package = folder / "timed.json"
    units = (SOURCES / name for name in ("Calendar.gv", "Booking.gv", "TimedBooking.gv"))
    package.write_bytes(run(GIVE, "package", "--library", composition, "--module", module, pin, *units))
    samples = run(GIVE, "serve", package, "--calendar", data=(SOURCES / "timed.jsonl").read_bytes())
    require([json.loads(r)["value"] for r in samples.splitlines()] ==
            ["9999990", "10000", None, "-1", "0", "4", "1", "2026-04"], samples)
    cases = calendar_cases()
    print(run("node", ROOT / "Experiments/RequestHost/calendar.cjs", composition,
              data=json.dumps(cases).encode()).decode().strip())
    composition.unlink()  # A deployed package carries its own callable parts.
    requests, expected = [], {}

    def add(route, args, value, failure=None, policy=None):
        key = str(len(requests))
        req = dict(id=key, entry="Calendar.Api." + route, args=list(map(str, args)))
        calls = []
        if policy:
            req.update(policy=policy)
            calls = ["Admit", "Publish"] if policy == "allow" and not failure else ["Admit"]
        requests.append(json.dumps(req).encode())
        expected[key] = (value, failure, calls)

    for raw, ticks, code in cases["durations"]:
        add("Validate", [raw], str(code))
        failure = {0: None, 1: "Overflow", 4: "Contract"}[code]
        if ticks is not None and not 0 <= int(ticks) <= MAX_TICK:
            failure = "Contract"
        args = [0, raw, 0, MAX_TICK]
        add("BookFor", args, None if failure else ticks, failure, "allow")
        add("BookFor", args, "-1", policy="deny")
        add("BookFor", args, None, "Cancelled", "cancel")
    for raw, value in cases["months"]:
        add("BillingMonth", [raw], value, None if value else "Contract")
    add("BookFor", [6000, "PT922337203685.477S", 0, 10], None, "Overflow", "allow")
    add("BookFor", [MAX_TICK, "PT0.001S", 0, 10], None, "Contract", "allow")
    for mode in ([], ["--checked"]):
        result = run("dotnet", HOST, "--serve", package, "--calendar", "--workers", "4", *mode,
                     data=b"\n".join(requests))
        ids, commits = set(), set()
        for reply in map(json.loads, result.splitlines()):
            key = reply["id"]
            require(key in expected and key not in ids, reply)
            ids.add(key)
            value, failure, calls = expected[key]
            require((reply["value"], reply["failure"], reply["calls"]) == expected[key],
                    (requests[int(key)], expected[key], reply))
            receipt = reply["publication"]
            if "Publish" in calls:
                require(receipt["sequence"] not in commits and receipt["value"] == value, reply)
                commits.add(receipt["sequence"])
            else:
                require(receipt is None, reply)
        require(ids == expected.keys() and commits == set(range(1, len(commits) + 1)), mode)
        print(f"PASS {mode or ['proof']} calendar · {len(ids)} requests, {len(commits)} publications")


def exercise(folder):
    plan, package = build(folder)
    timed_bookings(folder)
    rows = orders()
    cli = run(GIVE, "batch", plan, data="\n".join(",".join(map(str, row)) for row in rows).encode())
    expected = scenarios()
    require(cli.decode().splitlines() == [f"0,{v}" if v is not None else "4,0" for p, v, _, _ in expected.values()
                                          if p["entry"].endswith("Overlap")], "CLI disagreement")
    run(GIVE, "serve", package, rejection=b"Missing or incompatible")
    run("dotnet", HOST, "--serve", package, "--workers", "65", rejection=b"workers")
    raw = (SOURCES / "requests.jsonl").read_bytes()
    sample = run(GIVE, "serve", package, "--calendar", data=raw)
    require([json.loads(r)["value"] for r in sample.splitlines()] == ["7", False, "10", "7", None, "-1", None], sample)
    malformed = [b"{", b'{"id":"x","id":"y","entry":"Calendar.Api.Book","args":[]}', b"\xff", b"",
                 b"x" * ((1 << 20) + 1), b'{"id":null,"entry":"Calendar.Api.Book","args":[]}']
    lines = malformed + [json.dumps(p).encode() for p, *_ in expected.values()]
    for workers, mode in [(1, []), (4, ["--checked"]), (8, [])]:
        result = run("dotnet", HOST, "--serve", package, "--calendar", "--workers", str(workers), *mode,
                     data=b"\r\n".join(lines))
        responses = list(map(json.loads, result.splitlines()))
        require(len(responses) == len(lines), (workers, len(responses)))
        ids, commits, rejected = set(), set(), 0
        for answer in responses:
            key = answer["id"]
            if key is None:
                rejected += 1
                require(answer["failure"] == "InvalidRequest" and not answer["calls"] and answer["publication"] is None,
                        answer)
                continue
            require(key not in ids and key in expected, key)
            ids.add(key)
            req, value, failure, calls = expected[key]
            require((answer["value"], answer["failure"], answer["calls"]) == (value, failure, calls),
                    (workers, req, value, failure, calls, answer))
            if "Publish" in calls:
                receipt = answer["publication"]
                require(receipt["value"] == value and receipt["sequence"] not in commits, receipt)
                commits.add(receipt["sequence"])
            else:
                require(answer["publication"] is None, answer)
        require(ids == set(expected) and commits == set(range(1, len(commits)+1)) and rejected == len(malformed),
                (len(ids), len(commits), rejected))
        print(f"PASS {workers} workers {mode or ['proof']} · {len(ids)} requests, {rejected} malformed, "
              f"{len(commits)} publications, zero unused reads")
    # The runner drains ordered obligations even when an independent result
    # faults. The host must discard a stage after that later failure.
    fault = folder / "Fault.gv"
    fault.write_text("""
        namespace Calendar.Api;
        ordered calendar bool Admit();
        ordered calendar long Publish(long value);
        public long Crash(long n){
            if (Admit()) { var ack = Publish(n); return 12 / n; } else { return -1; }
        }
        public long Unguarded(long n){ return Publish(n); }
        public int Increment(int n){ return n + 1; }
        public text Name(text s){return s;}
        public bytes Echo(bytes b){return b;}
        public lines Lines(lines input){return input;}
    """)
    specimen = folder / "faults.json"
    specimen.write_bytes(run(GIVE, "package", fault))
    control = [("Crash", "0"), ("Unguarded", "0"), ("Crash", "3"), ("Increment", "2147483647"),
               ("Name", "π"), ("Echo", "AAE="), ("Lines", ["a", "b"])]
    messages = [dict(id=str(i), entry="Calendar.Api." + key, args=[arg], policy="allow")
                for i, (key, arg) in enumerate(control)]
    sample = run("dotnet", HOST, "--serve", specimen, "--calendar",
                 data=b"\n".join(json.dumps(row).encode() for row in messages))
    responses = list(map(json.loads, sample.splitlines()))
    require([r["failure"] for r in responses] ==
            ["DivisionByZero", "InvalidValue", None, "Overflow", None, None, None], responses)
    require(responses[0]["calls"] == ["Admit", "Publish"] and not responses[0]["publication"] and
            responses[2]["publication"] == {"sequence": 1, "value": "3"}, responses)
    require([row["value"] for row in responses[2:]] == ["4", None, "π", "AAE=", ["a", "b"]], responses)
    # Require an observed result while stdin remains live. No EOF-driven batch shortcut.
    with subprocess.Popen(["dotnet", HOST, "--serve", package, "--calendar", "--workers", "2"],
                          stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0) as service:
        try:
            for line in raw.splitlines()[:4]:
                service.stdin.write(line + b"\n")
                require(select.select([service.stdout], [], [], 10)[0], "service waited for EOF")
                require(json.loads(service.stdout.readline())["id"] == json.loads(line)["id"], "live request correlation")
        finally:
            service.stdin.close()
            if service.poll() is None:
                try:
                    service.wait(timeout=10)
                except subprocess.TimeoutExpired:
                    service.kill()
        require(service.returncode == 0, "unclean shutdown")
    print("PASS shared pinned library, CLI agreement, live request/response, failure recovery and ordered completion")


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="Give requests ") as work:
        exercise(Path(work))
