# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise a relocated kit, a second handoff and a machine with no tools on PATH."""
from hashlib import sha256
from pathlib import Path
import json
import shutil
import subprocess
import sys
import tempfile

import console_checks
import application_checks
import split_checks
import chain_checks
from assemble import check_notices, check_player


def require(value, detail):
    if not value:
        raise AssertionError(detail)


def exports(call, kit, project, inbox, native):
    sample = project / "Units ☕"
    shutil.copytree(kit / "Units", sample)
    library, caller = sample / "Length.gv", sample / "Bench.gv"
    pair = ("--source", library, caller)
    output = project / "Two targets"

    def targets(dest):
        call("targets", *pair, dest, trace=True)
        require({file.name for file in dest.iterdir()} == {"GiveNumeric.dll", "GiveNumeric.wasm", "api.json"}, dest)
        api = json.loads((dest / "api.json").read_bytes())
        for kind, extension, magic in [("assembly", "dll", b"MZ"), ("wasm", "wasm", b"\x00asm")]:
            data = (dest / ("GiveNumeric." + extension)).read_bytes()
            require(data.startswith(magic) and sha256(data).hexdigest() == api[kind + "Sha256"], kind)
        require(api["schema"] == "give.numeric.v1" and api["input"] == api["output"] == "int", api)
        return api

    call("check", *pair)
    require("6 cases" in call("test", *pair), "pure pair cases")
    require(call("run", *pair, "12") == "3048\n", "pure pair run")
    call("build", *pair, "Pure pair")
    require(call("12", exe=project / "Pure pair/run") == "3048\n", "pure pair folder")
    original = targets(output)
    require(original["planSha256"] == "78343e1ff5fbaa4db484c932a4bd0f2e3ad068ac478d30627cd4d89a3a5d1bf4", original)
    print("Units", original["planSha256"], original["assemblySha256"], original["wasmSha256"])
    call("targets", *pair, output, code=1, error="new directory")
    require(json.loads((output / "api.json").read_bytes()) == original, "existing output changed")
    if native:
        call("native", *pair, "Convert")
        shutil.copy2(project / "Convert", inbox / "Convert")
    # Project presence and invalid inputs exercise the HTTP linker's actual policy.
    manifest = library.with_suffix(".gv.json")
    manifest.unlink()
    require(targets(project / "Bare library") == original, "optional library project")
    manifest.write_text("{}")
    refused = project / "Refused"
    call("targets", *pair, refused, code=1, error="Length.gv.json")
    require(not refused.exists(), "bad library manifest")
    manifest.unlink()
    original_caller = caller.read_text()
    caller.write_text(original_caller.replace("Inches(n)", "Millimetres(n)"))
    for command in (("targets", "native") if native else ("targets",)):
        call(command, *pair, refused, code=1, error="MS3058")
        require(not refused.exists(), command)
    caller.write_text(original_caller)
    library.write_text(library.read_text().replace("= 254;", "= 250;"))
    changed = targets(project / "Revised units")
    require(all(changed[key] != original[key] for key in ("planSha256", "assemblySha256", "wasmSha256")), changed)
    if native:
        call("native", *pair, "Revised")
        shutil.copy2(project / "Revised", inbox / "Revised")
    caller.with_suffix(".gv.json").unlink()
    call("targets", *pair, refused, code=1, error="Bench.gv.json")
    require(not refused.exists(), "missing caller project")
    require(not list(project.glob(".give-*")) and not list(project.glob(".monad-*")), "pair staging leaked")
    print("PASS linked CIL and Wasm, changed library, manifest and nominal checks")


def components(call, kit, project):
    work = project / "My parts 📐"
    shutil.copytree(kit / "Assembly", work)
    files = {item: item.read_bytes() for item in work.iterdir()}
    first, second, caller = [work / (name + ".gv") for name in ("Parts", "Assembly", "Estimate")]
    args = ("--component", "Estimate.main")
    source = ("--source", first, "--source", second)
    signature = work / "sample-shape.json"
    signature.write_text(call("inspect", "--component", "Parts.Sample", first, trace=True))
    info = json.loads(signature.read_bytes())
    check = ("check", "--component", "Parts.Sample", "--against", signature, first)
    require("PASS" in call(*check), "component signature")
    prior = first.read_bytes()
    first.write_bytes(prior.replace(b"Piece(int cents)", b"Piece(int amount)"))
    call(*check, code=1, error="GV2140")
    first.write_bytes(prior)
    require(info["types"]["Parts.Part"]["cases"]["Pair"] == {"left": "Parts.PartId", "right": "Parts.PartId"},
            "missing typed part references")

    def pack(name, file, *deps):
        data = call("pack", *deps, name, file).encode()
        require(json.loads(data)["name"] == name, "missing module " + name)
        path = work / (name + ".json")
        path.write_bytes(data)
        return ("--module", path, sha256(data).hexdigest())

    parts = pack("Parts", first)
    assembly = pack("Assembly", second, *parts)
    both = assembly + parts
    value = b'"12"\n'
    for dep in [source, ("--source", second, *parts), both]:
        require("8 cases" in call("test", *args, *dep, caller), "component tests")
        answer = call("run", *args, *dep, "--iteration-limit", "5", caller, "-", data=value, trace=True)
        require(answer == '"46"\n', "wrong price for 12")
        call("run", *args, *dep, "--iteration-limit", "4", caller, "-", data=value, code=1, error="Host limit")
    data = call("run", "--component", "Parts.Sample", first, "-", data=value).encode()
    require(call("run", "--component", "Assembly.Total", *parts, second, "-", data=data) == '"46"\n',
            "typed component handoff")
    call("test", *args, *assembly, *parts[:2], "0"*64, caller, code=1, error="SHA-256")
    require(all(file.read_bytes() == value for file, value in files.items()), "component commands wrote input")
    first.write_text(first.read_text().replace("Part.Piece(10)", "Part.Piece(11)"))
    require("PASS" in call(*check), "private calculation changed component shape")
    require(call("run", *args, *source, caller, "-", data=value) == '"47"\n', "edit ignored")
    call("test", *args, *source, caller, code=1, error="expected")
    require(call("run", *args, *both, caller, "-", data=value) == '"46"\n', "old pin changed")
    second_pin = pack("Parts", first)
    call("test", *args, *assembly, *second_pin, caller, code=1, error="Stale pin for module 'Parts' imported by 'Assembly'.")
    rebound = pack("Assembly", second, *second_pin)
    require(call("run", *args, *rebound, *second_pin, caller, "-", data=value) == '"47"\n', "rebind")
    print("PASS pure typed components, inspected schema, eight tests, quota, edits, stale pins and rebind")


def collections(call, kit, project):
    queues = project / "Queues"
    labels = project / "Labels"
    shutil.copytree(kit / "Queues", queues)
    shutil.copytree(kit / "Labels", labels)
    sorter = ("--component", "Sorter.Route", "--source", "Buckets.gv", "Sorter.gv")
    dispatch = ("--component", "Dispatch.main", "--source", "Buckets.gv", "--source", "Sorter.gv", "Dispatch.gv")
    require("7 cases" in call("test", *sorter, cwd=queues), "variable-length ticket notes")
    require("5 cases" in call("test", *dispatch, cwd=queues), "queue dispatch")
    require(call("run", *dispatch, "-", cwd=queues, data=b'"2"\n', trace=True) == '"2"\n', "station 2")
    caller = queues / "Dispatch.gv"
    caller.write_bytes(caller.read_bytes().replace(b"Ticket(2, 19UL", b"Ticket(1, 19UL"))
    call("test", *dispatch, cwd=queues, code=1, error="case")
    require(call("run", *dispatch, "-", cwd=queues, data=b'"2"\n') == '"1"\n', "rerouted station 2")
    label = ("--component", "LabelLine.main", "--source", "Radix.gv", "--source", "Hex.gv",
             "--source", "JsonStrings.gv", "LabelLine.gv")
    require("16 cases" in call("test", *label, cwd=labels), "saved JSON labels")
    raw = json.dumps(r'"west \uD83D\uDEB2"').encode()
    result = json.loads(call("run", *label, "-", cwd=labels, data=raw, trace=True))
    require(json.loads(result) == dict(id="000000000000002a", label="west \U0001f6b2"), "Unicode label")
    call("run", *label, "-", cwd=labels, data=json.dumps(r'"west \uD83D"').encode(), code=1, error="Contract")
    print("PASS ticket routing, edited station, Unicode escape pair and malformed label")


def verify(archive, workspace):
    extract = workspace / "extracted"
    subprocess.run(["/usr/bin/ditto", "-x", "-k", archive, extract], check=True, timeout=120)
    native = (extract / "Give Native").is_dir()
    kit = (extract / ("Give Native" if native else "Give Mac")).rename(workspace / "Tools ☕")
    check_notices(kit, native=native)
    give = kit / "give"
    project, inbox, home, path, temp = (workspace / name for name in ("New App", "Received", "home", "path", "tmp"))
    for folder in (project, inbox, home, path, temp):
        folder.mkdir()
    env = dict(HOME=str(home), PATH=str(path), TMPDIR=str(temp), DOTNET_ROOT=str(workspace / "missing"),
               DOTNET_ROOT_ARM64=str(workspace / "missing"), DOTNET_MULTILEVEL_LOOKUP="0")

    def call(*args, exe=give, cwd=project, data=b"", code=0, error="", trace=False):
        config = env.copy()
        if trace:
            config.update(DOTNET_HOST_TRACE="1", DYLD_PRINT_LIBRARIES="1")
        p = subprocess.run([exe, *args], env=config, cwd=cwd, input=data, capture_output=True, timeout=30)
        err = p.stderr.decode()
        require(p.returncode == code and (not code or not p.stdout), (args, p.returncode, err[-500:]))
        if trace:
            require("Using app-local location" in err and str(exe.parent / "libexec/libcoreclr.dylib") in err, err[:500])
            require(not any(s in err for s in ("/opt/homebrew/", "/usr/local/share/dotnet/", "/.nuget/", "/.dotnet/")),
                    "machine dependency")
        else:
            require((error in err if error else not err), (args, err))
        return p.stdout.decode()

    shutil.copytree(kit / "Bitsets", project / "Sets")
    for entry, inputs, expected in [("main", [], "2502005"), ("PageCount", ["0", "2", "999"], "27")]:
        data = call("package", "--entry", "Sets." + entry, "Sets/Bitsets.gv", "Sets/BitOperations.gv", trace=True)
        package = project / (entry + ".json")
        package.write_text(data)
        require(call("run-columns", package, *inputs) == expected + "\n", entry)
        if inputs:
            require(call("run-columns", "--interpret", package, *inputs) == expected + "\n", entry)
        package.unlink()
    shutil.rmtree(project / "Sets")
    print("PASS two-source bitsets, 2502005 and checked 27")
    (project / ".DS_Store").write_bytes(b"leave")
    call("new", ".")
    require((project / ".DS_Store").read_bytes() == b"leave", "Finder data changed")
    call("new", ".", code=1, error="empty folder")
    for name in ("Hello.gv", "Price.gv"):
        call("check", name)
        call("test", name)
    require(call("run", "Hello.gv") == "Hello, Give!\n", "hello")
    require(call("run", "Price.gv", "4", trace=True) == "100\n", "price")
    require(call("run", "Price.gv", "-", data=b"4\n") == "100\n", "pipe")
    components(call, kit, project)
    collections(call, kit, project)
    call("cil", "Price.gv", "GiveNumeric.dll")
    require((project / "GiveNumeric.dll").read_bytes()[:2] == b"MZ", "missing CIL")
    call("cil", "Hello.gv", "bad.dll", code=1, error="pure int")
    require(not (project / "bad.dll").exists(), "unexpected compiler output")
    call("build", "Hello.gv", "Hello App")
    call("build", "Price.gv", "First")
    call("build", "Price.gv", "First", code=1, error="new directory")
    split = split_checks.prepare(call, kit, project, inbox, env, native)
    chain_checks.prepare(call, kit, project, inbox, env, native)
    application_checks.verify(call, kit, project, env, native)
    kiosk = console_checks.prepare(call, kit, project, inbox, env, native)
    if native:
        require(not list(kit.rglob("GiveNumeric.dll")), "kit contains a kernel")
        call("native", "Price.gv", "old Price")
        call("native", "Price.gv", "old Price", code=1, error="new file")
    price = project / "Price.gv"
    text = price.read_text()
    price.write_text(text.replace("25;", "30;"))
    require(call("run", "Price.gv", "4") == "120\n", "edit")
    call("test", "Price.gv", code=1, error="case 2: Expected 100, got 120")
    cases = project / "Price.gv.tests.json"
    cases.write_text(cases.read_text().replace('"100"', '"120"'))
    call("test", "Price.gv")
    call("build", "Price.gv", "Second")
    if native:
        call("native", "Price.gv", "new Price")
        require(not list(project.glob(".give-native.*")), "native staging leaked")
        for name in ("old Price", "new Price"):
            exe = shutil.copy2(project / name, inbox / name)
            require(subprocess.check_output(["lipo", "-archs", exe]).strip() == b"arm64", name)
            dylibs = subprocess.check_output(["otool", "-L", exe], text=True).splitlines()[1:]
            require(dylibs and all(lib.strip().startswith(("/usr/lib/", "/System/Library/"))
                                   for lib in dylibs), dylibs)
    price.write_text(text.replace("25;", ";"))
    call("build", "Price.gv", "Bad", code=1, error="Price.gv(")
    require(not (project / "Bad").exists(), "failed build published output")
    price.write_text(text)
    # A mismatched adjacent project must not become a bare-source fallback.
    (project / "Price.gv.json").write_text('{"schema":"give.project.v3","source":"Other.gv"}')
    call("check", "Price.gv", code=1, error="different source")

    exports(call, kit, project, inbox, native)
    require(not list(temp.glob("give-targets.*")), "leaked plan")
    guide = (kit / "Start.md").read_text()
    lesson = guide.split("\n## Write your own\n", 1)[1].split("\n## ", 1)[0]
    blocks = lesson.split("```text\n")[1:]
    require(len(blocks) == 2, "expected two examples")
    for name, block in zip(("Twice", "Ask"), blocks):
        (project / (name + ".gv")).write_text(block.split("```")[0])
    require(call("run", "Twice.gv", "21") == "42\n", "single file")
    greeting = "Your name?\nHello, João!\n"
    require(call("run", "Ask.gv", data="João\r\n".encode()) == greeting, "stdin")
    tests = project / "Ask.gv.tests.json"
    tests.write_text(json.dumps(dict(schema="give.tests.v1", cases=[dict(input="João\n", stdout=greeting, exit=0)])))
    call("test", "Ask.gv")
    tests.write_text(tests.read_text().replace("Hello", "Bye"))
    call("test", "Ask.gv", code=1, error="Expected stdout")
    call("build", "Ask.gv", "Ask")
    if native:
        call("native", "Ask.gv", "Ask native")
        shutil.copy2(project / "Ask native", inbox / "Ask native")
    print("PASS empty PATH, app-local loading, new/check/test/run/build/cil, edits and diagnostics")
    for name in ("Hello App", "First", "Second", "Ask"):
        handoff = inbox / name
        shutil.copytree(project / name, handoff, symlinks=True)
        check_player(handoff / "libexec")
        require(not list(handoff.rglob("*.gv*")) and not list(handoff.rglob("Monad.Compiler*")) and not list(handoff.rglob("Monad.Library*")), "tool/source leak")
    player = kit / "libexec/run.dll"
    player.write_bytes(b"damaged")
    call("build", "Twice.gv", "Broken", code=1, error="Damaged player")
    require(not (project / "Broken").exists() and not list(project.glob(".give-*")), "staging leak")
    (kit / "libexec/libhostfxr.dylib").unlink()
    refusal = subprocess.run([give, "--help"], cwd=project, capture_output=True, env=env, timeout=20)
    require(refusal.returncode != 0 and not refusal.stdout, "found a different runtime")
    cases = json.loads((kit / "Units/Bench.gv.tests.json").read_bytes())["cases"]
    shutil.rmtree(kit)
    shutil.rmtree(project)
    split_checks.relocated(call, split, inbox, env, native)
    chain_checks.relocated(call, split, inbox, env, native)
    console_checks.relocated(call, kiosk, inbox, env, native)

    if native:
        requests = "".join(case["input"] + "\n" for case in cases)
        expected = "".join("0," + case["value"] + "\n" if "value" in case else
                           {"Contract": "4,0\n", "Overflow": "1,0\n"}[case["failure"]] for case in cases)
        require(call(exe=inbox / "Convert", cwd=inbox, data=requests.encode()) == expected, "native lesson")
        require(call(exe=inbox / "Revised", cwd=inbox, data=b"12\n") == "0,3000\n", "revised library")
        print("PASS copied two-source native app, six saved cases, revised factor")
        for name, rows in (("old Price", "0,100\n4,0\n1,0\n5,0\n0,175\n"),
                           ("new Price", "0,120\n4,0\n1,0\n5,0\n0,210\n")):
            result = call(exe=inbox / name, cwd=inbox, data=b"4\n-1\n2147483647\ninvalid\n7")
            require(result == rows, (name, result))
        print("PASS native arm64 from two revisions, system dependencies, failures and recovery")
    first = inbox / "First/run"
    require(call("4", exe=first, cwd=inbox, trace=True) == "100\n", "original")
    call("-1", exe=first, cwd=inbox, code=1, error="Contract")
    call("2147483647", exe=first, cwd=inbox, code=1, error="Overflow")
    require(call("7", exe=first, cwd=inbox) == "175\n", "recovery")
    require(call("4", exe=inbox / "Second/run", cwd=inbox) == "120\n", "rebuilt")
    require(call(exe=inbox / "Hello App/run", cwd=inbox) == "Hello, Give!\n", "copied console")
    require(call(exe=inbox / "Ask/run", cwd=inbox, data="João\n".encode()) == greeting, "copied stdin")
    require(not list(home.iterdir()), "wrote into home")
    print("PASS relocated handoffs without kit or sources, dependency refusal, failure and recovery")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="give smoke ") as scratch:
        verify(Path(sys.argv[1]).resolve(), Path(scratch).resolve())
