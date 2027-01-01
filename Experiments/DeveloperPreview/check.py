# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise only public commands for creation through repeatable delivery."""
from pathlib import Path
import hashlib
import json
import os
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
GIVE = ROOT / "give"


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def console(work, run):
    lesson = ROOT / "examples/learn"
    receipt = lesson / "Receipt.gv"
    summary = json.loads(run("analyze", receipt))
    writes = [s for s in summary["steps"] if s["effect"] == "Ordered"]
    require(len(writes) == 3 and all(s["resource"] == "stdout" for s in writes), writes)
    first, ok, retry = writes
    require(not first["guards"] and ok["guards"] and retry["guards"] == [-ok["guards"][0]]
            and [s["previous"] for s in writes] == [None, first["slot"], ok["slot"]]
            and retry["slot"] in summary["completion"], writes)
    listing = run("inspect", receipt)
    require(b"Learn.main" in listing and listing.count(b"Ordered on stdout") == 3 and
            f"wait for %{first['slot']} to settle".encode() in listing and b"when !%" in listing and
            b"Pencil order" not in listing, listing)
    excerpt = [line for line in listing.decode("utf-8").splitlines()
               if line.startswith("Learn.main returns ") or "Ordered on stdout" in line]
    guide = Path(__file__).with_name("README.md").read_text(encoding="utf-8")
    require(len(excerpt) == 4 and "\n".join(excerpt) in guide, "Update the Receipt inspection in the walkthrough")
    run("inspect", receipt, "-", data=b"1", fails=b"Console inspection is static")
    require(not run("explain-build", receipt, fails=b"Entry packages require a host"), "console build inspection")
    run("trace", receipt, "-", data=b"1", fails=b"Console replay is unavailable")
    require(run("run", receipt, "-", data=b"7") == b"Pencil order\nPencils: 42\n", "receipt")
    require(run("run", receipt, "-", data=b"0", status=3) ==
            b"Pencil order\nEnter a positive box count.\n", "guarded write or status")
    require(run("run", receipt, "-", data=b"2147483647", fails=b"overflow") ==
            b"Pencil order\n", "previous write should remain visible")
    require(run("run", lesson / "Classes.gv", "-", data=b"7") == b"Pencils: 42\n", "static member")
    require(b"2 console cases" in run("test", lesson / "Classes.gv"), "member tests")

    adjustments = lesson / "Adjustments.gv"
    require(b"5 cases" in run("test", adjustments), "writable arguments and frozen receipts")
    require(json.loads(run("run", adjustments, "-", data=b"50")) ==
            "Before 700, after 650, standard 625", "receipt snapshots")

    orders = lesson / "Orders.gv"
    require(b"6 cases" in run("test", orders), "nested scopes in the Orders lesson")
    require(json.loads(run("run", orders, "-", data=b"3")) == "25", "Orders total")
    letters = ROOT / "examples/text/Letters.gv"
    require(b"7 cases" in run("test", letters), "Unicode scalar counts and early stop")
    require(json.loads(run("run", letters, "-", data="A🎸!stop".encode())) == "2", "text loop")
    hex_input = ROOT / "examples/text/HexInput.gv"
    require(b"7 console cases" in run("test", hex_input), "retained hex validation")
    require(run("run", hex_input, "-", data=b"00AbFf") == b"00abff\n", "canonical spelling")
    roster = ROOT / "examples/text/Roster.gv"
    require(b"6 cases" in run("test", roster), "frozen lines and independent request values")
    require(json.loads(run("run", roster, "-", data=b"Ana\nSam")) == "Jo\nAna\nÉva\nSam", "invitations")
    hex_digit = ROOT / "examples/text/HexDigit.gv"
    require(b"7 cases" in run("test", hex_digit), "immutable byte lookup and checked conversion")
    require(json.loads(run("run", hex_digit, "-", data=b"42")) == "0x2a", "hexadecimal digit lookup")
    signals = lesson / "Signals.gv"
    require(b"6 cases" in run("test", signals), "bit updates in the Signals lesson")
    require(json.loads(run("run", signals, "-", data=b"170")) == "✓ 170 → 43", "immutable numeric update")
    freight = lesson / "Freight.gv"
    require(b"5 cases" in run("test", freight), "projected fields in the Freight lesson")
    require(json.loads(run("run", freight, "-", data=b"5")) == "23", "Freight price")
    tickets = lesson / "Tickets.gv"
    require(b"8 cases" in run("test", tickets), "captured local functions in the Tickets lesson")
    require(json.loads(run("run", tickets, "-", data=b"3")) == "39", "Tickets captured prices")
    penny = lesson / "Penny.gv"
    require(b"8 cases" in run("test", penny), "operator and rounding lesson")
    require(json.loads(run("run", penny, "-", data=b"1")) == "1", "rounding order")
    cards = lesson / "Cards.gv"
    require(b"6 cases" in run("test", cards), "ordinary string with optional JSON advice")
    detail = json.loads(json.loads(run("run", cards, "-", data=b"10")))
    require(detail == {"card": {"name": "🎟️", "next": 11, "earned": True}}, "card details")
    boxes = lesson / "Boxes.gv"
    require(b"5 console cases" in run("test", boxes), "nested returns and checked overflow")
    # VS Code distinguishes an intentional nonzero exit from a fault by stderr.
    require(run("run", boxes, "-", data=b"-1", status=1) == b"Enter a nonnegative box count.\n", "negative count")
    require(run("run", boxes, "-", data=b"2147483647", fails=b"overflow", status=1) == b"",
            "overflow before output")

    archive = work / "receipt.zip"
    require(b"4 console cases" in run("bundle", receipt, archive), "console suite")
    run("verify", archive)
    plan = work / "receipt.json"
    with ZipFile(archive) as output:
        plan.write_bytes(output.read("plan.json"))
    require(json.loads(run("inspect-route", plan, "Learn.main")) == summary, "source and package order")
    require(run("run-plan", plan, "-", data=b"1") == b"Pencil order\nPencils: 6\n", "packaged run")
    out = work / "unsupported"
    run("compile", "--target", "cil,wasm", receipt, out, fails=b"Entry packages require a host")
    run("publish", plan, "wasm", out, fails=b"Entry packages require a host")
    require(not out.exists(), "unsupported console target published output")

    # Test a user's edit on a private copy. Do not depend on the state of their open greeting.
    app = work / "Hello.gv"
    for suffix in [".json", ".tests.json"]:
        shutil.copyfile(lesson / (app.name + suffix), work / (app.name + suffix))
    app.write_text('namespace Learn; import Give.Console; public int main(){'
                   'Console.WriteLine("Hello, Give!" + " Me");return 0;}')
    require(run("run", app) == b"Hello, Give! Me\n", "nullary and text addition")
    run("test", app, fails=b"Console case 1 failed")
    app.write_text('namespace Learn; import Give.Console; public int main(){'
                   'int pencils=4; pencils+=2; Console.WriteLine("Pencils: "+pencils);'
                   'Console.WriteLine("Pencils: "+(4+2)); Console.WriteLine("Pencils: "+4+2);'
                   'Console.WriteLine(FormatInt(pencils)+" pencils");return 0;}')
    require(run("run", app) == b"Pencils: 6\nPencils: 6\nPencils: 42\n6 pencils\n",
            "typed local, update and text addition in the first lesson")
    readings = lesson / "Readings.gv"
    require(json.loads(run("run", readings, "-", data=b"7")) == "17", "batch average")
    require(json.loads(run("run", readings, "-", data=b"0")) == "-1", "dormant empty average")
    require(not run("run", readings, "-", data=b"-1", fails=b"Give requirement failed."),
            "no output for an invalid batch")
    require(b"5 cases" in run("test", readings), "stored contract failure")
    app.write_text('namespace Learn; import Give.Console; public int main(){return 126;}')
    run("run", app, fails=b"exit status from 0 to 125")
    app.write_text('namespace Learn; public int main(){Console.WriteLine("test");return 0;}')
    run("check", app, fails=b"Console")
    # Keep typed failures distinct from status codes, parsing errors and
    # unexpected or missing output, even if the process would return 1.
    tests = work / (app.name + ".tests.json")
    app.write_text('namespace Learn; import Give.Console; public int main(int n){'
                   'Console.WriteLine("starting");Console.WriteLine(FormatInt(4/n));return 1;}')
    fault = {"input": "0", "stdout": "starting\n", "failure": "DivisionByZero"}
    success = {"input": "2", "stdout": "starting\n2\n", "exit": 1}

    def expect(*cases, fails=None):
        tests.write_text(json.dumps({"schema": "give.tests.v1", "cases": cases}))
        return run("test", app, fails=fails)

    require(b"2 console cases" in expect(success, fault), "status and fault")
    expect(fault | {"stdout": ""}, fails=b"Expected output")
    expect(fault | {"failure": "Overflow"}, fails=b"Expected Overflow, got DivisionByZero")
    expect(fault | {"failure": "Other"}, fails=b"Unknown failure")
    expect(fault | {"exit": 1}, fails=b"Invalid console test")
    expect(fault | {"input": "2"}, fails=b"Expected DivisionByZero, got exit 1")
    expect({"input": "0", "stdout": "starting\n", "exit": 1}, fails=b"Console case 1 failed")
    expect(fault | {"input": "x", "failure": "InvalidValue"}, fails=b"Expected a signed decimal int")
    app.write_text('namespace Learn; import Give.Console; public int main(){return 126;}')
    expect({"input": "", "stdout": "", "failure": "InvalidValue"}, fails=b"exit status from 0 to 125")
    app.write_text('namespace Learn; import Give.Console; public int main(string raw){'
                   'Console.WriteLine(FormatInt(ByteAt(Unhex(raw),0)));return 0;}')
    require(b"3 console cases" in expect(
        {"input": "FF", "stdout": "255\n", "exit": 0},
        {"input": "", "stdout": "", "failure": "InvalidValue"},
        {"input": "G", "stdout": "", "failure": "InvalidValue"}), "byte operation failures")
    app.write_text('namespace Learn; import Give.Console; public int main(string raw){'
                   'Console.WriteLine(FormatInt(CodePointAt(raw,0)));return 0;}')
    require(b"2 console cases" in expect(
        {"input": "🎸", "stdout": "127928\n", "exit": 0},
        {"input": "", "stdout": "", "failure": "Bounds"}), "scalar position failures")
    print("PASS console order, typed failures, status, partial output, tests, bundle and target rejections")


def text_examples(work, run):
    lesson = ROOT / "examples/learn"
    for name in ("GuestList", "TextSize", "LastScalar"):
        plan = work / (name + ".json")
        plan.write_bytes(run("plan", lesson / (name + ".gv")))
    subprocess.run(["node", ROOT / "Experiments/DeveloperPreview/text.cjs", work],
                   cwd=work, check=True, timeout=30)

    # A type-correct edit uses a UTF-16 length as a scalar index. Observe
    # exactly where it fails. A byte array in that position fails at binding.
    last = lesson / "LastScalar.gv"
    app = work / last.name
    shutil.copyfile(lesson / (last.name + ".json"), work / (last.name + ".json"))
    source = last.read_text(encoding="utf-8")
    data = "A🎸".encode("utf-8")
    app.write_text(source.replace("CodePointCount(message)", "Length(message)"), encoding="utf-8")
    require(json.loads(run("run", app, "-", data=b"A")) == "A", "ASCII hides the wrong index")
    trace = json.loads(run("trace", app, "-", data=data))
    first = next(e for e in trace["events"] if e["phase"] == "fault")
    require((first["operation"], first["value"]) == ("CodePointAt", "Bounds"), first)
    app.write_text(source.replace("CodePointAt(message,", "CodePointAt(Utf8(message),"), encoding="utf-8")
    run("check", app, fails=b"MS5108")
    app.write_text(source, encoding="utf-8")
    require(json.loads(run("run", app, "-", data=data)) == "🎸", "repaired last scalar")
    print("PASS UTF-16 and scalar positions, runtime bounds, wrong type and repair")


def editable_models(work, run):
    # The assembly is independently written. Only the comparison side needs source.
    lesson = ROOT / "examples/learn/GuestList.gasm"
    encoded, plan = work / "guest list.gmb", work / "guest list.json"
    run("model", "owned", lesson, encoded)
    run("model", "owned", encoded, plan)
    require(plan.read_bytes() == run("package", lesson.with_suffix(".gv")).rstrip(b"\r\n"), "guest plan")
    request = dict(id="g", entry="Invitations.main", args=["  Lin \n Ada\nLin"])
    reply = json.loads(run("serve", plan, "--checked", data=json.dumps(request).encode()))
    require(reply == dict(id="g", value="Ada\nLin", failure=None, calls=[], publication=None), reply)

    source = ROOT / "examples/invoice/Invoice.gv"
    app = work / "invoice.source.json"
    app.write_bytes(run("plan", source))
    run("model", "text", app, "invoice.gasm")
    run("model", "text", "invoice.gasm", "invoice.gmb")
    run("model", "text", "invoice.gmb", "invoice.json")
    require((work / "invoice.json").read_bytes() == app.read_bytes().rstrip(b"\r\n"), "invoice plan")
    require(run("run-plan", "invoice.json", "-", data=b"3") == b"Invoice 375 cents\n", "converted invoice")
    for prior in ("numeric", "owned"):
        run("model", prior, app, "unsupported.gmb", fails=b"text profile")
    require(not (work / "unsupported.gmb").exists(), "unsupported conversion left output")
    if os.name == "posix":
        link = work / "dangling.gmb"
        target = work / "missing.gmb"
        link.symlink_to(target)
        run("model", "owned", lesson, link, fails=b"already exists")
        require(link.is_symlink() and not target.exists(), "output followed or replaced a symlink")
    print("PASS model tool, direct guest list, fresh source and invoice, serving, stdout and rejection")


def key_bundles(work, run):
    source = work / "Pick.gv"
    plain = (b"namespace Pick;\nprivate record BinId { int number; }\n"
             b"public int main(int n) { int bin = n; return bin; }\n")
    source.write_bytes(plain)
    (work / "Pick.gv.json").write_bytes(b'{"schema":"give.project.v3","source":"Pick.gv"}')
    (work / "Pick.gv.tests.json").write_bytes(
        b'{"schema":"give.tests.v1","cases":[{"input":"7","value":"7"}]}')
    archive = work / "pick.zip"
    run("bundle", source, archive)
    run("verify", archive)
    with ZipFile(archive) as saved:
        plan = saved.read("plan.json")

    refusal = b"GV2131: Use a scoped module for field equality. Source bundles cannot carry this declaration."
    for clause in (b"equality(number);", b"equality(number); ordinal(number);"):
        changed = plain.replace(b"int number;", b"int number; " + clause)
        source.write_bytes(changed)
        require(run("plan", source) == plan, "Dormant declaration changed the executable")
        rejected = work / "rejected.zip"
        run("bundle", source, rejected, fails=refusal)
        require(not rejected.exists(), "Published a bundle with a dormant key declaration")

        # Keep the original plan, schema and ZIP metadata. Refresh the source
        # digest so verification reaches the compiler's source-profile check.
        revised = work / "revised.zip"
        with ZipFile(archive) as saved, ZipFile(revised, "w") as edited:
            for entry in saved.infolist():
                data = saved.read(entry)
                if entry.filename == source.name:
                    data = changed
                elif entry.filename == "bundle.json":
                    data = data.replace(hashlib.sha256(plain).hexdigest().encode(),
                                        hashlib.sha256(changed).hexdigest().encode())
                edited.writestr(entry, data)
        require(not run("verify", revised, fails=refusal), "Reported success for a rejected source")
    print("PASS source bundles reject dormant equality and ordinal declarations on creation and verification")


def check(work):
    def run(*args, data=b"", fails=None, status=0):
        result = subprocess.run([GIVE, *map(str, args)], cwd=work, capture_output=True, input=data, timeout=150)
        if fails is None or status:
            require(result.returncode == status, (args, result.returncode, result.stderr))
        if fails is None and status:
            require(not result.stderr, (args, result.stderr))
        if fails is not None:
            require(result.returncode != 0 and fails in result.stderr and b"Traceback" not in result.stderr,
                    (args, result.returncode, result.stderr))
        return result.stdout

    for option in ("help", "--help", "-h"):
        public = subprocess.run([GIVE, option], cwd=work, capture_output=True, timeout=5)
        require(public.returncode == 0 and not public.stderr and b"./give new my-shop" in public.stdout and
                b"give publish PLAN.json" in public.stdout and b"give explain-plan" in public.stdout and
                b"give model numeric|owned" in public.stdout,
                (option, public.stderr))
    require(not run("missing-command", fails=b"give new NEW_DIRECTORY"), "Unexpected usage on stdout")

    directory = work / "Print shop"
    source = directory / "Booklet.gv"
    run("new", directory)
    run("new", directory, fails=b"exists")
    require(b"PASS" in run("check", source), "type checking")
    run("compile", "--target", "cil,wasm", source, work / "compiled")
    for name in ("GiveNumeric.dll", "GiveNumeric.wasm", "api.json"):
        require((work / "compiled" / name).is_file(), name)
    generated = json.loads(run("explain-build", source))
    model = work / "booklet.plan.json"
    model.write_bytes(run("plan", source))
    require(generated == json.loads(run("explain-plan", model)), "source and standalone lowering differ")
    api = json.loads((work / "compiled/api.json").read_bytes())
    require(generated["api"] == api and generated["targets"] == ["cil", "wasm"] and
            generated["strategy"] == "checked-numeric" and generated["numeric"]["expansionLimit"] == 4096 and
            generated["assemblyBytes"] == (work / "compiled/GiveNumeric.dll").stat().st_size and
            generated["wasmBytes"] == (work / "compiled/GiveNumeric.wasm").stat().st_size,
            "inspection must describe published bytes")
    probe = work / "Bounded.gv"
    (work / "Bounded.gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": probe.name}))
    probe.write_text("long main(long n){return Require(n>=0 && n<=(Widen(1)<<32)-1,n);}")
    bounded = json.loads(run("explain-build", probe))["numeric"]
    require(bounded["readySlots"] == [] and bounded["inputCells"] == 1 and bounded["scratchCells"] == 1 and
            bounded["intervalTests"] == bounded["directComparisons"] == 1 and
            bounded["failureExits"] == [{"status": 4, "sites": 1}] and
            any(x["value"] == "4294967295" for x in bounded["closedExpressions"]), bounded)
    probe.write_text("long main(long n){var x=10/n; var y=if(n>0){x}else{0}; return y+x;}")
    model.write_bytes(run("plan", probe))
    reused = json.loads(run("explain-plan", model))["numeric"]
    steps = json.loads(model.read_bytes())["body"]["exports"][0]["plan"]["steps"]
    cached = [steps[i - 1]["activity"]["name"] for i in reused["readySlots"]]
    require(cached == ["Div"], reused)
    probe.write_text("int main(text value){return Length(value);}")
    require(not run("explain-build", probe, fails=b"GV3010"), "unsupported target inspection")
    print("PASS source and standalone lowering, artifact identity, interval and reuse decisions")
    require(b"9 cases" in run("test", source), "test count")
    require(json.loads(run("run", source, "-", data=b"14")) == "48", "result")
    inspection = run("inspect", source, "-", data=b"14")
    for match in (b"when %17", b"unused in this execution", b"wait for success of %10", b"value 48"):
        require(match in inspection, inspection)
    rejected = run("inspect", source, "-", data=b"0")
    require(b"Require(" in rejected and b"fault Contract" in rejected, rejected)
    trace = json.loads(run("trace", source, "-", data=b"0"))
    first = next(e for e in trace["events"] if e["phase"] == "fault")
    require((first["operation"], first["value"], first["line"]) == ("Require", "Contract", 18), first)

    console(work, run)
    text_examples(work, run)
    editable_models(work, run)
    key_bundles(work, run)

    # A second consumer imports a scoped library into an ordinary collection
    # pipeline. A malformed fourth active row must stay outside the prefix.
    source_dir = ROOT / "examples/print"
    module = work / "press.json"
    module.write_bytes(run("pack", "Print.Press", source_dir / "Press.gv"))
    pin = hashlib.sha256(module.read_bytes()).hexdigest()
    dispatch = work / "dispatch.json"
    dispatch.write_bytes(run("link", module, pin, source_dir / "Dispatch.gv"))
    queue = source_dir / "queue.txt"
    run("compile-plan", "--target", "cil", dispatch, work / "compiled-queue")
    require((work / "compiled-queue/RecordPipeline.dll").is_file(), "queue library")
    queue_build = json.loads(run("explain-plan", dispatch))
    require(queue_build["strategy"] == "record-pipeline" and queue_build["targets"] == ["cil"] and
            queue_build["api"] == json.loads((work / "compiled-queue/api.json").read_bytes()), queue_build)
    frames = ROOT / "Benchmarks/Discovery/Frames.gv.json"
    run("compile", "--target", "cil", frames, work / "compiled-frames")
    frame_build = json.loads(run("explain-build", frames))
    require(frame_build["strategy"] == "segment-pipeline" and frame_build["targets"] == ["cil"] and
            frame_build["api"] == json.loads((work / "compiled-frames/api.json").read_bytes()) and
            frame_build["assemblyBytes"] == (work / "compiled-frames/SegmentPipeline.dll").stat().st_size,
            frame_build)
    require(json.loads(run("run-plan", dispatch, queue, 4)) == ["450"], "global prefix")
    run("run-plan", dispatch, "-", 4, data=b"500\nbad\n", fails=b"At byte 4")
    for mode in ([], ["--wasm"]):
        result = subprocess.check_output(["node", ROOT / "Experiments/PipelineJS/run.cjs",
                                          *mode, dispatch, queue], cwd=work, timeout=15)
        require(json.loads(result) == ["450"], "independent pipeline")
    print("PASS scoped pipeline, global prefix, demanded malformed row, JS and Wasm stages")

    archive = work / "quote.zip"
    run("bundle", source, archive)
    other = work / "copy"
    shutil.copytree(directory, other)
    run("bundle", other / source.name, other / "quote.zip")
    require(archive.read_bytes() == (other / "quote.zip").read_bytes(), "bundle depends on path")
    run("bundle", source, archive, fails=b"exists")
    shutil.rmtree(directory)
    run("verify", archive)
    with ZipFile(archive) as output:
        plan = output.read("plan.json")
        (work / "plan.json").write_bytes(plan)
        tests = output.read("Booklet.gv.tests.json")
    require(json.loads(run("run-plan", "plan.json", "-", data=b"5")) == "24", "moved plan")
    subprocess.run(["node", ROOT / "Experiments/DeveloperPreview/independent.cjs", work / "plan.json"],
                   cwd=work, input=tests, check=True)

    bad = work / "bad.zip"
    bad.write_bytes(archive.read_bytes().replace(b"Sheet", b"sheet", 1))
    run("verify", bad, fails=b"CRC")
    with ZipFile(archive) as good, ZipFile(bad, "w") as broken:
        for name in good.namelist():
            data = good.read(name)
            broken.writestr(name, data if name != "plan.json" else data + b" ")
    run("verify", bad, fails=b"hashes")
    changed = other / source.name
    changed.write_text(changed.read_text().replace("pages, 12", "pages, 10"))
    run("bundle", changed, work / "stale.zip", fails=b"Case 1")
    require(not (work / "stale.zip").exists(), "published failing tests")
    cases = other / "Booklet.gv.tests.json"
    cases.write_text('{"schema":"give.tests.v1","cases":[],"cases":[]}')
    run("test", changed, fails=b"Duplicate JSON key")
    if os.name == "posix":
        cases.unlink()
        cases.symlink_to(other / "Booklet.gv")
        run("test", changed, fails=b"regular file")
    print("PASS new app, check, build, test, run, inspect, trace, reproducible bundle, moved plan and rejections")


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="Give preview ") as folder:
        check(Path(folder))
