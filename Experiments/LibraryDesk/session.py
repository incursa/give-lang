# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Drive the kit-local provider directly. The desktop owns the separate consent UI."""
from base64 import b64encode
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import json
import shutil
import subprocess
import uuid

HERE = Path(__file__).resolve().parent
DLL = HERE.parent / "LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll"
CLI = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
SOURCE = "Desk.gv"
ENTRY = "Bookshop.Desk.Order"
NAME = "host.Bookshop.Shelf.OnHand"
TICKET = "9007199254740993"


def require(ok, note):
    if not ok:
        raise AssertionError(note)


def prepare(folder):
    shelf = subprocess.check_output(["dotnet", CLI, "pack", "Bookshop.Shelf", HERE / "Shelf.gv"])
    module = folder / "shelf.json"
    module.write_bytes(shelf)
    for file in (SOURCE, SOURCE + ".json"):
        shutil.copyfile(HERE / file, folder / file)
    table = folder / (SOURCE + ".reads.json")
    shutil.copyfile(HERE / "stock.json", table)
    return inspect(folder)


def options(folder):
    module, table = folder / "shelf.json", folder / (SOURCE + ".reads.json")
    return ["--entry", ENTRY, "--module", module, sha256(module.read_bytes()).hexdigest(), "--table", table]


def inspect(folder):
    inspection = subprocess.check_output([
        "dotnet", DLL, "--package", "inspect", *options(folder), folder / SOURCE,
    ])
    (folder / (SOURCE + ".binding.json")).write_bytes(inspection)
    return json.loads(inspection)


def request(folder, review, value):
    files = {f.name: b64encode(f.read_bytes()).decode() for f in folder.iterdir()}
    return dict(run=str(uuid.uuid4()), requestId=TICKET, scenario="table", files=files,
                table=dict(source=SOURCE, input=value, modules=["shelf.json"], grantSha256=review["grantSha256"]))


def execute(hello, commands, reject=False, truncated=False):
    result = subprocess.run(["dotnet", DLL, "--editor"],
                            input=(json.dumps(hello) + "\n" + commands).encode(), capture_output=True, timeout=30)
    if reject:
        require(result.returncode == 1 and not result.stdout, (result.stdout, result.stderr))
        return
    require(not result.returncode and not result.stderr, result.stderr)
    rows = [json.loads(line) for line in result.stdout.splitlines()]
    for row in rows:
        require((row["entry"], row["requestId"], row["scenario"], row["run"]) ==
                (ENTRY, TICKET, "table", hello["run"]), row)
    first = rows.pop(0)
    require(first["host"] == "Give.Local.Table" and not first["canPublish"] and
            first["sites"] == [] and first["operations"] == [NAME] and
            first["grantSha256"] == hello["table"]["grantSha256"] and
            first["input"] == hello["table"]["input"] and first["stage"] == "ready", first)
    previous = []
    for row in rows:
        require(row["writes"] == 0 and row["publication"] is None and row["truncated"] == (truncated and row["finished"]), row)
        require(row["events"][:len(previous)] == previous, row)
        previous = row["events"]
    return rows


def limits():
    # Hold the table constant. Vary pure calls, visits and actual read
    # occurrences independently so none of the three can proxy for another.
    fold = """private int Scan(int total, int index) { return total + 1; }
public int Order(int items) { return Restock(3) + Fold(items, 0, Scan); }"""
    loop = """public int Order(int items)
{
    var total = Restock(3);
    for (var i = 0; i < items; i++) { total = total + 1; }
    return total;
}"""
    reads = loop.replace("= Restock(3);", "= 0;").replace("total + 1", "total + Restock(3)")
    for body, valid, excess, reason in [
        (fold, [0, 254, 255, 256, 257, 512, 65535], 65536, "Calls"),
        (loop, [99999, 100000], 100001, "Visits"),
        (reads, [0, 1, 256, 257, 512, 1364, 1365, 1400], 65537, "Calls"),
    ]:
        with TemporaryDirectory() as directory:
            folder = Path(directory)
            prepare(folder)
            source = folder / SOURCE
            source.write_text("namespace Bookshop.Desk;\nimport Bookshop.Shelf;\n" + body + "\n", encoding="utf-8")
            review = inspect(folder)
            saved = []
            for value in valid + [excess]:
                count = min(value, 65536) if body == reads else 1
                # Every read is admitted, started and settled. The first
                # is also pending. The terminal event has its own slot.
                capped = 3 * count + 2 > 4096
                commands = "start\n" + "release\n" * bool(count) + "close\n"
                rows = execute(request(folder, review, value), commands, truncated=capped)
                final = rows[-1]
                require(final["finished"] and final["calls"] == count, (value, final["calls"]))
                expected_events = min(4096, 3 * count + 2) if count else 1
                require(len(final["events"]) == expected_events, (value, len(final["events"])))
                if count:
                    require(rows[0]["stage"] == "held" and rows[0]["calls"] == 1, rows[0]["stage"])
                if value == excess:
                    require(final["stage"] == "failed" and final["hostLimit"] == reason and
                            final["result"] is None and "giveFailure" not in final, reason)
                else:
                    answer = str(7 * value if body == reads else value + 7)
                    require(final["stage"] == "completed" and final["result"] == answer, (value, answer))
                    saved.append(dict(input=str(value), value=answer))
            stop = execute(request(folder, review, 512), "start\ncancel\ndrain\nclose\n")[-1]
            require(stop["stage"] == "canceled" and stop["calls"] == 1, stop["stage"])

            def cases(items):
                (folder / (SOURCE + ".tests.json")).write_text(
                    json.dumps(dict(schema="give.tests.v1", cases=items)), encoding="utf-8")
                return subprocess.run(["dotnet", DLL, "--package", "test", *options(folder),
                                       "--allow-read", review["grantSha256"], source],
                                      capture_output=True, timeout=90)

            result = cases(saved)
            require(result.returncode == 0 and b"checked and prepared" in result.stdout, result.stderr)
            denied = cases([dict(input=str(excess), failure="InvalidValue")])
            expected = b"--call-limit 65536" if reason == "Calls" else b"100000 visits"
            require(denied.returncode == 1 and expected in denied.stderr and not denied.stdout, denied.stderr)
    print("PASS CLI and editor request limits, independent table calls, truncated history and known terminal results")


def check():
    with TemporaryDirectory() as directory:
        folder = Path(directory)
        review = prepare(folder)
        for value, expected, calls in ((1, "4", 0), (2, "0", 1), (3, "7", 1), (4, "12", 1),
                                       (5, "0", 1), (6, None, 1), (0, None, 0), (-2147483648, None, 0)):
            rows = execute(request(folder, review, value), "start\n" + "release\n" * calls + "close\n")
            final = rows[-1]
            require(final["finished"] and final["calls"] == calls and final["result"] == expected and
                    final["stage"] == ("failed" if expected is None else "completed"), final)
            require(len(rows) == calls + 1, rows)
            if calls:
                require(rows[0]["stage"] == "held" and rows[0]["events"][-1]["phase"] == "pending", rows)
            require("providerError" not in final and "hostLimit" not in final, final)
            require(final.get("giveFailure") == ("Contract" if expected is None else None), final)
        missing = execute(request(folder, review, 7), "start\nrelease\nclose\n")
        require([r["stage"] for r in missing] == ["held", "failed"] and
                missing[-1]["providerError"] == "MissingRow" and missing[-1]["finished"] and
                missing[-1]["calls"] == 1 and missing[-1]["result"] is None, missing)
        held = request(folder, review, 2)
        rows = execute(held, "start\ncancel\ndrain\nclose\n")
        require([r["stage"] for r in rows] == ["held", "draining", "canceled"], rows)
        require([r["finished"] for r in rows] == [False, False, True], rows)
        require(all(r["calls"] == 1 and r["result"] is None for r in rows), rows)
        require(len(execute(held, "start\n")) == 1, "EOF did not drain without releasing work")
        require(len(execute(held, "start\ncancel\nclose\n")) == 2, "Stop during cancellation")
        for name in held["files"]:
            changed = dict(held["files"])
            changed[name] = b64encode((folder / name).read_bytes() + b" ").decode()
            # Receipt whitespace is immaterial to its contents. A live
            # session's stricter file guard is checked in the editor.
            if not name.endswith(".binding.json"):
                execute(dict(held, files=changed), "start\n", True)
            del changed[name]
            execute(dict(held, files=changed), "start\n", True)
        for patch in (dict(grantSha256="0" * 64), dict(input=2**31), dict(input=False),
                      dict(modules=[]), dict(canPublish=True), dict(source="../Desk.gv")):
            execute(dict(held, table={**held["table"], **patch}), "start\n", True)
        for changed in (dict(scenario="submit"), dict(canPublish=True), dict(command="other")):
            execute({**held, **changed}, "start\n", True)
        fake = json.loads(json.dumps(review))
        fake["identity"]["entry"] = "Bookshop.Desk.Guess"
        changed = dict(held["files"])
        changed[SOURCE + ".binding.json"] = b64encode(json.dumps(fake).encode()).decode()
        execute(dict(held, files=changed), "start\n", True)
    print("PASS local table, saved review, held and skipped reads, drain and shutdown, no writes")


if __name__ == "__main__":
    check()
    limits()
