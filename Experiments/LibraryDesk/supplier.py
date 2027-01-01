# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Verify the same pure stock library and local supplier with one bin and a two-bin order."""

from base64 import b64encode
from hashlib import sha256
import json
from pathlib import Path
import shutil
import sys
from tempfile import TemporaryDirectory
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from check import HERE, DRIVER, LIB, cli, digest, require


BINS = HERE.parents[1] / "examples/collections/inventory/bins"
ENTRY = "Desk.main"
READ = "host.Desk.Supplier"


def verify(folder):
    files = {
        "Length": BINS.parent / "Length.gv",
        "Locations": BINS / "Locations.gv",
        "FrozenCollections": BINS.parents[1] / "FrozenDictionary.gv",
        "Stock": BINS / "frozen/Stock.gv",
    }
    flags, modules = [], []
    for name, path in files.items():
        module = folder / (name + ".json")
        module.write_bytes(cli(LIB, "pack", *(flags if name == "Stock" else []), name, path))
        modules.append(dict(name=name, sha256=digest(module)))
        flags.extend(("--module", module, modules[-1]["sha256"]))
    modules.sort(key=lambda row: row["name"])
    for caller, check in [("Desk.gv", delivery), ("order/Order.gv", orders)]:
        source = BINS / "supply" / caller
        for suffix in ("", ".json", ".tests.json"):
            file = source.with_name(source.name + suffix)
            shutil.copyfile(file, folder / file.name)
        table = folder / (source.name + ".reads.json")
        shutil.copyfile(BINS / "supply/Desk.gv.reads.json", table)
        exercise(folder / source.name, table, files, flags, modules, check)


def exercise(desk, table, files, flags, modules, check):
    folder = desk.parent
    require(json.loads(table.read_bytes()) == {
        "schema": "give.read-table.v1", "name": READ,
        "rows": [dict(input=k, value=v) for k, v in [(2, 5), (4, -1), (8, 0), (999, 8454661)]],
    }, "The table must omit hits, invalid bins and the local overflow.")

    def driver(action, approval=None, number=None, reject=None):
        token = [] if approval is None else ["--allow-read", approval]
        data = b"" if number is None else f"{number}\n".encode()
        return cli(DRIVER, "--package", action, "--entry", ENTRY, *flags, "--table", table, *token,
                   desk, *(["-"] if data else []), data=data, reject=reject)

    receipt = desk.with_suffix(".gv.binding.json")

    def inspect():
        original = cli(LIB, "package", "--entry", ENTRY, *files.values(), desk)
        require(original == cli(LIB, "package", "--entry", ENTRY, *flags, desk), "Source vs pins")
        identity = dict(schema="give.local-binding.v1", host="Give.Local.Table", entry=ENTRY,
                        inputs=["int"], output="int",
                        source=dict(file=desk.name, sha256=digest(desk), projectSha256=digest(desk.with_suffix(".gv.json"))),
                        modules=modules, packageSha256=sha256(original).hexdigest(),
                        read=dict(name=READ, inputs=["int"], output="int", effect="read"),
                        tableSha256=digest(table))
        grant = sha256(json.dumps(identity, separators=(",", ":")).encode()).hexdigest()
        receipt.write_bytes(driver("inspect"))
        require(json.loads(receipt.read_bytes()) == dict(identity=identity, grantSha256=grant), identity)
        return grant

    def width(text):
        return len(text.encode("utf-16-le")) // 2

    def site(slot, expression, *, last=False, inside=None):
        text = desk.read_bytes().decode()

        def span(method, call, final):
            prefix = text[:(text.rindex if final else text.index)(call)]
            line, column = prefix.count("\n") + 1, width(prefix.split("\n")[-1]) + 1
            return dict(method=method, file=desk.name, start=width(prefix), length=width(call),
                        line=line, column=column, endLine=line, endColumn=column + width(call))

        result = dict(provider=READ, slot=slot, outer=span(ENTRY, expression, last))
        if inside:
            result["inside"] = span(*inside, True)
        return result

    def editor(number, *actions, sites=()):
        names = [f"{name}.json" for name in files]
        inputs = [desk.name, desk.name + ".json", table.name, receipt.name, *names]
        grant = json.loads(receipt.read_bytes())["grantSha256"]
        header = dict(run=str(uuid4()), requestId="9007199254740993", scenario="table",
                      files={key: b64encode((folder / key).read_bytes()).decode() for key in inputs},
                      table=dict(source=desk.name, input=number, modules=names, grantSha256=grant))
        commands = "\n".join([json.dumps(header), "start", *actions, "close", ""])
        replies = [json.loads(line) for line in cli(DRIVER, "--editor", data=commands.encode()).splitlines()]
        require(len(replies) == len(actions) + 2 and replies[0]["sites"] == [], "Unexpected replies")
        for row in replies:
            require(row["entry"] == ENTRY and row["run"] == header["run"] and
                    row["requestId"] == header["requestId"], "Wrong session")
            if row is not replies[1] or not sites:
                require("pendingSites" not in row, ("Unexpected source", row))
        if sites:
            held = replies[1]
            require(held["stage"] == "held" and held["calls"] == len(sites) and held["writes"] == 0, held)
            require(held["events"] == [dict(occurrence=i, provider=READ, slot=item["slot"], phase=phase)
                                       for i, item in enumerate(sites, 1)
                                       for phase in ("admitted", "started", "pending")], held)
            require(held.get("pendingSites") == [dict(occurrence=i, **item)
                                                for i, item in enumerate(sites, 1)], held)
        return replies

    check(desk, driver, inspect, editor, site)


def orders(source, driver, inspect, session, site):
    original = source.read_text()
    answers = [(2, 1270), (8, 0), (1, 0), (7, 3302), (4, "Contract"), (12, "Overflow"),
               (999, "Overflow"), (0, "Contract")]
    rows = [dict(input=str(n), **(dict(value=str(v)) if isinstance(v, int) else dict(failure=v)))
            for n, v in answers]
    require(json.loads(source.with_suffix(".gv.tests.json").read_bytes()) == dict(schema="give.tests.v1", cases=rows), rows)

    def request(number, waiting, started, expected, cancel=False):
        actions = ["cancel", "drain"] if cancel else (["release"] if waiting else [])
        # Slot 9 is the second textual Quote(number) in the duplicate-call variant.
        sites = [site(slot, "Quote(8)" if slot == 10 else "Quote(number)", last=slot == 9,
                      inside=("Desk.Quote", "Supplier(number)")) for slot in waiting]
        views = session(number, *actions, sites=sites)
        start, end = views[1], views[-1]
        require(start["calls"] == len(waiting) and start["finished"] == (not waiting), start)
        require([e["slot"] for e in start["events"] if e["phase"] == "pending"] == waiting, start)
        require(end["finished"] and not end["truncated"] and end["writes"] == 0, end)
        require(end["calls"] == len(started) and [e for e in end["events"] if e["phase"] == "started"] ==
                [dict(occurrence=i, slot=slot, provider=READ, phase="started")
                 for i, slot in enumerate(started, 1)], end)
        if cancel:
            require(views[2]["stage"] == "draining" and end["stage"] == "canceled" and end["result"] is None, end)
        elif isinstance(expected, int):
            require(end["stage"] == "completed" and end["result"] == str(expected), end)
        else:
            require(end["stage"] == "failed" and end["giveFailure"] == expected, end)

    approved = inspect()
    passed = "PASS Desk.main · 8 cases, checked and prepared"
    require(driver("test", approved).decode().strip() == passed, "Ordinary order")
    request(2, [4, 10], [4, 10], 1270)
    request(2, [4, 10], [4, 10], None, cancel=True)
    request(8, [4, 10], [4, 10], 0)
    request(1, [10], [10], 0)
    request(4, [4, 10], [4, 10], "Contract")
    request(12, [10], [10], "Overflow")

    # Demand order changes, the two call sites stay where they were.
    flipped = original.replace("first + second", "second + first")
    source.write_bytes(flipped.replace("import Stock;", "// 📐\nimport Stock;").replace("\n", "\r\n").encode())
    inspect()
    request(2, [10, 4], [10, 4], 1270)

    source.write_text(original.replace("public int main", "public serial int main"))
    ordered = inspect()
    require(approved != ordered, "Sequence must change the review")
    driver("test", approved, reject=b"Use --table and --allow-read")
    require(driver("test", ordered).decode().strip() == passed, "Serial order")
    request(2, [4], [4, 10], 1270)
    request(2, [4], [4], None, cancel=True)
    request(1, [10], [10], 0)
    request(4, [4], [4], "Contract")
    request(12, [], [], "Overflow")

    # Same table answer each time. Inspect actual calls to distinguish sharing.
    for expression, slots in [("first", [4]), ("Quote(number)", [4, 9])]:
        source.write_text(original.replace("Quote(8)", expression))
        adjusted = inspect()
        require(json.loads(driver("run", adjusted, 2)) == "2540", expression)
        request(2, slots, slots, 2540)
    # Do not assign a partial path to one peer when another is too deep,
    # or guess which inner read represents a shared outer expression.
    deeper = original.replace("Quote(8)", "Forward(8)").replace("public int main",
        "private int Forward(int n) { return Quote(n); }\n\npublic int main")
    shared = original.replace("Supplier(number)", "Supplier(number) + Supplier(number)").replace("Quote(8)", "0")
    for program, result in [(deeper, "1270"), (shared, "2540")]:
        source.write_text(program)
        inspect()
        _, held, end = session(2, "release")
        require(held["calls"] == 2 and end["result"] == result, end)
    print("PASS ordinary and serial orders, source paths, guards, cancellation and sharing")


def delivery(desk, driver, inspect, session, site):
    cases = desk.with_suffix(".gv.tests.json")

    def editor(*args, **kwargs):
        return session(*args, **kwargs)[-1]

    def check(approval, amount):
        answers = [(1, 0), (2, amount), (12, "Overflow"), (0, "Contract"), (4, "Contract"),
                   (6, 2147483640), (8, 0), (999, "Overflow"), (1000, "Contract"), (7, 3302)]
        rows = [dict(input=str(key), **(dict(value=str(v)) if isinstance(v, int) else dict(failure=v)))
                for key, v in answers]
        require(json.loads(cases.read_bytes()) == dict(schema="give.tests.v1", cases=rows), rows)
        require(driver("test", approval).decode().strip() == "PASS Desk.main · 10 cases, checked and prepared", rows)
        require(json.loads(driver("run", approval, 2)) == str(amount), amount)
        driver("run", approval, 5, reject=b"No local row for host.Desk.Supplier(5)")

    initial = desk.read_bytes()
    reviewed = inspect()
    denied = b"Use --table and --allow-read"
    driver("run", number=1, reject=denied)
    check(reviewed, 1270)
    call = "Supplier(number)"
    require(editor(2, "release", sites=[site(4, call, last=True)])["result"] == "1270", "Held supplier lookup")
    desk.write_bytes(initial.replace(b"arrived = false", b"arrived = true"))
    revised = inspect()
    require(reviewed != revised, "Arrival must invalidate the approval.")
    driver("run", reviewed, 2, reject=denied)
    driver("test", revised, reject=b"Case 2 (checked) failed. Expected 1270, got 0")
    cases.write_bytes(cases.read_bytes().replace(b'"value":"1270"', b'"value":"0"'))
    check(revised, 0)
    hit, miss = editor(2), editor(8, "release", sites=[site(4, call, last=True)])
    require(hit["result"] == miss["result"] == "0" and hit["calls"] == 0 and miss["calls"] == 1, "Both zeroes")
    require(editor(8, "cancel", "drain", sites=[site(4, call, last=True)])["stage"] == "canceled", "Cancellation")
    require(editor(12)["giveFailure"] == "Overflow", "No call on local overflow")

    # Same plan after a trivia edit. Ignore the decoy and count UTF-16 code units.
    moved = initial.decode().replace("    return", "    // 📐 Supplier(number)\n    return")
    desk.write_bytes(moved.replace("\n", "\r\n").encode())
    require(inspect() != reviewed, "Review must change even when the executable is the same")
    require(editor(2, "release", sites=[site(4, call, last=True)])["result"] == "1270", "Shifted supplier")

    # One local wrapper supplies an outer call and the separate supplier expression.
    wrapped = initial.decode().replace(call, "Fetch(number)").replace("public int main",
        "private int Fetch(int n) { return Supplier(n); }\n\npublic int main")
    desk.write_bytes(wrapped.encode())
    inspect()
    where = site(4, "Fetch(number)", inside=("Desk.Fetch", "Supplier(n)"))
    require(editor(2, "release", sites=[where])["result"] == "1270", "Expanded supplier")
    desk.write_bytes(initial)
    driver("run", revised, 1, reject=denied)
    require(inspect() == reviewed and json.loads(driver("run", reviewed, 2)) == "1270", "Original lookup")
    print("PASS supplier with unchanged pins and table, arrival, approval, saved results, pending call and undo")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give supplier ") as scratch:
        verify(Path(scratch))
