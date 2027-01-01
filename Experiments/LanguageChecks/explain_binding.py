# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the checkout's explain-binding command against built Release tools."""
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
FARES = ROOT / "examples/fares"
TRIP, TARIFF, TRIPS = (FARES / name for name in ("Trip.gv", "Tariff.gv", "trips.json"))


def check(value, detail):
    if not value:
        raise AssertionError(detail)


def cli(*args, reject=False):
    p = subprocess.run(["dotnet", LIB, *args], capture_output=True, timeout=25, stdin=subprocess.DEVNULL)
    if reject:
        check(p.returncode == 1 and not p.stdout and p.stderr, (args, p))
        return p.stderr.decode()
    check(p.returncode == 0 and not p.stderr, (args, p.stderr.decode()))
    return p.stdout


def sha(data):
    return hashlib.sha256(data).hexdigest()


def write(path, data):
    path.write_text(json.dumps(data), encoding="utf-8")
    return path


def program(path, text):
    path.write_bytes(text.encode())
    write(Path(str(path) + ".json"), {"schema": "give.project.v3", "source": path.name})
    return path


def explain(*args, run=True):
    flags = ["--run"] if run else []
    value = json.loads(cli("explain-binding", "--json", *flags, *args))
    check(value["schema"] == "give.binding.v1" and value["mode"] == ("run" if run else "inspect"), value)
    for pred, total in zip(value["predictions"], value["totals"], strict=True):
        slot = pred["slot"]
        check(total["slot"] == slot, total)
        decisions = [next(w for w in c["work"] if w["slot"] == slot) for c in value["observations"]]
        actions = [w["action"] for w in decisions]
        check(total["executions"] == sum(a in ("first", "recomputed") for a in actions) and
              total["reuses"] == actions.count("reused") and total["skipped"] == actions.count("skipped"), total)
    return value


def operation(report, name):
    rows = [p for p in report["predictions"] if p["operation"] == name]
    check(len(rows) == 1, rows)
    return rows[0]


def history(report, name):
    slot = operation(report, name)["slot"]
    return [next(r for r in c["work"] if r["slot"] == slot) for c in report["observations"]]


def outcomes(report):
    return [c["failure"] or c["result"] for c in report["observations"]]


def span(text, part, doc):
    prefix = text[:text.index(part)]
    units = lambda s: len(s.encode("utf-16-le")) // 2
    line, column = prefix.count("\n") + 1, units(prefix.split("\n")[-1]) + 1
    return dict(document=doc, start=units(prefix), length=units(part), line=line, column=column,
                endLine=line, endColumn=column + units(part))


def fares(tmp):
    image = cli("pack", "Transit", TARIFF)
    module = tmp / "transit.json"
    module.write_bytes(image)
    pin = sha(image)
    plan = cli("link", module, pin, TRIP)
    linked = ["--module", module, pin, TRIP]
    source = ["--source", TARIFF, TRIP]
    draft = explain(*source, TRIPS, run=False)
    check(not draft["observations"] and draft["callCount"] == 3, draft)
    div = operation(draft, "Div")
    check(div["eligible"] and div["valueFields"] == ["cost", "rides"] and
          div["requiredFields"] == ["cost", "rides", "eligible"], div)
    check(operation(draft, "Mul")["varying"] == ["quantity"], draft)
    check(div["guards"] == [operation(draft, "Flag")["slot"]] and not div["after"] and
          div["slot"] == operation(draft, "Mul")["inputs"][0], draft)
    check(div["origins"] == [span(TRIP.read_text(), "Fare(trip.cost, trip.rides, trip.quantity)", 0),
                             span(TARIFF.read_text(), "cost / rides", 1)], div)
    a, b = explain(*source, TRIPS), explain(*linked, TRIPS)
    for key in ("observations", "totals", "planSha256", "sources", "predictions"):
        check(a[key] == b[key], key)
    check(a["predictions"] == draft["predictions"] and a["planSha256"] == sha(plan) and
          b["moduleSha256"] == pin and b["librarySha256"] is None and a["moduleSha256"] is None, a)
    check(outcomes(a) == ["0", "20", "40"], a)
    check([r["action"] for r in history(a, "Div")] == ["skipped", "first", "reused"], a)
    check([r["action"] for r in history(a, "Mul")] == ["skipped", "first", "recomputed"], a)
    check(history(a, "Div")[0]["guard"] == operation(a, "Flag")["slot"], a)
    check(history(a, "Div")[1]["settlement"] < history(a, "Mul")[1]["settlement"], a)
    trip = json.loads(TRIPS.read_bytes())
    f = tmp / "cases.json"
    trip["fixed"]["rides"] = "2"
    check(outcomes(explain(*source, write(f, trip))) == ["0", "30", "60"], "rebind")
    trip["fixed"]["rides"] = "0"
    zero = explain(*linked, write(f, trip))
    check(outcomes(zero) == ["0", "DivisionByZero", "DivisionByZero"] and
          history(zero, "Div")[-1]["reason"] == "prior failure" and
          history(zero, "Mul")[-1]["reason"] == "prerequisite failed" and
          history(zero, "Mul")[-1]["action"] == "skipped", zero)
    del trip["fixed"]["rides"]
    for row in trip["calls"]:
        row["rides"] = "3"
    varying = explain(*source, write(f, trip))
    check(outcomes(varying) == outcomes(b) and history(varying, "Div")[-1]["action"] == "recomputed", varying)
    # Same library expression reached through two distinct lexical calls.
    other = program(tmp / "Other.gv", """namespace Outside;
import Transit;
public record Cart { int a; int b; int count; }
public int main(Cart c) {
    var first = Fare(c.a, c.b, c.count);
    var second = Fare(c.a, c.b, c.count + 1);
    return first + second;
}
""")
    write(f, {"fixed": {"a": "30", "b": "3"}, "calls": [{"count": "2"}] * 2})
    pair = explain("--module", module, pin, other, f)
    first, second = [p for p in pair["predictions"] if p["operation"] == "Div"]
    check(outcomes(pair) == ["50", "50"] and first["slot"] != second["slot"] and
          first["origins"][0] != second["origins"][0] and first["origins"][1] == second["origins"][1], pair)
    for op in (first, second):
        check(next(t for t in pair["totals"] if t["slot"] == op["slot"]) ==
              {"slot": op["slot"], "executions": 1, "reuses": 1, "skipped": 0}, pair)
    text = cli("explain-binding", "--source", TARIFF, other, f).decode()
    check("c.count + 1" in text and "No calls executed" in text, text)
    cli("explain-binding", "--run", "--module", module, "0" * 64, TRIP, TRIPS, reject=True)
    # Existing int-to-int runtime trace must still refuse record input.
    cli("linked-trace", module, pin, TRIP, TRIPS, reject=True)
    print("PASS inspection, source/pin, outcome, counts, failure propagation, rebinding, runtime profile")


def independent(tmp):
    cases = tmp / "requests.json"
    caller = program(tmp / "Measure.gv", """namespace Measure;
public record Job { long width; long height; long extra; }
public long main(Job job) { return job.width * job.height + job.extra; }
""")
    write(cases, {"fixed": {"width": "9007199254740993", "height": "2"},
                  "calls": [{"extra": "9223372036854775807"}, {"extra": "1"}]})
    r = explain(caller, cases)
    check(outcomes(r) == ["Overflow", "18014398509481987"] and history(r, "Mul")[1]["action"] == "reused", r)

    app = program(tmp / "Branch.gv", """namespace Branch;
public record Choice { bool enabled; int divisor; }
private int Rate(int n) { return 20 / n; }
public int main(Choice c) { return Recover(if (c.enabled) { Rate(c.divisor) } else { 0 }, -7); }
""")
    write(cases, {"fixed": {"divisor": "0"}, "calls": [{"enabled": x} for x in [True, False, True]]})
    r = explain(app, cases)
    check(outcomes(r) == ["-7", "0", "-7"] and history(r, "Div")[0]["handledBy"] == "Recover"
          and len(operation(r, "Div")["origins"]) == 2, r)

    app = program(tmp / "Order.gv", """namespace Order;
public record Item { int x; int test; }
public serial int main(Item item) { var earlier = 1 / item.test; return item.x + 1; }
""")
    write(cases, {"fixed": {"x": "8"}, "calls": [{"test": str(t)} for t in [1, 0, 2]]})
    r = explain(app, cases)
    check(outcomes(r) == ["9", "DivisionByZero", "9"] and
          [w["action"] for w in history(r, "Add")] == ["first", "skipped", "reused"], r)
    app = program(tmp / "Limit.gv", """namespace Check;
public record Row { int n; bool valid; }
public bool main(Row r) requires (r.valid) { return r.n > 0; }
""")
    write(cases, {"fixed": {"n": "7"}, "calls": [{"valid": x} for x in [True, False, True]]})
    r = explain(app, cases)
    check(outcomes(r) == [True, "Contract", True], r)
    print("PASS standalone long, late fault, local calls, recovery, serial prerequisite and input contract")


def revisions(tmp):
    lib = tmp / "lib with spaces"
    lib.mkdir()
    source = TARIFF.read_text().replace("return rate", "/* 📐 */ return rate").replace("\n", "\r\n")
    caller = TRIP.read_text().replace("Fare(", "/* 📐 */ Fare(").replace("\n", "\r\n")
    a = program(tmp / "Same.gv", caller)
    b = program(lib / "Same.gv", "\ufeff" + source)
    args = ["--source", b, a, TRIPS]
    r = explain(*args)
    check(r["sources"] == [sha(caller.encode()), sha(source.encode())] and
          r["librarySha256"] == sha(b.read_bytes()) and r["sourceSha256"] == sha(a.read_bytes()) and
          r["inputsSha256"] == sha(TRIPS.read_bytes()) and r["manifestSha256"] == sha(Path(str(a)+".json").read_bytes()), r)
    check(operation(r, "Mul")["origins"] == [span(caller, "Fare(trip.cost, trip.rides, trip.quantity)", 0),
                                            span(source, "rate * quantity", 1)], r)
    side = Path(str(b) + ".json")
    check(r["libraryManifestSha256"] == sha(side.read_bytes()), r)
    side.unlink()
    b.write_bytes(source.encode())
    new = explain(*args)
    check(new["planSha256"] == r["planSha256"] and new["libraryManifestSha256"] is None and
          new["librarySha256"] != r["librarySha256"] and new["predictions"] == r["predictions"], new)
    b.write_bytes(("// revision\n" + source).encode())
    edit = explain(*args)
    check(edit["planSha256"] == new["planSha256"] and edit["sources"] != new["sources"] and
          operation(edit, "Mul")["origins"][-1]["line"] == operation(new, "Mul")["origins"][-1]["line"] + 1, edit)
    write(side, {"schema": "give.project.v3", "source": "Other.gv"})
    cli("explain-binding", *args, reject=True)
    print("PASS exact UTF-16 origins, same basename, BOM, manifest presence, edit with equal plan")


def invalid(tmp):
    f = tmp / "bad.json"
    args = ["explain-binding", "--run", "--json", "--source", TARIFF, TRIP]
    trip = json.loads(TRIPS.read_bytes())
    for bad in [{"eligible": 1, "quantity": "2"}, {"eligible": True, "quantity": 2},
                {"eligible": True}, {"eligible": True, "quantity": "2147483648"},
                {"eligible": False, "quantity": "0", "cost": "30"}]:
        write(f, {**trip, "calls": [trip["calls"][0], bad]})
        check("call 2" in cli(*args, f, reject=True), bad)
    for bad in [{}, {"fixed": 0}, {"fixed": {"unknown": True}}, {"fixed": {}, "calls": []},
                {**trip, "other": 1}, {**trip, "calls": trip["calls"] * 22}]:
        cli(*args, write(f, bad), reject=True)
    for raw in [b'{"fixed":{"cost":"1","cost":"2"}}', b'{"fixed":{"\\ud800":"1"}}',
                b'{"fixed":{"cost":"\\ud800"}}', b'{"\\ud800":0,"fixed":{}}', b'{"fixed":{"\xff":"0"}}']:
        f.write_bytes(raw)
        cli("explain-binding", "--source", TARIFF, TRIP, f, reject=True)
    write(f, {"fixed": {}})
    for text in ["read int Rate(int n); public int main(R r){return r.x;}",
                 "public int main(R r){var n=0; for(var i=0;i<r.x;i++){n=n+1;} return n;}"]:
        file = program(tmp / "Bad.gv", "namespace Bad; public record R { int x; } " + text)
        cli("explain-binding", file, f, reject=True)
    print("PASS no partial report for invalid calls, duplicate fields, limits, dormant read and loop")


def multi(workers, *args, run=True):
    flags = ["--run"] if run else []
    report = json.loads(cli("explain-binding", "--batches", "--workers", str(workers), "--json", *flags, *args))
    file = args[-1].read_bytes()
    batches = json.loads(file)["batches"]
    sizes = [len(batch.get("calls", [])) for batch in batches]
    possible = sum(size > 0 for size in sizes)
    check(report["schema"] == "give.binding-batches.v1" and report["mode"] == ("run" if run else "inspect")
          and report["workerLimit"] == workers and report["possibleConcurrency"] == possible
          and report["batchCount"] == len(batches) and report["callCount"] == sum(sizes)
          and report["executedCalls"] == (sum(sizes) if run else 0)
          and report["inputsSha256"] == sha(file), "batch header")
    peak = report["observedPeak"]
    check((1 <= peak <= min(workers, possible)) if run else peak == 0, (workers, possible, peak))
    for i, (size, row) in enumerate(zip(sizes, report["batches"], strict=True), 1):
        check(row["index"] == i and row["callCount"] == size and
              len(row["observations"]) == (size if run else 0), row["index"])
        if not run:
            check(all(t["executions"] == t["reuses"] == t["skipped"] == 0 for t in row["totals"]), i)
    return report


def multiple(tmp):
    file = FARES / "batches.json"
    source = ["--source", TARIFF, TRIP]
    module = tmp / "transit.json"
    pin = sha(module.read_bytes())
    linked = ["--module", module, pin, TRIP]
    draft = multi(2, *source, file, run=False)
    one = multi(1, *source, file)
    two = multi(2, *source, file)
    pinned = multi(2, *linked, file)
    check(one["batches"] == two["batches"] == pinned["batches"], "cross-worker/source/pin parity")
    check(pinned["moduleSha256"] == pin and pinned["librarySha256"] is None and
          pinned["libraryManifestSha256"] is None and pinned["sources"] == one["sources"] and
          pinned["planSha256"] == one["planSha256"], "pinned batch identity")
    inputs = json.loads(file.read_bytes())["batches"]
    f = tmp / "single.json"
    # Each report must exactly reproduce a fresh isolated run, including
    # source navigation, guard evidence, settlements, and totals.
    for i, (batch, row) in enumerate(zip(inputs, one["batches"], strict=True)):
        isolated = explain(*source, write(f, batch))
        for key in ("sourceSha256", "manifestSha256", "librarySha256", "libraryManifestSha256",
                    "planSha256", "sources", "input", "output", "entry"):
            check(isolated[key] == one[key] == draft[key] == two[key], (i, key))
        for key in ("fixedFields", "callCount", "predictions", "observations", "totals"):
            check(row[key] == isolated[key], (i, key))
        check(row["predictions"] == draft["batches"][i]["predictions"], i)
    rows = two["batches"]
    check(list(map(outcomes, rows)) == [["0", "20", "40"], ["30", "60"], ["20", "40"],
                                      ["0", "DivisionByZero", "DivisionByZero"]], "fare results")
    check(operation(rows[0], "Div")["eligible"] and operation(rows[2], "Div")["varying"] == ["rides"]
          and history(rows[2], "Div")[1]["action"] == "recomputed"
          and history(rows[3], "Div")[2]["reason"] == "prior failure", "binding-specific decisions")
    mixed = write(f, {"batches": [inputs[0], inputs[3], inputs[0]]})
    revised = multi(2, *source, mixed)
    check(revised["inputsSha256"] != one["inputsSha256"] and revised["planSha256"] == one["planSha256"],
          "changed requests with an unchanged plan")
    first, failed, last = revised["batches"]
    check(first["batchSha256"] == last["batchSha256"] == sha(json.dumps(inputs[0]).encode())
          and first["observations"] == last["observations"] and last["observations"] == rows[0]["observations"]
          and failed["observations"] == rows[3]["observations"], "repeated tariff and isolated fault")
    text = cli("explain-binding", "--batches", "--workers", "1", "--run", *linked, file).decode()
    check("10 validated calls, 10 executed" in text and "worker limit 1   peak active evaluations 1" in text
          and text.count("Observed totals") == 4 and pin in text and "DivisionByZero" in text, text[:500])
    print("PASS 4 fare batches, 10 calls, predictions and fresh-run parity, peaks", one["observedPeak"],
          two["observedPeak"], "with limits 1 and 2, repeated tariff and independent pin")


def multi_controls(tmp):
    f = tmp / "multi.json"
    cases = [{"fixed": {"divisor": "0"}, "calls": [{"enabled": x} for x in [True, False, True]]},
             {"fixed": {"enabled": True}, "calls": [{"divisor": "4"}, {"divisor": "5"}]}]
    app = tmp / "Branch.gv"
    write(f, {"batches": cases})
    a, b = multi(2, app, f)["batches"]
    check(outcomes(a) == ["-7", "0", "-7"] and history(a, "Div")[0]["handledBy"] == "Recover"
          and outcomes(b) == ["5", "4"] and not operation(b, "Div")["eligible"], "recovery")
    order = {"fixed": {"x": "8"}, "calls": [{"test": str(t)} for t in [1, 0, 2]]}
    write(f, {"batches": [order]})
    only = multi(2, tmp / "Order.gv", f)["batches"][0]
    check(outcomes(only) == ["9", "DivisionByZero", "9"] and
          [w["action"] for w in history(only, "Add")] == ["first", "skipped", "reused"], "serial")
    empty = {"fixed": {}}
    for batches in ([empty, dict(empty, calls=[])], [cases[0], empty]):
        multi(2, app, write(f, {"batches": batches}), run=False)
    row = dict(cases[1], calls=cases[1]["calls"] * 2)
    write(f, {"batches": [row] * 16})
    check(multi(2, app, f)["executedCalls"] == 64, "maximum submissions")
    print("PASS independent recovery, serial order, one active batch, empty predictions, 16 batches and 64 calls")


def multi_invalid(tmp):
    f = tmp / "invalid.json"
    source = ["--source", TARIFF, TRIP]
    command = ["explain-binding", "--run", "--json"]
    many = ["--batches", "--workers", "2"]
    args = [*command, *many, *source]
    for options in ([], ["--batches"], ["--workers", "2"], [*many, "--batches"], [*many, "--workers", "1"],
                    ["--batches", "--workers", "0"], ["--batches", "--workers", "02"], ["--batches", "--workers", "3"]):
        cli(*command, *options, *source, FARES / "batches.json", reject=True)
    cli(*args, TRIPS, reject=True)
    cli(*command, *many, "--module", tmp / "transit.json", "0" * 64, TRIP, FARES / "batches.json", reject=True)
    trip = json.loads(TRIPS.read_bytes())
    for bad in ([], [trip] * 17, [trip] * 22, [trip, {"fixed": {}}], ["sidecar.json"], [dict(trip, path="other.gv")]):
        cli(*args, write(f, {"batches": bad}), reject=True)
    first = dict(trip, calls=trip["calls"] * 21)
    check("64 calls across" in cli(*args, write(f, {"batches": [first, trip]}), reject=True), "total limit")
    check("Batch 3: Missing call 1.quantity" in cli(*args, write(f, {"batches": [
        trip, trip, dict(trip, calls=[{"eligible": True}])]}), reject=True), "invalid last call")
    cli(*args, write(f, {"batches": [trip], "workers": 1}), reject=True)
    f.write_text('{"batches":[],"batches":[' + json.dumps(trip) + ']}')
    cli(*args, f, reject=True)
    f.write_bytes(b'{"batches":[' + json.dumps(trip).encode() + br',{"fixed":{"\ud800":"1"}}]}')
    check("Invalid Unicode" in cli(*args, f, reject=True), "invalid Unicode in later batch")
    f.write_bytes(b" " * (1 << 20) + b"0")
    check("1 MiB" in cli(*args, f, reject=True), "input limit")

    # A valid, small source can still repeat enough dependency metadata to
    # exceed the pre-execution report budget. One batch must fit.
    names = ["quantityOfEarlyMorningTicketsForCustomerGroup" + str(i) for i in range(24)]
    app = program(tmp / "Wide.gv", "namespace Group; public record Cart { " +
                  "".join("int " + n + "; " for n in names) + "} public int main(Cart c) { var subtotal = " +
                  " + ".join("c." + n for n in names) + "; var next = subtotal" + " + 1" * 40 +
                  "; return next" + " + 1" * 40 + "; }")
    batch = {"fixed": {}, "calls": [dict.fromkeys(names, "1")]}
    check(outcomes(multi(1, app, write(f, {"batches": [batch]}))["batches"][0]) == ["104"], "wide source")
    check("4 MiB" in cli(*command, *many, app, write(f, {"batches": [batch] * 16}), reject=True), "report limit")
    print("PASS explicit mode and limit, late invalid input, stale pin, size caps, no partial report")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="Give explanation ") as folder:
        directory = Path(folder)
        fares(directory)
        independent(directory)
        revisions(directory)
        invalid(directory)
        multiple(directory)
        multi_controls(directory)
        multi_invalid(directory)
