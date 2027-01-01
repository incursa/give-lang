# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise relocated Give HTTP deployments using only loopback and offline builds."""
import argparse
from contextlib import contextmanager
from hashlib import sha256
from http.client import HTTPConnection
import json
from pathlib import Path
import re
import runpy
from select import select
import shutil
import subprocess
import sys
from tempfile import mkdtemp

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
LEARN = ROOT / "examples/learn"
LIB = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
FILES = {"GiveHttp.dll", "GiveHttp.deps.json", "GiveHttp.runtimeconfig.json", "GiveNumeric.dll", "api.json"}


def require(test, detail):
    if not test:
        raise AssertionError(detail)


def run(*args, data=b"", reject=False):
    proc = subprocess.run(args, input=data, capture_output=True, cwd=ROOT, timeout=150)
    require((proc.returncode == 0 if not reject else proc.returncode > 0 and not proc.stdout and proc.stderr),
            (args, proc.returncode, proc.stdout[-500:], proc.stderr[-1400:]))
    return proc.stderr if reject else proc.stdout


def compiler(*args):
    return run("dotnet", LIB, *args)


@contextmanager
def serving(folder):
    # Only the deployment moves. Its working directory contains no projects.
    with (folder.parent / "server.log").open("ab") as log:
        process = subprocess.Popen(["dotnet", folder / "GiveHttp.dll", "--port", "0"],
                                   stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=log, cwd=folder.parent)
        try:
            require(select([process.stdout], [], [], 20)[0], "No HTTP startup line")
            line = process.stdout.readline().decode().strip()
            match = re.fullmatch(r"Listening on http://127\.0\.0\.1:(\d+)", line)
            require(match and 0 < int(match[1]) <= 65535, (folder, line))
            client = HTTPConnection("127.0.0.1", int(match[1]), timeout=10)
            try:
                yield client
                require(process.poll() is None, "Unexpected host exit")
            finally:
                client.close()
        finally:
            if process.poll() is None:
                process.terminate()
            try:
                process.wait(timeout=15)
            except subprocess.TimeoutExpired:
                process.kill()
                process.wait()
                raise
            finally:
                process.stdout.close()
        require(process.returncode == 0, ("shutdown", process.returncode))


def request(client, body=None, path="/run", status=200, media="application/json", **headers):
    client.request("GET" if body is None else "POST", path, body,
                   headers={"Content-Type": media, **headers})
    with client.getresponse() as response:
        raw = response.read()
        require(response.status == status, (path, response.status, status, raw[:250]))
        return json.loads(raw) if status in (200, 422) else None


def protocol(client):
    require(request(client, path="/health") == {"status": "ok"}, "Health check")
    request(client, status=405)
    request(client, path="/source", status=404)
    for bad in (b"", b"null", b"[]", b"{}", b'{"Input":0}', b'{"input":true}', b'{"input":1.0}',
                b'{"input":1e0}', b'{"input":"0"}', b'{"input":2147483648}', b'{"input":-2147483649}',
                b'{"input":0,"input":2}', br'{"input":0,"in\u0070ut":2}', b'{"input":0,"entry":1}',
                b'{"input":0,"source":"A.gv"}', b'{"input":0}{}', b'{"input":"\xff"}'):
        request(client, bad, status=400)
    good = b'{"input":13}'
    request(client, good, path="/run?entry=main", status=400)
    request(client, good, media="text/plain", status=415)
    request(client, good, media="application/json; charset=utf-16", status=415)
    request(client, good, status=415, **{"Content-Encoding": "gzip"})
    request(client, good.ljust(65537), status=413)


def outcome(name, n, offset=1600):
    if name == "Bench":
        if n < 0:
            return "Contract"
        value = n * 254
    elif name in ("Reading", "Difference"):
        top = 9 * n + (offset if name == "Reading" else 0)
        value = (abs(top) // 5) * (-1 if top < 0 else 1)
    else:
        if n < 0:
            return "Contract"
        sheets = (n + 11) // 12
        if name == "SheetCount":
            return sheets
        value = 80 * sheets
    if not -(1 << 31) <= value < 1 << 31:
        return "Overflow"
    return sheets if name == "Serial/SheetCount" else value


def replay_examples(source, caller, plan_digest, *, units=False):
    # Run the saved files separately before launching HTTP. An editor
    # recording observes a scalar computation, never a service request.
    replies = {}
    for n in ((-1, 8454661, 12) if units else (-1, 322122541, 13)):
        raw = run("dotnet", LIB, "linked-source-trace", source, caller, "-", data=str(n).encode())
        trace = json.loads(raw)
        require(trace["schema"] == "give.linked-trace.v2" and trace["input"] == str(n) and
                trace["planSha256"] == plan_digest and trace["moduleSha256"] is None and
                trace["sourceSha256"] == sha256(caller.read_bytes()).hexdigest() and
                trace["librarySha256"] == sha256(source.read_bytes()).hexdigest() and
                not trace["truncated"] and not trace["activationTruncated"], (caller, n))
        if units and n == 8454661:
            fault = next(e for e in trace["events"] if e["phase"] == "fault")
            require(fault["operation"] == "Mul" and
                    [(s["document"], s["line"], s["column"]) for s in trace["origins"][fault["slot"] - 1]]
                    == [(0, 6, 12), (1, 11, 12)], fault)
        if trace["failure"] is None:
            replies[n] = {"success": True, "result": int(trace["output"])}
        else:
            require(trace["output"] is None, "Fault returned a value")
            replies[n] = {"success": False, "failure": trace["failure"]}
    return replies


def check_service(app, name, numbers, offset, recordings):
    require(set(recordings).issubset(numbers), name)
    with serving(app) as client:
        if name == "Reading" and offset == 1600:
            protocol(client)
        for n in numbers:
            want = outcome(name, n, offset)
            payload = json.dumps({"input": n}).encode()
            if n == 13:
                payload = payload.ljust(65536)
            if isinstance(want, int):
                reply = request(client, payload)
                require(reply == {"success": True, "result": want} and reply["success"] is True
                        and type(reply["result"]) is int, (name, n, reply, want))
            else:
                reply = request(client, payload, status=422)
                require(reply == {"success": False, "failure": want} and reply["success"] is False,
                        (name, n, reply, want))
            if n in recordings:
                require(reply == recordings[n], (name, n, reply, recordings[n]))


def checked(batch, path, name, numbers, offset):
    responses = run("dotnet", batch, path, data="".join(f"{n}\n" for n in numbers).encode())
    expected = []
    for n in numbers:
        want = outcome(name, n, offset)
        expected.append("1,0" if want == "Overflow" else "4,0" if want == "Contract" else f"0,{want}")
    require(responses.decode().splitlines() == expected, (name, responses[:500], expected))


def deploy(folder, name, source, caller, module, use_source, batch, offset=1600):
    # Use both public CLI forms. For remaining input variants reuse its compiler.
    out = folder / "new deployments" / (name + str(offset))
    direct = ["--source", source]
    pinned = ["--module", module, sha256(module.read_bytes()).hexdigest()]
    binding = direct if use_source else pinned
    wrapper = name in ("Reading", "Difference", "SheetCount") and offset == 1600
    command = [ROOT / "give", "publish-http"] if wrapper else [sys.executable, "-IB", HERE / "publish.py"]
    run(*command, *binding, caller, out)
    require({f.name for f in out.iterdir()} == FILES, out)
    api = json.loads((out / "api.json").read_bytes())
    plan = compiler("link", *pinned[1:], caller)
    require(plan == compiler("http-plan", *direct, caller) == compiler("http-plan", *pinned, caller), name)
    require(api["planSha256"] == sha256(plan).hexdigest() and
            api["assemblySha256"] == sha256((out / "GiveNumeric.dll").read_bytes()).hexdigest(), api)
    require(api["input"] == api["output"] == "int" and api["leaves"] == ["int"], api)
    saved = folder / f"checked-{name.replace('/', '-')}-{offset}.json"
    saved.write_bytes(plan)
    require(json.loads(compiler("explain-plan", saved))["api"] == api, "Numeric API differs")
    numbers = []
    if offset == 1600:
        for case in json.loads(Path(str(caller) + ".tests.json").read_bytes())["cases"]:
            n = int(case["input"])
            want = outcome(name, n)
            require(case == {"input": str(n), **({"value": str(want)} if isinstance(want, int)
                                                   else {"failure": want})}, (name, case, want))
            numbers.append(n)
    numbers += [-(1 << 31), -179, -1, 0, 322122540, 322122541, 13, (1 << 31)-1, 13]
    checked(batch, saved, name, numbers, offset)
    moved = folder / "standalone" / f"{name.replace('/', '-')}-{offset}"
    moved.parent.mkdir(exist_ok=True)
    out.rename(moved)
    check_service(moved, name, numbers, offset, replay_examples(source, caller, api["planSha256"], units=name == "Bench"))
    label = f"{name} offset {offset}" if name == "Reading" else name
    print(f"PASS {label}, {len(numbers)} checked and HTTP replies, plan {api['planSha256'][:12]}")
    return json.loads(plan)["body"]["exports"][0]["plan"]


def refusals(work, source, reading, module, edited):
    driver = [sys.executable, "-IB", HERE / "publish.py"]
    absent = work / "never created" / "output"
    pin = sha256(module.read_bytes()).hexdigest()
    new_pin = sha256(edited.read_bytes()).hexdigest()
    require(pin != new_pin, "Edit must change the pin")

    def reject(*args, reason=None):
        error = run(*driver, *args, absent, reject=True)
        require(not absent.parent.exists() and (not reason or reason in error), (args, error))

    reject("--module", module, new_pin, reading)
    reject("--module", edited, pin, reading)
    reject("--source", source, "--module", module, pin, reading)
    reject("--source", LEARN / "ConsoleLibrary/Steps.gv", LEARN / "ConsoleLibrary/Ask.gv")
    reject("--source", LEARN / "LabelStudio/Sheets.gv", reading)
    reject("--source", source, LEARN / "LabelStudio/SheetCount.gv")

    caller = work / "Bad.gv"
    manifest = Path(str(caller) + ".json")
    caller.write_bytes(reading.read_bytes())
    reject("--source", source, caller)
    manifest.write_text('{"schema":"give.project.v3","source":"Bad.gv"}')
    for body in ("public long main(int n) { return Widen(n); }",
                 "public int main(long n) { return Narrow(n); }",
                 "public record Box { int n; } public int main(Box b) { return b.n; }",
                 "public int main(int n, int m) { return n + m; }",
                 "read int Read(int n); public int main(int n) { return Read(n); }"):
        caller.write_text("namespace Bad;\nimport ThermalUnits;\n" + body)
        reject("--module", module, pin, caller)
    # A read hidden behind an unused declaration still excludes this library.
    extra = work / source.name
    extra.write_text(source.read_text().replace("namespace ThermalUnits;", "namespace ThermalUnits;\nread int Read(int n);"))
    reject("--source", extra, reading, reason=b"GV2129")
    extra.write_bytes(source.read_bytes())
    Path(str(extra) + ".json").write_text("{}")
    reject("--source", extra, reading)
    folder = work / "standalone/Reading-1600"
    before = {p.name: p.read_bytes() for p in folder.iterdir()}
    run(*driver, "--source", source, reading, folder, reject=True)
    require(before == {p.name: p.read_bytes() for p in folder.iterdir()}, "Replaced existing deployment")
    run("dotnet", folder / "GiveHttp.dll", "--port", "65536", reject=True)
    run("dotnet", folder / "GiveHttp.dll", "--source", source, reject=True)
    print("PASS stale pins, invalid projects, effects, signatures, existing destination and startup options")


def pack(source, namespace, dest):
    dest.write_bytes(compiler("pack", namespace, source))
    return dest


def length_lesson():
    # Test the code a reader copies from the guide, including its predictions.
    lesson = (LEARN / "Units.md").read_text(encoding="utf-8")
    library, caller = re.findall(r"^```gv\n(.*?)^```$", lesson, re.M | re.S)
    (cases,) = re.findall(r"^```json\n(.*?)^```$", lesson, re.M | re.S)
    return library, caller, cases


def lengths(work, batch):
    library, caller, cases = length_lesson()
    source, main = work / "Library copy/Main.gv", work / "Caller copy/Main.gv"
    for file, body in ((source, library), (main, caller)):
        file.parent.mkdir()
        file.write_text(body, encoding="utf-8")
        file.with_suffix(".gv.json").write_text('{"schema":"give.project.v3","source":"Main.gv"}')
    main.with_suffix(".gv.tests.json").write_text(cases)
    module = pack(source, "Length", work / "length.json")
    pin = sha256(module.read_bytes()).hexdigest()
    saved = run(ROOT / "give", "test", "--package", "--entry", "Bench.main", "--module", module, pin, main)
    require(b"6 cases, checked and prepared" in saved, saved)
    deploy(work, "Bench", source, main, module, True, batch)
    digest = sha256((work / "checked-Bench-1600.json").read_bytes()).hexdigest()
    require(digest == "78343e1ff5fbaa4db484c932a4bd0f2e3ad068ac478d30627cd4d89a3a5d1bf4", digest)
    source.write_text(library.replace("    return", "\n    return"))
    trace = json.loads(run("dotnet", LIB, "linked-source-trace", source, main, "-", data=b"8454661\n"))
    require(trace["failure"] == "Overflow" and trace["planSha256"] == digest and
            trace["origins"][-1][-1]["line"] == 12 and
            trace["librarySha256"] == sha256(source.read_bytes()).hexdigest() != sha256(library.encode()).hexdigest(),
            "A moved multiplication needs fresh source identity")

    refused = work / "no deployment" / "app"

    def reject(role, path, reason):
        error = run(sys.executable, "-IB", HERE / "publish.py", "--source", source, main, refused, reject=True)
        require(not refused.parent.exists() and f"{role} {path}{reason}".encode() in error, error)

    source.write_text(library)
    for change, location in [
        (caller.replace("Inches(n)", "Millimetres(n)"), "(6,21): error MS3058"),
        (caller.replace("import Length;", "// 📐 import Other.Length;\nimport Other . Length ;").replace("\n", "\r\n"),
         "(3,8): error GV4001"),
        (caller.replace("int main", "long main").replace("ToTenths(Inches(n))", "Widen(n)"),
         "(4,13): error MS5299"),
    ]:
        main.write_text(change, encoding="utf-8")
        reject("Caller", main, location)
    main.write_text(caller)
    source.write_text(library.replace("= 254;", "= ;"))
    reject("Library", source, "(6,35): error MS2004")
    source.write_text("namespace Length;\nimport Missing;\npublic int Pick(int x) { return x; }\n")
    reject("Library", source, "(2,8): error GV4001")
    source.write_text(library)
    for file, role in ((source, "Library"), (main, "Caller")):
        project = file.with_suffix(".gv.json")
        original = project.read_bytes()
        project.write_text('{"schema":"give.project.v3","source":"Other.gv"}')
        reject(role, project, ": Expected")
        project.write_bytes(original)
    require(sha256(compiler("http-plan", "--source", source, main)).hexdigest() == digest, "Saved repair")
    print("PASS units lesson, identical basenames, projects, direct import, ports, repair and moved site")


def temperatures(work, batch):
    thermal = LEARN / "Temperature"
    heat = thermal / "ThermalUnits.gv"
    units = pack(heat, "ThermalUnits", work / "units.json")
    reading = thermal / "Reading.gv"
    deploy(work, "Reading", heat, reading, units, True, batch)
    deploy(work, "Difference", heat, thermal / "Difference.gv", units, False, batch)
    change_offset(work, batch, heat, reading, units)


def change_offset(work, batch, heat, reading, units):
    changed = work / "edited source" / heat.name
    changed.parent.mkdir(exist_ok=True)
    changed.write_text(heat.read_text().replace("1600L", "1605L"))
    # Source selection can omit the library project. The pack command
    # requires its v3 sibling, so carry that file over before sealing.
    raw = compiler("http-plan", "--source", changed, reading)
    shutil.copyfile(heat.with_suffix(".gv.json"), changed.with_suffix(".gv.json"))
    edited = pack(changed, "ThermalUnits", work / "edited.json")
    require(raw == compiler("http-plan", "--source", changed, reading), "Optional library project changed the plan")
    refusals(work, heat, reading, units, edited)
    deploy(work, "Reading", changed, reading, edited, False, batch, offset=1605)


def source_project(work, studio, sheet_pin, published):
    # Keep the caller and the library text fixed. Dropping a valid, optional
    # project must preserve the executable and the exact wire responses.
    command = [ROOT / "give", "publish-http"]
    caller = studio / "SheetCount.gv"
    copy = work / "helper only" / "Sheets.gv"
    copy.parent.mkdir()
    shutil.copyfile(studio / copy.name, copy)
    out = work / "published without helper manifest"
    run(*command, "--source", copy, caller, out)
    require({p.name for p in out.iterdir()} == FILES and
            all((out / name).read_bytes() == (published / name).read_bytes()
                for name in ("GiveNumeric.dll", "api.json")), "Changed optional project")
    digest = json.loads((out / "api.json").read_bytes())["planSha256"]
    check_service(out, "SheetCount", [-1, 322122541, 13], 1600, replay_examples(copy, caller, digest))
    copy.with_suffix(".gv.json").write_text('{"schema":"give.project.v3","source":"Other.gv"}')
    rejected = work / "refused label service"
    run(*command, "--source", copy, caller, rejected, reject=True)
    require(not rejected.exists(), "Malformed helper project published files")
    run(*command, "--module", sheet_pin, "0" * 64, caller, rejected, reject=True)
    require(not rejected.exists(), "Stale sheet library pin published files")
    print("PASS public Label Studio command with optional project, mismatched project and stale pin")


def labels(work, batch):
    studio = LEARN / "LabelStudio"
    sheets = studio / "Sheets.gv"
    sheet_pin = pack(sheets, "Studio.Sheets", work / "sheets.json")
    price, count, serial = [deploy(work, name, sheets, studio / (name + ".gv"), sheet_pin,
                                   name == "SheetCount", batch)
                            for name in ("PrintCost", "SheetCount", "Serial/SheetCount")]
    require(price["steps"] == count["steps"] == serial["steps"][:22] and len(serial["steps"]) == 23,
            "Only the selected projection and explicit completion may vary")
    for plan, result in ((price, 22), (count, 20), (serial, 23)):
        require(plan["result"] == result and plan["roots"] == [result], plan["roots"])
    copy = serial["steps"][-1]["activity"]
    require(copy["name"] == "Copy" and copy["inputs"] == [20] and copy["after"] == [20, 22], copy)
    print("PASS different roots and serial completion across the same price and count operations")
    source_project(work, studio, sheet_pin, work / "standalone/SheetCount-1600")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--batch", type=Path, default=ROOT / "Experiments/NumericHost/bin/Release/net10.0/GiveApp.dll")
    args = parser.parse_args()
    if not args.batch.is_file() or not LIB.is_file():
        parser.error("Build Experiments/Library and Experiments/NumericHost in Release first.")
    folder = Path(mkdtemp(prefix="Give HTTP "))
    try:
        temperatures(folder, args.batch.resolve())
        labels(folder, args.batch.resolve())
        lengths(folder, args.batch.resolve())
        runpy.run_path(str(HERE / "task_checks.py"))["check"](folder, folder / "standalone/PrintCost-1600")
    except BaseException:
        print("Inspect failed HTTP check in", folder, file=sys.stderr)
        raise
    else:
        shutil.rmtree(folder)
