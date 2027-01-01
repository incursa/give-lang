# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Cross-version checks using only public files, commands and a tiny independent writer."""
from hashlib import sha256
import json
from pathlib import Path
import subprocess
import sys
from tempfile import TemporaryDirectory
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
GIVE = ROOT / "give"
PREVIEW = ROOT / "Experiments/DeveloperPreview/tools.py"
LIBRARY = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
RUNNER = ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll"
MODEL = ROOT / "Experiments/ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"
OLD = "--legacy-text"


def require(ok, context):
    if not ok:
        raise AssertionError(context)


def run(*args, data=b"", reject=None):
    p = subprocess.run(args, cwd=ROOT, capture_output=True, input=data, timeout=120)
    if reject:
        good = p.returncode == 1 and reject.encode() in p.stderr and not p.stdout
    else:
        good = p.returncode == 0 and not p.stderr
    require(good, (args, p.returncode, p.stdout[:120], p.stderr[:512]))
    return p.stdout


def source(work, name, code, cases=None):
    path = work / (name + ".gv")
    path.write_text(code, encoding="utf-8")
    path.with_suffix(".gv.json").write_text(json.dumps({"schema": "give.project.v3", "source": path.name}))
    if cases:
        path.with_suffix(".gv.tests.json").write_text(json.dumps({"schema": "give.tests.v1", "cases": cases}))
    return path


def words_bytes(value):
    """Emit precisely Words.main, without a Give or .NET dependency."""
    def count(n):
        prefix = bytearray()
        while n >= 128:
            prefix.append(128 | (n & 127))
            n >>= 7
        return bytes(prefix) + bytes([n])

    def name(s):
        return bytes([len(s)]) + s.encode("ascii")

    host = name("host.Words.Console.WriteLine")
    text = value.encode("utf-8")
    header = b"GML\0\x04" + bytes(4)  # no records, port descriptors, library parts or routes
    permission = bytes([1]) + host + bytes([1, 3, 0, 2]) + name("stdout") + bytes([0])
    main = bytes([1]) + name("Words.main") + bytes([1, 0, 0, 3])
    literal = bytes([78, 3]) + count(len(text)) + text
    write = bytes([3, 0]) + host + bytes([1, 1])
    return header + permission + main + literal + write + bytes([0, 0, 0, 3, 1, 2])


def direct(work):
    template = "namespace Words; import Give.Console; public int main(){Console.WriteLine(%s);return 0;}"
    for i, message in enumerate(["Hi, 💡!", "", "e\u0301\0\n", "💡" * 32, "x" * 127, "x" * 16384]):
        program = source(work, "Words", template % json.dumps(message))
        compiled = run("dotnet", LIBRARY, "project-plan", program).rstrip(b"\r\n")
        independent = words_bytes(message)
        raw = work / f"word{i}.gmb"
        raw.write_bytes(independent)
        text = work / f"word{i}.gasm"
        restored = work / f"word{i}.json"
        back = work / f"again{i}.gmb"
        run("dotnet", MODEL, "text", raw, text)
        run("dotnet", MODEL, "text", text, restored)
        run("dotnet", MODEL, "text", restored, back)
        require(back.read_bytes() == independent and restored.read_bytes() == compiled, ("four paths", i))
        require(run("dotnet", RUNNER, restored, "-") == message.encode() + b"\n", ("execution", i))
        if i == 0:
            lesson = run("dotnet", LIBRARY, "project-plan", ROOT / "examples/learn/Words.gv")
            require(lesson.rstrip(b"\r\n") == compiled, "Words lesson changed the checked package")
            require(text.read_bytes() == (HERE.parent / "ModelLanguage/examples/Words.gasm").read_bytes(),
                    "Independent bytes do not match the authored listing")
            require(len(independent) == 118, "Words framing")
    bad = work / "bad.gmb"
    destination = work / "unknown.json"
    bad.write_bytes(words_bytes("Hi").replace(b"Hi", b"\xc0\x80"))
    run("dotnet", MODEL, "text", bad, destination, reject="Invalid UTF-8 text at %1")
    require(not destination.exists(), "Rejected conversion created an output")
    print("PASS independent Python writer, Give, GML, assembly and execution including UTF-8 length boundaries")


def bundles(work):
    # Frozen 22deb05 artifacts. Rebuilding the fixture from its original
    # source first proves we are verifying those exact v1 bytes.
    short = HERE / "examples/short/Boxes.gv"
    booklet = ROOT / "examples/print/Booklet.gv"
    original = ROOT / "examples/learn/Boxes.gv"
    for name, program, mode, digest in [
        ("Short", short, [OLD], "9703fb4c22f3128c7bf2eb7bf9f982f17aeac7fbcffe5b84c76c9876e9efb898"),
        ("Booklet", booklet, [], "e070496cd55665165ba00bbcc487525aada7c9b3c1fff798a03cc04835c65c79"),
        ("Original", original, [], None),
    ]:
        archive = work / (name + ".zip")
        run(GIVE, "bundle", *mode, program, archive)
        before = archive.read_bytes()
        if digest:
            require(sha256(before).hexdigest() == digest, ("frozen bundle changed", name))
        with ZipFile(archive) as z:
            require(json.loads(z.read("bundle.json"))["schema"] == ("give.bundle.v1" if digest else "give.bundle.v2"), name)
            plan = work / (name + ".plan.json")
            plan.write_bytes(z.read("plan.json"))
        run(sys.executable, "-B", PREVIEW, "verify", archive)
        require(before == archive.read_bytes(), "Verification changed the archive")
        if name == "Short":
            require(run(GIVE, "run-plan", plan, "-", data=b"7") == b"7 boxes, 42 pencils.\n", "Old console run")
        elif name == "Booklet":
            require(run("dotnet", LIBRARY, "project-plan", OLD, program) == plan.read_bytes(), "Literal-free parity")
        else:
            require(run(GIVE, "run-plan", plan, "-", data=b"7") == b"7 boxes hold 42 pencils.\n", "New console run")
            with ZipFile(archive) as z, ZipFile(work / "future.zip", "w") as changed:
                for item in z.infolist():
                    changed.writestr(item, z.read(item).replace(b"give.bundle.v2", b"give.bundle.v99"))
            run(sys.executable, "-B", PREVIEW, "verify", work / "future.zip", reject="Unsupported bundle version")
    # A definition can need the new checker while the selected result still
    # serializes as v1. The archive identifies its source lowering independently.
    for index, helper in enumerate(['string Unused(){return "' + "x" * 500 + '";}',
                                    'const int LabelSize=CodePointCount("💡");']):
        program = source(work, "Unused", "int main(){return 1;}" + helper, [{"input": "", "value": "1"}])
        archive = work / f"unselected{index}.zip"
        run(sys.executable, "-B", PREVIEW, "bundle", program, archive)
        with ZipFile(archive) as z:
            require(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v2" and
                    json.loads(z.read("plan.json"))["schema"] == "give.scalar.v1", helper[:16])
        run(sys.executable, "-B", PREVIEW, "verify", archive)
    print("PASS frozen short Boxes and literal-free bundles, new original, unused helpers, folded numbers and version rejection")


def size_boundaries(work):
    header = "namespace Edge; import Give.Console; public int main(){Console.WriteLine(FormatInt(1));return 0;}"
    cases = [{"input": "", "stdout": "1\n", "exit": 0}]

    # The source fits under 1 MiB. JSON escapes DEL to six bytes, and
    # three distinct folded definitions each store their own payload.
    def padded(n, extra):
        # Retain real dependencies without evaluating the large branch. The
        # current compiler omits unreferenced private helpers before emission.
        code = header.replace("FormatInt(1)", "if(false){Pad+A+B+Last()}else{FormatInt(1)}")
        code += 'private const string Pad="' + '\x7f' * n + '";'
        code += 'private const string A=Pad;private const string B=Pad;'
        code += 'private string Last(){return "' + 'x' * extra + '";}'
        return source(work, "Padded", code, cases)

    limit = 16 << 20
    reference = run("dotnet", LIBRARY, "project-plan", padded(0, 0))
    require(reference.endswith(b"\n"), "Changed normal plan termination")
    length, tail = divmod(limit - len(reference.rstrip(b"\r\n")), 3 * 6)
    plan = work / "padded.json"
    for delta in (-1, 0, 1):
        program = padded(length - 1, tail + 18 + delta)
        raw = run("dotnet", LIBRARY, "project-plan", program)
        require(len(raw.rstrip(b"\r\n")) == limit + delta and raw.endswith(b"\n"), "Unreadable plan length")
        plan.write_bytes(raw)
        require(run("dotnet", RUNNER, plan, "-") == b"1\n", "Large console plan")
    archive = work / "padded.zip"
    run(sys.executable, "-B", PREVIEW, "bundle", program, archive)
    run(sys.executable, "-B", PREVIEW, "verify", archive)
    with ZipFile(archive) as z:
        require(z.read("plan.json") == raw, "Bundle did not preserve the exact-limit plan")
    above = run("dotnet", LIBRARY, "project-plan", padded(length, tail + 1))
    require(len(above.rstrip(b"\r\n")) == limit + 1, "Escaped plan lost bytes")

    # An older package can be executable and still exceed the v1 ZIP limit.
    # A failed bundle must leave no target file and must not promote itself.
    body = "".join(f"var a{i}=n+1;" for i in range(120)) + "return n;"
    legacy = source(work, "Large", header + "".join(
        f"private int R{i}(int n){{{body}}}" for i in range(88)), cases)
    rejected = work / "oversize.zip"
    p = subprocess.run([sys.executable, "-B", PREVIEW, "bundle", "--rebuild-original", legacy, rejected],
                       cwd=ROOT, capture_output=True, timeout=120)
    require(p.returncode == 1 and b"give.bundle.v1 plan exceeds 3145728 bytes" in p.stderr
            and not rejected.exists(), ("Oversized v1 bundle was published", p.stderr[:128]))
    print("PASS exact 16 MiB console plan and bundle, one byte below and above, v1 refusal before publication")


def imports(work):
    left = source(work, "Left", 'string main(string x){return "e\\u0301" + x;}')
    right = source(work, "Right", 'string main(string x){return x + "💡";}')
    older, newer = work / "old.json", work / "typed.json"
    older.write_bytes(run(GIVE, "plan", OLD, left))
    newer.write_bytes(run(GIVE, "plan", right))
    require(json.loads(older.read_bytes())["schema"] == "give.scalar.v3" and
            json.loads(newer.read_bytes())["schema"] == "give.scalar.v9", "Plan versions")

    def pin(name, path):
        return dict(name=name, plan=path.name, sha256=sha256(path.read_bytes()).hexdigest())

    app, manifest = work / "application.json", work / "parts.json"
    expected = "e\u0301Z💡".encode()
    for index, parts in enumerate([
        [pin("Label.Left", older), pin("Label.Right", newer)],
        [pin("Label.Left", older), {"name": "Label.Right", "source": right.name}],
        [{"name": "Label.Left", "source": left.name}, pin("Label.Right", newer)],
    ]):
        manifest.write_text(json.dumps(dict(schema="give.application.v1", parts=parts, entries=[
            dict(name="Label.Both", calls=["Label.Left", "Label.Right"])])))
        for mode in ([], [OLD]):
            raw = run("dotnet", LIBRARY, "compose", *mode, manifest)
            app.write_bytes(raw)
            linked = json.loads(raw)
            schemas = [p["plan"]["schema"] for p in linked["parts"]]
            require(schemas == ["give.scalar.v9" if index == 2 and not mode else "give.scalar.v3",
                                "give.scalar.v3" if index == 1 and mode else "give.scalar.v9"], schemas)
            require(linked["schema"] == ("give.composition.v3" if "give.scalar.v9" in schemas else "give.composition.v1"),
                    linked["schema"])
            result = run("dotnet", RUNNER, "--run-entry", app, "Label.Both", "-", data=b"Z")
            require(json.loads(result).encode() == expected, ("mixed import", index))
    persisted = app.read_bytes()
    # With an embedded v9 plan, even legacy lowering cannot translate the pinned part.
    service = source(work, "Greeting", "namespace Service; import Label; public string Make(string s){return Both(s);}")
    for mode in ([], [OLD]):
        package = work / ("old-mode.json" if mode else "typed-mode.json")
        package.write_bytes(run("dotnet", LIBRARY, "package", *mode, "--library", app, service))
        require(json.loads(package.read_bytes())["schema"] == "give.entries.v4", "Linked package missing version")
        report = json.loads(run("dotnet", LIBRARY, "inspect-route", package, "Service.Make"))
        require(report["textBytes"] == 4, report)
        compact = package.with_suffix(".gmb")
        run("dotnet", MODEL, "text", package, compact)
        restored = package.with_suffix(".back.json")
        run("dotnet", MODEL, "text", compact, restored)
        require(restored.read_bytes() == package.read_bytes(), "Embedded library changed during round trip")
    require(app.read_bytes() == persisted, "Pinned composition was rewritten")
    newer.write_bytes(run("dotnet", LIBRARY, "project-plan", OLD, right))
    run(GIVE, "compose", manifest, reject="Incorrect plan pin")
    run("dotnet", LIBRARY, "compose", OLD, manifest, reject="Incorrect plan pin")
    print("PASS mixed and pinned plans, old and new source modes, composition, retained library, stale pins")


def versions(work):
    path = source(work, "Dormant", 'int main(){var Unused = "é";return 1;}')
    active = run("dotnet", LIBRARY, "project-plan", path)
    identity = source(work, "Identity", 'int main(){return 1;}')
    require(active == run("dotnet", LIBRARY, "project-plan", identity), "Unused text remained in the executable")
    # Exercise an actual pre-compaction document containing a dormant literal.
    raw = run("dotnet", LIBRARY, "project-plan", "--rebuild-original", path)
    require(b"give.scalar.v9" in raw, "Dropped dormant literal in original layout")
    plan = work / "dormant.json"
    plan.write_bytes(raw)
    require(json.loads(run("dotnet", RUNNER, plan, "-")) == "1", "Dormant value")
    output = work / "unsupported"
    run(GIVE, "compile-plan", "--target", "cil,wasm", plan, output, reject="GV3010")
    require(not output.exists(), "Rejected target published files")
    for bad, error in [
            (raw.replace(b"give.scalar.v9", b"give.scalar.v99"), "give.scalar.v1 through give.scalar.v20"),
            (raw.replace(b"give.scalar.v9", b"give.scalar.v8"), "does not match"),
            (raw.replace(b"monad.computation.v3", b"monad.computation.v99"), "Unsupported computation schema"),
            (raw.replace(b"monad.computation.v3", b"monad.computation.v1"), "schema does not match"),
            (raw.replace(b"\\u00E9", b"\\uDEAD"), "Malformed scalar document"),
            (raw.replace(b"\\u00E9", b"\xfe"), "Invalid UTF-8")]:
        require(bad != raw, "Missing mutation")
        plan.write_bytes(bad)
        run("dotnet", RUNNER, plan, "-", reject=error)
    console = run("dotnet", LIBRARY, "project-plan", ROOT / "examples/learn/Boxes.gv")
    sliced = source(work, "Slice", 'namespace Slice; import Give.Console; '
                    'public int main(int n){Console.WriteLine("A🎸B"[1..n]);return 0;}')
    ranges = run("dotnet", LIBRARY, "project-plan", sliced)
    require(json.loads(ranges)["schema"] == "give.entries.v16", "Missing range entry version")
    plan.write_bytes(ranges)
    require(run("dotnet", RUNNER, plan, "-", data=b"2") == "🎸\n".encode(), "Console text range")
    run("dotnet", LIBRARY, "explain-plan", plan, reject="Entry packages require a host")
    run("dotnet", LIBRARY, "compile-plan", "--target", "cil,wasm", plan, output, reject="Entry packages require a host")
    require(not output.exists(), "Host-only entry published files")
    plan.write_bytes(ranges.replace(b"give.entries.v16", b"give.entries.v15"))
    run("dotnet", RUNNER, plan, "-", data=b"2", reject="Wrong entry package schema")
    # A block schema is understood but cannot label this non-block plan.
    require(b"give.entries.v4" in console, "wrong Boxes schema")
    plan.write_bytes(console.replace(b"give.entries.v4", b"give.entries.v8"))
    run("dotnet", RUNNER, plan, "-", data=b"7", reject="Wrong entry package schema")
    plan.write_bytes(console.replace(b"give.entries.v4", b"give.entries.v99"))
    run("dotnet", RUNNER, plan, "-", data=b"7", reject="Unsupported entry package version")
    run("dotnet", LIBRARY, "compile-plan", "--target", "cil,wasm", plan, output, reject="Unsupported entry package version")
    run("dotnet", MODEL, "text", plan, work / "future.gmb", reject="give.entries.v1 through give.entries.v20")
    require(not (work / "future.gmb").exists(), "Unknown version produced a file")
    path.write_bytes(b'namespace Dormant; public int main(){return 1;} // ' + b'\xc1\x80')
    offset = len(path.read_bytes()) - 2
    run("dotnet", LIBRARY, "project-check", path, reject=f"invalid UTF-8 at byte offset {offset}")
    run("dotnet", LIBRARY, "package", path, reject=f"invalid UTF-8 at byte offset {offset}")
    path.write_bytes(b" " * (2**20 + 1))
    run("dotnet", LIBRARY, "project-plan", path, reject="1048577 bytes, exceeding 1048576")
    print("PASS malformed dormant payloads and source, unsupported schemas, byte limits and numeric rejection")


def templates(work):
    # Write a complete profile-5 definition independently. No record, library
    # or host imports. One public i64 -> text function with three activities.
    header = b"GML\0\x05" + bytes(5)
    body = bytes([1, 14]) + b"Ledger.Balance" + bytes([1, 1, 1, 3, 3])
    literal = bytes([78, 3, 9]) + b"Balance: "
    format_long = bytes([79, 3, 1, 1])
    concat_result = bytes([48, 3, 2, 2, 3, 4, 0])
    direct = header + body + literal + format_long + concat_result
    balance = source(work, "Balance", 'namespace Ledger; public string Balance(long n){return $"Balance: {n}";}')
    expected = run("dotnet", LIBRARY, "package", balance).rstrip(b"\r\n")
    compact, listing, package, replay = [work / f"balance.{s}" for s in ("gmb", "gasm", "json", "again.gmb")]
    compact.write_bytes(direct)
    run("dotnet", MODEL, "format", compact, listing)
    run("dotnet", MODEL, "format", listing, package)
    run("dotnet", MODEL, "format", package, replay)
    require(package.read_bytes() == expected and replay.read_bytes() == direct and
            listing.read_bytes() == (HERE.parent / "ModelLanguage/examples/Balance.gasm").read_bytes(),
            "FormatLong disagrees with independent GML writer or assembly")
    run("dotnet", MODEL, "text", package, work / "old.gmb", reject="format profile")
    require(not (work / "old.gmb").exists(), "Older profile silently accepted i64.format")

    def plan(name, program):
        path = work / (name + ".plan.json")
        path.write_bytes(run("dotnet", LIBRARY, "project-plan", program))
        return path

    repeated = source(work, "Wide", 'string main(long n){return $"{n}, {n}, {n/2}, {n%10}";}')
    selected = source(work, "Chosen", 'string main(long n){return if (n<0){$"{n}"}else{$"{1/n}"};}')
    packing = ROOT / "examples/learn/Packing.gv"
    run("node", HERE / "templates.cjs", plan("Wide", repeated), plan("Chosen", selected), plan("Packing", packing))
    run("dotnet", LIBRARY, "project-plan", OLD, packing, reject="GV2028")
    require(json.loads(run("dotnet", LIBRARY, "project-plan", packing))["schema"] == "give.scalar.v9",
            "Raw syntax alone changed the scalar schema")
    console = source(work, "WideConsole", 'namespace Demo; import Give.Console; '
                     'public int main(long n){Console.WriteLine($"n={n}"); return 0;}',
                     [{"input": "-9223372036854775808", "stdout": "n=-9223372036854775808\n", "exit": 0}])
    hidden = source(work, "Hidden", 'int main(){return 7;} string Private(long n){return $"{n}";}',
                    [{"input": "", "value": "7"}])
    for program in (packing, console, hidden):
        bundle = work / (program.name + ".zip")
        run(sys.executable, PREVIEW, "bundle", program, bundle)
        with ZipFile(bundle) as z:
            require(json.loads(z.read("bundle.json"))["schema"] == "give.bundle.v3", program)
        run(sys.executable, PREVIEW, "verify", bundle)
    print("PASS independent i64 GML, compiled JS parity, guarded failures, raw and interpolated source bundles")


def check(work):
    direct(work)
    bundles(work)
    size_boundaries(work)
    imports(work)
    versions(work)
    templates(work)


if __name__ == "__main__":
    for project in ("Library", "RecordRunner", "ModelLanguage/Tool"):
        run("dotnet", "build", ROOT / "Experiments" / project, "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="give-migration.", dir=ROOT / "tmp") as directory:
        check(Path(directory))
