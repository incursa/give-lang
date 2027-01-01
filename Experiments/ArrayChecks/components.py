# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise real checked and prepared components without a custom application host."""
from base64 import b64encode
from hashlib import sha256
from random import Random
import json
from pathlib import Path
from subprocess import run
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
DRIVER = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
COLLECTIONS = ROOT / "examples/collections"
TRIVIA = COLLECTIONS / "trivia"
TOKENS, HIGHLIGHTS, LAYOUT = (TRIVIA / f"{x}.gv" for x in ("Tokens", "Highlights", "Layout"))
TEXT = ROOT / "Experiments/TypesBcl/ScalarText"
STATION = COLLECTIONS / "batches/Station.gv"
REVIEW = STATION.with_name("Review.gv")
SALES = COLLECTIONS / "orders/Sales.gv"


def wire(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":")).encode()


def execute(*args, data=b"", error=None):
    p = run(["dotnet", DRIVER, *args], cwd=ROOT, input=data, capture_output=True, timeout=30)
    if error is None:
        assert p.returncode == 0 and not p.stderr, (args, p.returncode, p.stderr[:512])
        return p.stdout
    assert p.returncode == 1 and not p.stdout and error.encode() in p.stderr, (
        args, p.returncode, p.stdout[:256], p.stderr[:512])
    return p.stderr


def case(action, *args, **kw):
    return execute("component", action, *args, **kw)


def invoke(name, *args, value):
    return json.loads(case("run", name, *args, "-", data=wire(value)))


def pin(directory, source, *dependencies):
    path = directory / (source.stem + ".module.json")
    path.write_bytes(execute("pack", *dependencies, source.stem, source))
    return ["--module", path, sha256(path.read_bytes()).hexdigest()]


def record(name, **fields):
    return {"type": name, "fields": fields}


def signatures(directory):
    # Deliberately give the editable owner and its client the same basename.
    def save(owner, contents):
        folder = directory / owner
        folder.mkdir(exist_ok=True)
        path = folder / "Common.gv"
        path.write_bytes(contents.replace("\n", "\r\n").encode())
        path.with_suffix(".gv.json").write_bytes(wire(dict(schema="give.project.v3", source=path.name)))
        return path

    def inspect(name, *args):
        path = directory / (name + ".signature.json")
        path.write_bytes(case("inspect", name, *args))
        return path

    def compare(name, shape, *args, error=None):
        return case("check", name, "--against", shape, *args, error=error)

    original = TOKENS.read_text()
    ticket = save("owner", original)
    caller = save("caller", HIGHLIGHTS.read_text())
    name = "Highlights.Width"
    shape = inspect(name, "--source", ticket, caller)
    receipt = shape.read_bytes()
    stable = pin(directory, TOKENS)
    assert b"PASS" in compare(name, shape, *stable, caller)
    assert b"int" in case("check", name, "--source", ticket, caller)

    # A component signature is independent of body edits and canonical aliases.
    save("owner", original.replace("string ", "text ").replace("i + 1", "i + 2"))
    assert b"PASS" in compare(name, shape, "--source", ticket, caller)
    assert receipt == shape.read_bytes()
    save("caller", HIGHLIGHTS.read_text().replace("return width;", "return width/(width-width);"))
    assert b"PASS" in compare(name, shape, *stable, caller)
    case("run", name, *stable, caller, "-", data=wire(record("Tokens.LexResult", tokens=[])), error="DivisionByZero")
    save("caller", HIGHLIGHTS.read_text())

    # A field changes in a transitive child. Its coordinates are in the
    # defining document, with UTF-16 columns even after a supplementary scalar.
    fresh = original.replace("int start;", "/* 📐 */ int offset;")
    save("owner", fresh)
    issue = compare(name, shape, "--source", ticket, caller, error="GV2140")
    line = fresh.splitlines()[3]
    column = len(line[:line.index("offset")].encode("utf-16-le")) // 2 + 1
    where = f"(4,{column})".encode()
    assert bytes(ticket) + where in issue and bytes(caller) not in issue and b"Tokens.Trivia" in issue, issue
    assert b"start" in issue and b"offset" in issue and b"^~~~~~" in issue, issue
    packed = directory / "new.tokens"
    packed.write_bytes(execute("pack", "Tokens", ticket))
    deps = ("--module", packed, sha256(packed.read_bytes()).hexdigest())
    issue = compare(name, shape, *deps, caller, error="GV2140")
    assert b"Pinned source Tokens[0].gv" + where in issue and bytes(ticket) not in issue, issue
    compare(name, shape, *deps[:2], "0"*64, caller, error="SHA-256")
    assert b"PASS" in compare(name, shape, *stable, caller)
    renewed = directory / "renewed.json"
    renewed.write_bytes(case("inspect", name, *deps, caller))
    assert b"PASS" in compare(name, renewed, *deps, caller)
    assert shape.read_bytes() == receipt

    # The capacity follows the payload, but changed fields are more useful.
    buckets = COLLECTIONS / "Buckets.gv"
    program = COLLECTIONS / "buckets/Sorter.gv"
    library = save("router", program.read_text())
    api = inspect("Sorter.Route", "--source", buckets, library)
    save("router", program.read_text().replace("ulong id", "long id"))
    issue = compare("Sorter.Route", api, "--source", buckets, library, error="Sorter.Ticket.id")
    assert bytes(library) + b"(6,5)" in issue and b"long" in issue and b"ulong" in issue, issue
    save("router", program.read_text().replace("ulong id;", "ulong id;\n    int priority;"))
    compare("Sorter.Route", api, "--source", buckets, library, error="field 3 of 'Sorter.Ticket'")
    save("router", program.read_text().replace("string[] notes;", "string[] notes;\n    int priority;"))
    compare("Sorter.Route", api, "--source", buckets, library, error="Unexpected field 'priority'")
    save("router", program.read_text().replace("string[] notes;", ""))
    compare("Sorter.Route", api, "--source", buckets, library, error="Missing field \"notes\"")

    # A field or alternative order change can change positional construction.
    parts = (COLLECTIONS / "assembly/Parts.gv").read_text()
    root = save("union", parts)
    signature = inspect("Parts.Sample", root)
    for changed, message in [
        (parts.replace("left, PartId right", "right, PartId left"), "field 1 of 'Parts.Part.Pair'"),
        (parts.replace("Piece(int cents);\n    Pair(PartId left, PartId right);",
                     "Pair(PartId left, PartId right);\n    Piece(int cents);"), "case 1 of 'Parts.Part'"),
        (parts.replace("public union Part {", "public union Part { Unknown();"), "case 1 of 'Parts.Part'"),
        (parts.replace("int cents", "int cost"), "field 1 of 'Parts.Part.Piece'"),
    ]:
        assert parts != changed
        issue = compare("Parts.Sample", signature, save("union", changed), error=message)
        assert bytes(root) in issue
    save("union", parts)
    previous = json.loads(signature.read_bytes())
    broken = directory / "broken.json"
    previous["types"] = dict(reversed(previous["types"].items()))
    broken.write_bytes(b"\xef\xbb\xbf"+wire(previous))
    assert b"PASS" in compare("Parts.Sample", broken, root)
    for bad, phrase in [
        (wire(previous).replace(b'"capacity":',b'"capacity":0,"extra":',1), "saved component"),
        (wire(previous).replace(b'"input":"int"',b'"input":"long"'), "For input"),
        (wire(previous).replace(b'"output":"Parts.Bill"',b'"output":"int"'), "For output"),
        (wire(previous).replace(b'"entry":',b'"entry":"duplicate","entry":'), ""),
        (wire(previous).replace(b'"entry":"Parts.Sample"',b'"entry":"\\ud800"'), "Invalid Unicode"),
        (wire(previous).replace(b'"input":', b'"\\uDFFF":'), "Invalid Unicode"),
        (wire(previous).replace(b'"entry":"Parts.Sample"', b'"entry":"\xff"'), "Invalid UTF-8"),
        (b'{"entry":false}', "saved component"),
        (b'[]', "saved component"),
    ]:
        assert bad != wire(previous)
        broken.write_bytes(bad)
        compare("Parts.Sample", broken, root, error=phrase)
    previous["types"]["Parts.Part[]"]["capacity"] -= 1
    broken.write_bytes(wire(previous))
    compare("Parts.Sample", broken, root, error="expected capacity")
    for option in ("--against", "--cases", "--call-limit", "--iteration-limit"):
        compare("Parts.Sample", signature, option, "1", root, error="Expected give")
    case("inspect", "Parts.Sample", "--against", signature, root, error="Expected give")
    print("PASS saved component signatures, editable and pinned originals, alternatives, isolation and bad inputs")


def test(directory):
    # The selected source owns the cases. Pinned imports and helper source
    # are interchangeable. Verify the signatures independently of execution.
    tokens = pin(directory, TOKENS)
    highlights = pin(directory, HIGHLIGHTS, *tokens)
    view = json.loads(case("inspect", "Highlights.Width", *tokens, HIGHLIGHTS))
    assert view["input"] == "Tokens.LexResult" and view["output"] == "int"
    assert view["types"]["Tokens.Trivia"]["fields"] == {"start": "int", "text": "text"}
    assert view["types"]["Tokens.Token"]["fields"]["leading"] == "Tokens.Trivia[]"
    assert view["types"]["Tokens.Token[]"]["element"] == "Tokens.Token"
    assert view["types"]["Tokens.Trivia[]"]["capacity"] > 0
    for deps in (["--source", TOKENS], tokens):
        assert json.loads(case("inspect", "Highlights.Width", *deps, HIGHLIGHTS)) == view
        assert b"3 cases (checked and prepared)" in case("test", "Highlights.Width", *deps, HIGHLIGHTS)
        assert b"9 cases" in case("test", "Layout.main", "--source", HIGHLIGHTS, *deps, LAYOUT)
    assert b"9 cases" in case("test", "Layout.main", *highlights, *tokens, LAYOUT)
    assert b"6 cases" in case("test", "FirstField.main", "--source", TEXT / "Cursor.gv",
                               TEXT / "checks/FirstField.gv")
    case("inspect", "Tokens.Sample", "--source", TOKENS, HIGHLIGHTS, error="source file declaring")
    case("inspect", "Tokens.Sample", "--source", TOKENS, TOKENS, error="Duplicate")
    case("inspect", "Highlights.Width", *tokens[:-1], "0"*64, HIGHLIGHTS, error="MS5299")
    case("run", "Tokens.Sample", "--allow-read", "ignored", TOKENS, "-", error="Expected")
    case("run", "Tokens.Sample", TOKENS, "-", data=wire("-1"), error="Give failure in Tokens.Sample. Contract")
    case("test", "Highlights.Width", "--iteration-limit", "1", *tokens, HIGHLIGHTS, error="iteration quota")
    case("test", "Highlights.Width", "--call-limit", "0", *tokens, HIGHLIGHTS, error="--call-limit")
    case("test", "Highlights.Width", "--call-limit", "-1", *tokens, HIGHLIGHTS, error="nonnegative")
    case("run", "Tokens.Sample", TOKENS, "-", data=b'"03"', error="canonical")
    for bad in [b'"-0"', b'"+3"', b'3', b'null', b'"\\ud800"', b'"2147483648"', b'{}', b'"0" "1"']:
        case("run", "Tokens.Sample", TOKENS, "-", data=bad, error="MS5299")

    # Independent construction of the expected children. Reverse two field
    # lists on input. Published data must still follow declaration order.
    def trivia(index, value):
        return record("Tokens.Trivia", text=value, start=str(index))

    def token(text, *parts):
        return record("Tokens.Token", leading=list(parts), text=text)

    def sample(n):
        return record("Tokens.LexResult", tokens=[
            token("x"), token("+", *(trivia(i+1, " ") for i in range(n))),
            token("y", trivia(n+2, "/*note*/"))])

    for n in (0, 3, 36):
        got = invoke("Tokens.Sample", TOKENS, value=str(n))
        assert got == sample(n)
        assert list(got["fields"]["tokens"][1]["fields"]) == ["text", "leading"]
        assert invoke("Highlights.Width", *tokens, HIGHLIGHTS, value=sample(n)) == str(n+8)
        file = directory / "Input 🎸.json"
        file.write_bytes(b"\xef\xbb\xbf" + wire(got))
        changed = json.loads(case("run", "Highlights.TrimPlus", *tokens, HIGHLIGHTS, file))
        assert changed["fields"]["tokens"][1] == token("+")
        assert invoke("Highlights.Width", *tokens, HIGHLIGHTS, value=changed) == "8"

    override = directory / "cases.json"

    def tests(name, path, rows, *deps, error=None):
        override.write_bytes(wire({"schema": "give.tests.v1", "cases": rows}))
        return case("test", name, *deps, "--cases", override, path, error=error)

    saved = [{"input": "3", "value": sample(3)}, {"input": "-1", "failure": "Contract"}]
    assert b"2 cases" in tests("Tokens.Sample", TOKENS, saved)
    saved[1]["failure"] = "Overflow"
    tests("Tokens.Sample", TOKENS, saved, error="case 2 (checked) expected Overflow, got Contract")
    saved[1]["failure"] = "1"
    tests("Tokens.Sample", TOKENS, saved, error="named Give failure")
    tests("Tokens.Sample", TOKENS, saved[:1] * 257, error="1..256")
    tests("Tokens.Sample", TOKENS, [{"input": "0", "value": "fake"}], error="case 1 value")
    tests("Tokens.Sample", TOKENS, [{"input": "0", "value": sample(0), "failure": "Bounds"}], error="one value")
    tests("Highlights.Width", HIGHLIGHTS, [{"input": sample(2), "value": "12"}], *tokens,
          error='case 1 (checked) expected "12", got "10"')
    malformed = [None, [], {"type": "Tokens.Trivia", "fields": {"start": "1"}},
                 record("Wrong.Trivia", start="1", text=" "), record("Tokens.Trivia", Start="1", text=" "),
                 record("Tokens.Trivia", start=1, text=" "), record("Tokens.Trivia", start="1", text="", extra=[])]
    for wrong in malformed:
        value = record("Tokens.LexResult", tokens=[token("+", wrong)])
        tests("Highlights.Width", HIGHLIGHTS, [{"input": value, "failure": "InvalidValue"}], *tokens,
              error="case 1 input.tokens[0].leading[0]")
    duplicate = wire(sample(2)).replace(b'"start":"1"', b'"start":"0","start":"1"')
    case("run", "Highlights.Width", *tokens, HIGHLIGHTS, "-", data=duplicate, error="MS5299")

    # Other applications exercise a validated nested record in a row, two
    # independent arrays in one result, arrays as roots and failure order.
    station = pin(directory, STATION)
    case("run", "Station.Sample", STATION, "-", data=wire("0"), error="DivisionByZero")
    report = invoke("Station.Sample", STATION, value="3")
    assert invoke("Review.First", *station, REVIEW, value=report) == "40"
    report["fields"]["batch"]["fields"]["rows"][0]["fields"]["period"]["fields"]["start"] = "10"
    tests("Review.Size", REVIEW, [{"input": report, "failure": "Contract"}], *station)
    sale = record("Sales.Line", store="1", receipt="107", quantity="2", cents="299")
    summary = invoke("Sales.Close", SALES, value=[sale])
    assert len(summary) == 16 and summary[1] == record(
        "Sales.Daily", lines="1", units="2", amount="598", largest="598")
    sale["fields"]["store"] = "-1"
    tests("Sales.Close", SALES, [{"input": [sale], "failure": "Bounds"}])

    # A dormant hook isn't a pure component. No CLI option can grant one.
    outside = directory / "NoHost.gv"
    outside.with_name(outside.name + ".json").write_bytes(wire({"schema": "give.project.v3", "source": outside.name}))
    outside.write_text("namespace NoHost; read int Rate(int n); public int main(int n) { return n; }\n")
    case("inspect", "NoHost.main", outside, error="pure")
    outside.write_text("namespace NoHost; public long main(long n) { return n; }\n")
    assert invoke("NoHost.main", outside, value="9007199254740993") == "9007199254740993"
    case("run", "NoHost.main", outside, "-", data=wire(9007199254740993), error="valid 'long'")
    for port, good, bad in [("bool", True, "true"), ("char", "🎸", "ab"), ("string", "\0", 0),
                            ("bytes", "Cvo=", "Cvo"), ("ulong", "18446744073709551615", "18446744073709551616")]:
        outside.write_text(f"namespace NoHost; public {port} main({port} n) {{ return n; }}\n")
        assert invoke("NoHost.main", outside, value=good) == good
        case("run", "NoHost.main", outside, "-", data=wire(bad), error="MS5299")


    # A long shared prefix used to conceal both differing characters.
    outside.write_text("namespace NoHost; public string main(string n) { return n; }\n")
    common = "p" * 250 + chr(0x1f3b8) + "a" * 700
    path = directory / "differ.json"
    path.write_bytes(wire({"schema": "give.tests.v1",
                           "cases": [{"input": common + "BBB", "value": common + "AAA"}]}))
    error = case("test", "NoHost.main", "--cases", path, outside, error="BBB\" at value")
    assert b'AAA", got ...' in error and len(error) < 400, error


def alternatives(folder):
    owner, reader, main = (ROOT / "Experiments/ArrayChecks/alternatives" / (name + ".gv")
                           for name in ("Lexemes", "Reader", "Analyze"))
    first = pin(folder, owner)
    second = pin(folder, reader, *first)
    for deps in (["--source", owner, "--source", reader], ["--source", reader, *first], [*second, *first]):
        assert b"8 cases" in case("test", "Analyze.main", *deps, main)
    kinds = {"Name": {"text": "text"}, "Integer": {"value": "int"}, "Plus": {}, "End": {}}
    info = json.loads(case("inspect", "Lexemes.Sample", owner))
    assert info["types"]["Lexemes.Kind"] == {"cases": kinds}
    stream = invoke("Lexemes.Sample", owner, value="26")
    rows = stream["fields"]["tokens"]
    assert [t["fields"]["kind"]["case"] for t in rows] == ["Name", "Plus", "Integer", "End"]
    before = rows[2]["fields"]
    assert before["kind"] == {"type": "Lexemes.Kind", "case": "Integer", "fields": {"value": "26"}}
    for deps in (["--source", owner], first):
        assert invoke("Reader.Total", *deps, reader, value=stream) == "27"
        changed = invoke("Reader.Change", *deps, reader, value=stream)
        after = changed["fields"]["tokens"][2]["fields"]
        assert after["kind"] == {"type": "Lexemes.Kind", "case": "Name", "fields": {"text": "updated"}}
        assert after["leading"] == before["leading"] and len(after["leading"]) == 2
        assert invoke("Reader.Total", *deps, reader, value=changed) == "8"
    wrong = folder / "alternative.json"
    wrong.write_bytes(wire({"schema": "give.tests.v1", "cases": [{"input": stream, "value": stream}]}))
    case("test", "Reader.Change", "--cases", wrong, *first, reader,
         error='expected "Integer", got "Name" at value.fields.tokens[2].fields.kind.case')
    for changes in ({"type": "Other.Kind"}, {"case": "integer"}, {"case": 1}, {"case": "End"},
                    {"fields": {"text": "26"}}, {"fields": {"value": "26", "caseIndex": "1"}},
                    {"fields": {"value": 26}}, {"caseIndex": "1"}):
        bogus = record("Lexemes.Stream", tokens=[record("Lexemes.Token", kind=before["kind"] | changes, leading=[])])
        case("run", "Reader.Total", *first, reader, "-", data=wire(bogus), error="input")
    args = ["--entry", "Analyze.main"]
    for flags in ([], ["--specialize"]):
        source_model = execute("package", *flags, *args, main, owner, reader)
        sealed_model = execute("package", *flags, *args, *second, *first, main)
        assert source_model == sealed_model


def assembly(folder):
    owner, view, main = (COLLECTIONS / "assembly" / (name + ".gv")
                         for name in ("Parts", "Assembly", "Estimate"))
    first = pin(folder, owner)
    second = pin(folder, view, *first)
    for deps in (["--source", owner, "--source", view], ["--source", view, *first], [*second, *first]):
        assert b"8 cases" in case("test", "Estimate.main", *deps, main)
    info = json.loads(case("inspect", "Parts.Sample", owner))["types"]
    assert info["Parts.Part"]["cases"]["Pair"] == {"left": "Parts.PartId", "right": "Parts.PartId"}
    assert info["Parts.PartId"]["fields"] == {"number": "int"}
    bill = invoke("Parts.Sample", owner, value="12")
    rows = bill["fields"]["parts"]
    assert rows[2]["fields"] == {"left": record("Parts.PartId", number="1"),
                                  "right": record("Parts.PartId", number="2")}
    for dep in (["--source", owner], first):
        assert invoke("Assembly.Total", *dep, view, value=bill) == "46"
        assert invoke("Assembly.Total", *dep, view, value=record("Parts.Bill", parts=rows[:2])) == "24"
        case("run", "Assembly.Total", *dep, "--iteration-limit", "4", view, "-",
             data=wire(bill), error="iteration")
        assert invoke("Assembly.Total", *dep, "--iteration-limit", "5", view, value=bill) == "46"
    for changes in ({"type": "Other.PartId"}, {"fields": {"id": "2"}}, {"number": 1}):
        wrong = rows[2]["fields"]["right"] | changes
        pair = rows[2] | {"fields": rows[2]["fields"] | {"right": wrong}}
        case("run", "Assembly.Total", *first, view, "-",
             data=wire(record("Parts.Bill", parts=rows[:2] + [pair])), error="input")
    for flags in ([], ["--specialize"]):
        args = ["package", *flags, "--entry", "Estimate.main"]
        assert execute(*args, main, owner, view) == execute(*args, *second, *first, main)


def parcels(folder):
    owner, price, main = (ROOT / "Experiments/ArrayChecks/parcels" / (name + ".gv")
                          for name in ("Loads", "Price", "Travel"))
    first = pin(folder, owner)
    second = pin(folder, price, *first)
    info = json.loads(case("inspect", "Loads.Build", owner))["types"]
    assert info["Loads.Consignment"]["cases"] == {
        "Closed": {}, "PickUp": {"goods": "Loads.Parcel[]"},
        "Drop": {"delivery": "Loads.Stop"}, "Adjust": {"entries": "int[]"}}
    assert info["Loads.Parcel"]["fields"] == {"units": "int"}
    assert info["Loads.Parcel[]"]["element"] == "Loads.Parcel"
    assert info["Loads.Stop"]["fields"] == {"freight": "Loads.Parcel[]", "fee": "int"}
    for deps in (["--source", owner, "--source", price], ["--source", price, *first], [*second, *first]):
        assert b"8 cases" in case("test", "Travel.main", *deps, main)
    for flags in ([], ["--specialize"]):
        args = ["package", *flags, "--entry", "Travel.main"]
        assert execute(*args, main, owner, price) == execute(*args, *second, *first, main)
    stops = invoke("Loads.Build", owner, value="12")
    parts = stops["fields"]["stops"]
    assert parts[0]["fields"]["goods"] == [record("Loads.Parcel", units=n) for n in ("12", "4")]
    assert parts[1]["fields"] == {} and parts[2]["fields"]["entries"] == ["3"]
    for dep in (["--source", owner], first):
        assert invoke("Price.Cost", *dep, "--iteration-limit", "7", price, value=stops) == "54"
        case("run", "Price.Cost", *dep, "--iteration-limit", "6", price, "-", data=wire(stops), error="iteration")
    parts[0]["fields"]["goods"] = []
    assert invoke("Price.Cost", *first, price, value=stops) == "22"
    parts[3]["fields"]["delivery"]["fields"]["freight"][0]["fields"]["units"] = "0"
    case("run", "Price.Cost", *first, price, "-", data=wire(stops), error="Contract")
    parts[3]["fields"]["delivery"]["type"] = "Wrong.Stop"
    case("run", "Price.Cost", *first, price, "-", data=wire(stops), error="input")


def pages(folder):
    program = ROOT / "Experiments/TypesBcl/Binary/Pages.gv"
    name = "Pages.main"
    assert b"11 cases" in case("test", name, program)
    # Compose the expected count while creating records. No corresponding
    # read loop in the oracle. The suffix after a terminator is arbitrary.
    rng = Random(3988)
    cases = []
    for i in range(256):
        data, count = bytearray(), 0
        for _ in range(i % 29):
            payload = rng.randbytes(rng.randrange(254))
            tag = rng.choice([0, 1, 1, 2, 255])
            data.extend([2 + len(payload), tag])
            data.extend(payload)
            if tag == 1:
                count += len(payload)
        if i % 4 == 0:
            data.extend(b"\0" + rng.randbytes(257))
        elif i % 4 == 1:
            data.extend(b"\1")
        elif i % 4 == 2:
            data.extend(b"\xff" + rng.randbytes(rng.randrange(254)))
        expected = {"failure": "Contract"} if i % 4 in (1, 2) else {"value": str(count)}
        cases.append({"input": b64encode(data).decode(), **expected})
    # Keep each invocation under the same input and test set byte limits.
    filename = folder / "pages.json"
    for start in range(0, 256, 64):
        filename.write_bytes(wire({"schema":"give.tests.v1", "cases":cases[start:start+64]}))
        assert b"64 cases" in case("test", name, "--cases", filename, program)
    for raw, visits, expected in ((b"", 0, "0"), (b"\0\1", 1, "0"),
            (b"\x03\x01\x21\x05\x01\x22\x23\x24", 2, "4"),
            (b"\x03\x01\x21\0\xff", 2, "1")):
        data = b64encode(raw).decode()
        assert invoke(name, "--iteration-limit", str(visits), program, value=data) == expected
        if visits:
            case("run", name, "--iteration-limit", str(visits-1), program, "-", data=wire(data), error="iteration")
    # A checked failure in a late record cannot publish a valid prefix.
    data = b64encode(b"\x03\x01\x21" * 512 + b"\x06\x01").decode()
    case("run", name, "--iteration-limit", "512", program, "-", data=wire(data), error="iteration")
    case("run", name, "--iteration-limit", "513", program, "-", data=wire(data), error="Contract")


def label_pages(folder):
    root = ROOT / "Experiments/TypesBcl/Binary"
    source, program = root / "TextFields.gv", root / "LabelPage.gv"
    fields = folder / "fields.json"
    fields.write_bytes(execute("pack", "Give.Binary", source))
    digest = sha256(fields.read_bytes()).hexdigest()
    name = "LabelPage.main"
    variants = (["--source", source], ["--module", fields, digest])
    package = execute("package", "--entry", name, source, program)
    assert package == execute("package", "--entry", name, *variants[1], program)
    case("inspect", name, "--module", fields, "0"*64, program, error="SHA")
    rng = Random(4594)

    def encode(data):
        return b64encode(data).decode()

    def fixture(raw, parts=None, failure=None):
        if failure:
            return {"input":encode(raw), "failure":failure}
        reply = bytes([len(parts)]) + b"".join(bytes([len(p)])+p for p in parts)
        return {"input":encode(raw), "value":encode(reply)}

    # Build the expected layout alongside each field. No page parser or
    # Unicode decoder in the oracle. \u0085 is data in Give's Trim.
    rows = []
    for i in range(256):
        page = bytearray()
        parts = []
        for _ in range(i % 32):
            tag = rng.choice((1, 1, 2, 3, 7))
            if tag == 1:
                name_text = "".join(rng.choices("ABΩ€中e\u0301📐\0\u0085", k=rng.randrange(40))).encode()
                payload = b" \t" + name_text + b"\r\n"
                parts.append(name_text)
            elif tag == 2:
                payload = rng.randbytes(rng.randrange(128))
                parts.append(payload.hex().encode())
            else:
                payload = b"\xff" + rng.randbytes(rng.randrange(253))
            page.extend([len(payload)+2, tag])
            page.extend(payload)
        if i % 5 == 1:
            rows.append(fixture(page+b"\x05\x01\xf0\x9f\x93", failure="InvalidValue"))
        elif i % 5 == 2:
            rows.append(fixture(page+b"\x05\x01\xf0", failure="Contract"))
        else:
            if i % 5 == 3:
                page.extend(b"\0\x01\x05\x01\xf0" + rng.randbytes(13))
            rows.append(fixture(page, parts))
    rows.extend([
        fixture(b"\x02\x01"*255, [b""]*255),
        fixture(b"\x02\x01"*256, failure="Contract"),
        fixture(b"\x81\x02"+b"\xaf"*127, [b"af"*127]),
        fixture(b"\x82\x02"+b"\xc0"*128, failure="Contract"),
        fixture(b"\xff\x01"+b"z"*253, [b"z"*253]),
        fixture(b"\x05\x01\xed\xa0\x80", failure="InvalidValue"),
        fixture(b"\x03\x03\xff"*8192+b"\x02\x01", [b""]),
        fixture(b"\x03\x01\xff\1", failure="Contract")
    ])
    tests = folder / "fields.tests.json"
    for deps in variants:
        assert b"13 cases" in case("test", name, *deps, program)
        for start in range(0, len(rows), 64):
            chunk = rows[start:start+64]
            tests.write_bytes(wire({"schema":"give.tests.v1", "cases":chunk}))
            assert f"{len(chunk)} cases".encode() in case("test", name, *deps, "--cases", tests, program)
        raw = encode(b"\x03\x02\xad\0\xff")
        assert invoke(name, *deps, "--iteration-limit", "2", program, value=raw) == encode(b"\x01\x02ad")
        case("run", name, *deps, "--iteration-limit", "1", program, "-", data=wire(raw), error="iteration")


if __name__ == "__main__":
    with TemporaryDirectory(prefix="give-component-") as path:
        signatures(Path(path))
        test(Path(path))
        alternatives(Path(path))
        assembly(Path(path))
        parcels(Path(path))
        pages(Path(path))
        label_pages(Path(path))
    print("PASS typed components, closed alternatives, tests, pins, nested products, validators, failure and admission limits")
