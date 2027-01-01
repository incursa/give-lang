# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise the current preview, both execution controls and the independent trial."""
from copy import deepcopy
from hashlib import sha256
import json
from pathlib import Path
import random
import subprocess
import sys
from tempfile import TemporaryDirectory

import editor
import migration
from lab import HERE, TOOL, build_adapter, compile_source, describe, encoded, explain
from model import MAX, MIN, PAYLOAD, compact, decode, listing, parse, read, require, run

ROOT = HERE.parents[1]
FIXTURES = HERE / "examples"
GIVE = ROOT / "give"
PREVIEW = ROOT / "examples/learn"
ORIGINAL = FIXTURES / "Boxes.gv"
ONE = "Check the number of boxes and try again, using a whole number."
SHORT = "Invalid count."
PROMPT = "Enter a nonnegative box count."
LIBRARY = HERE.parent / "Library/bin/Release/net10.0/Monad.Library.dll"
MODEL = HERE.parent / "ModelLanguage/Tool/bin/Release/net10.0/ModelTool.dll"


def command(*args, reject=None):
    result = subprocess.run(args, cwd=ROOT, capture_output=True, timeout=120)
    if reject:
        require(result.returncode == 1 and not result.stdout and reject.encode() in result.stderr,
                (args, result.returncode, result.stdout[:100], result.stderr[:512]))
        return
    require(result.returncode == 0, (args, result.returncode, result.stderr[:512]))
    return result.stdout


def expanded(program):
    """Independent expansion oracle for accepted, single-body console examples."""
    steps, references = [], {}
    for node in program["steps"]:
        def emit(op, kind, inputs, immediate=None):
            idx = len(steps) + 1
            write = op == "WriteLine"
            activity = dict(id=idx, form={"Parameter": "argument", "Const": "constant", "Select": "select"}.get(op, "apply"),
                            name="host." + program["entry"][:-5] + ".Console.WriteLine" if write else op,
                            type=kind, inputs=inputs,
                            guards=[(1 if g > 0 else -1) * references[abs(g)] for g in node.get("guards", [])],
                            after=[references[i] for i in node.get("after", [])],
                            effect="ordered" if write else "pure", resource="stdout" if write else None,
                            literal=immediate)
            steps.append(dict(activity=activity, previous=references.get(node.get("previous"))))
            return idx

        def lower(text):
            if not text:
                return emit("Trim", "text", [lower(" ")])
            if len(text) == 1:
                return emit("CodePoint", "text", [emit("Const", "int", [], ord(text))])
            mid = len(text) // 2
            return emit("Concat", "text", [lower(text[:mid]), lower(text[mid:])])

        references[node["id"]] = (lower(node["value"]) if node["op"] == "Text" else
                                  emit(node["op"], node["type"], [references[i] for i in node.get("inputs", [])],
                                       node.get("value")))
    result = references[program["result"]]
    plan = dict(steps=steps, result=result, roots=[result] + [references[i] for i in program["complete"]])
    name = program["entry"]
    return dict(schema="give.entries.v1", exports=[name],
                bodies=[dict(schema="monad.computation.v1", exports=[dict(name=name, plan=plan)])])


def verify(info, directory, name, source):
    program = info["program"]
    old = None
    if info.get("previewSlots") is not None:
        require(describe(info)["expandedSlots"] == info["previewSlots"], (name, "wrong slot count"))
        old = command("dotnet", LIBRARY, "project-plan", "--legacy-text", source).rstrip(b"\r\n")
    sizes = []
    for suffix in (".glt", ".gli", ".glp"):
        data = encoded(program, suffix)
        path = directory / (name + suffix)
        path.write_bytes(data)
        sizes.append(len(data))
        restored = read(path)
        require(restore_equal(program, restored), f"Changed program from {name}{suffix}")
        if old is not None:
            # A test oracle, never a conversion path for an oversized program.
            actual = json.dumps(expanded(restored), separators=(",", ":")).encode("ascii")
            require(actual == old, (name, suffix, "changed original plan bytes"))
        for row in info["observations"]:
            require(run(restored, row["input"]) == row, (name, row))
    return sizes


def restore_equal(program, restored):
    return (listing(program) == listing(restored) and all(
        compact(program, mode) == compact(restored, mode) for mode in ("inline", "pool")))


def neighbors(program):
    for mode in ("inline", "pool"):
        raw = compact(program, mode)
        for i in range(len(raw)):
            try:
                decode(raw[:i], mode)
            except ValueError:
                continue
            raise AssertionError(f"{mode} accepted truncation at {i}")
        valid = 0
        for bit in range(8 * len(raw)):
            edit = bytearray(raw)
            edit[bit // 8] ^= 1 << (bit % 8)
            try:
                candidate = decode(edit, mode)
            except ValueError:
                continue
            require(compact(parse(listing(candidate)), mode) == edit, (mode, bit))
            for argument in (-1, 0, 1, 7, MAX):
                run(candidate, argument)
            valid += 1
        require(0 < valid < 8 * len(raw), "Expected valid and invalid single-bit edits")
        print(f"PASS {mode} · {len(raw)} prefixes, {8 * len(raw) - valid} invalid and {valid} valid single-bit edits")


def expected_box(source, n):
    if n < 0:
        return dict(input=n, exit=1, writes=[source], reads=[4])
    if n == 0:
        return dict(input=n, exit=0, writes=["No boxes."], reads=[10])
    if n > MAX // 6:
        return dict(input=n, failure="Overflow", writes=[], reads=[26, 29])
    singular = n == 1
    subject = "One box" if singular else f"{n} boxes"
    join = (" holds " if singular else " hold ") if source == PROMPT else ", "
    return dict(input=n, exit=0, writes=[f"{subject}{join}{6*n} pencils."],
                reads=[19, 21] if singular else [26, 29])


def lessons(folder):
    short_path = FIXTURES / "short/Boxes.gv"
    for suffix in ("", ".json", ".tests.json"):
        lesson = "Boxes.gv" + suffix
        require((PREVIEW / lesson).read_bytes() == (FIXTURES / lesson).read_bytes(), "Changed original Boxes lesson")
    short, original = short_path.read_text(), ORIGINAL.read_text()
    require(sha256(short_path.read_bytes()).hexdigest() ==
            "80a9036b76c95ef284b7c2c578cb3896222f5097afb46ae7e738251aa970eca7", "Changed 4c36b55 lesson")
    require(original == short.replace(SHORT, PROMPT).replace("One box, ", "One box holds ")
            .replace(" boxes, ", " boxes hold "), "Expected exactly the three original substitutions")
    one = short.replace(SHORT, ONE)
    edit = folder / "Boxes.gv"
    edit.write_text(one)
    for suffix in (".json", ".tests.json"):
        (folder / ("Boxes.gv" + suffix)).write_text((short_path.parent / ("Boxes.gv" + suffix)).read_text().replace(SHORT, ONE))

    command(GIVE, "test", short_path)
    unmodified = command("dotnet", LIBRARY, "project-plan", "--legacy-text", short_path)
    require(len(json.loads(unmodified)["bodies"][0]["exports"][0]["plan"]["steps"]) == 197,
            "Current expansion changed")
    rng = random.Random(203)
    values = [MIN, -1, 0, 1, 2, 7, MAX // 6, MAX // 6 + 1, MAX, *[rng.randint(MIN, MAX) for _ in range(96)]]
    baseline = None
    for name, path, prompt, slots, error in (
            ("short", short_path, SHORT, 197, None),
            ("original", ORIGINAL, PROMPT, 272, (17, 75)),
            ("one", edit, ONE, 341, (14, 53))):
        if error:
            message = f"Boxes.gv({error[0]},{error[1]}): error MS5111: Data expansion exceeds 256 nodes."
            command(GIVE, "test", "--legacy-text", path, reject=message)
            command(GIVE, "check", "--legacy-text", path, reject=message)
            command(GIVE, "test", path)
            command(GIVE, "check", path)
        typed = command("dotnet", LIBRARY, "project-plan", path).rstrip(b"\r\n")
        checked = json.loads(typed)
        body = checked["bodies"][0]
        require(checked["schema"] == "give.entries.v4" and body["schema"] == "monad.computation.v3" and
                len(body["exports"][0]["plan"]["steps"]) == 35, (name, "unexpected typed body"))
        (folder / (name + ".typed.json")).write_bytes(typed)
        previous = folder / (name + ".typed.json")
        for extension in (".gasm", ".gmb", ".json"):
            target = folder / (name + ".restored" + extension)
            command("dotnet", MODEL, "text", previous, target)
            previous = target
        require(previous.read_bytes() == typed, (name, "typed model round trip"))
        info = compile_source(path, values)
        stats = describe(info)
        require(stats["otherSlots"] == 29 and stats["expandedSlots"] == slots and stats["trialSlots"] == 35, stats)
        if error:
            notice = explain(path.name, stats)
            require(f"{error[0]}:{error[1]} · MS5111" in notice and "largest string at 6:27" in notice and
                    f"account for {slots - 29} slots" in notice and stats["previewSlots"] is None, notice)
        else:
            require(stats["previewSlots"] == slots and not stats["diagnostics"], stats)
        require(info["observations"] == [expected_box(prompt, n) for n in values], name)
        for case in json.loads(path.with_suffix(".gv.tests.json").read_bytes())["cases"]:
            row = expected_box(prompt, int(case["input"]))
            require(case["stdout"] == "".join(w + "\n" for w in row["writes"]) and
                    case.get("exit") == row.get("exit") and case.get("failure") == row.get("failure"), case)
        sizes = verify(info, folder, name, path)
        if name == "original":
            neighbors(info["program"])
        structure = deepcopy(info["program"])
        for s in structure["steps"]:
            if s["op"] == "Text":
                s.pop("value")
        baseline = baseline or structure
        require(structure == baseline, "A wording edit changed an edge, type, occurrence or root")
        print(f"PASS {name}, {len(values)} inputs, {slots} expanded, 35 trial, {stats['payloadBytes']} UTF-8 bytes, "
              f"listing/inline/pool {sizes}")

    # Old readers must refuse the new forms. Rebuild the original legacy package
    # and compare its exact bytes again after using the trial.
    legacy_bytes = unmodified.rstrip(b"\r\n")
    require(sha256(legacy_bytes).hexdigest() ==
            "7c9ecf1b100404cfc68c4ec85d8f8ade70be1e108703c858b454b6934f43f38a", "Changed checked Boxes bytes")
    (folder / "short.json").write_bytes(legacy_bytes)
    command(GIVE, "model", "owned", folder / "short.json", folder / "old.gmb")
    command("dotnet", MODEL, "owned", folder / "old.gmb", folder / "old.json")
    require((folder / "old.json").read_bytes() == legacy_bytes, "Legacy conversion changed the package")
    for reader, data in ((parse, legacy_bytes), (lambda raw: decode(raw, "pool"), (folder / "old.gmb").read_bytes())):
        try:
            reader(data)
        except ValueError:
            continue
        raise AssertionError("The trial reader accepted an older program")
    for suffix, old, issue in ((".glt", ".gasm", "line 1"), (".gli", ".gmb", "profile"), (".glp", ".gmb", "profile")):
        legacy = folder / ("trial" + old)
        legacy.write_bytes((folder / ("original" + suffix)).read_bytes())
        for mode in ("numeric", "owned", "linked", "text"):
            command("dotnet", MODEL, mode, legacy, folder / "unknown.json", reject=issue)
            require(not (folder / "unknown.json").exists(), "Unsupported model was saved")
    require(command("dotnet", LIBRARY, "project-plan", "--legacy-text", short_path) == unmodified, "The old package changed")
    letters = FIXTURES / "Letters.gv"
    command(GIVE, "test", letters)
    unicode_info = compile_source(letters, [-1, 0, 1])
    sizes = verify(unicode_info, folder, "letters", letters)
    sites = unicode_info["sites"]
    require([(s["spellingBytes"], s["payloadBytes"], s["scalars"], s["utf16"]) for s in sites[:2]] ==
            [(20, 9, 5, 6), (33, 9, 5, 6)], sites)
    require([row["reads"] for row in unicode_info["observations"]] == [[7], [2], [3]], "Changed occurrence demand")
    print(f"PASS Letters exact Unicode, unused value, escapes and UTF-16, listing/inline/pool {sizes}")
    editor.check(short, original, one, letters.read_text())


def boundaries(folder):
    source = folder / "Edit.gv"
    source.with_suffix(".gv.json").write_text('{"schema":"give.project.v3","source":"Edit.gv"}\n')
    header = "namespace Edit; import Give.Console; public int main(int n) { "
    for width, spelling in [(85, "💡" * 85), (85, r"\ud83d\udca1" * 85), (86, "💡" * 86),
                            (86, r"\ud83d\udca1" * 86)]:
        source.write_text('text main(){ return "' + spelling + '"; }')
        command("dotnet", LIBRARY, "project-plan", "--legacy-text", source, reject="85-character" if width > 85 else None)
        scalar = json.loads(command("dotnet", LIBRARY, "project-plan", source))
        steps = scalar["body"]["exports"][0]["plan"]["steps"]
        require(scalar["schema"] == "give.scalar.v9" and len(steps) == 1 and
                steps[0]["activity"]["text"] == "💡" * width, "Typed Unicode spelling changed")
        source.write_text(header + 'var unused = "' + spelling + '"; Console.WriteLine("ok"); return 0; }')
        command("dotnet", LIBRARY, "project-plan", "--legacy-text", source, reject="MS5111")
        info = compile_source(source, [0])
        require(info["sites"][0]["scalars"] == width and info["observations"] ==
                [dict(input=0, exit=0, writes=["ok"], reads=[3])], "Dormant text was observed")
    for invalid in (r"\ud800", r"\udc00", r"\ud800A", r"\u1", r"\q", "\x00"):
        source.write_text(header + 'var unused = "' + invalid + '"; Console.WriteLine("ok"); return 0; }')
        command("dotnet", LIBRARY, "project-plan", source, reject="GV2020")
        command("dotnet", TOOL, source, reject="GV2020")

    source.write_text(header + 'Console.WriteLine("💡"); return "wrong"; }')
    # The adapter must report positions in the original UTF-16 document, even
    # when earlier quoted tokens have different widths after binding.
    bad = command_error(source)
    require(bad == "Edit.gv(1,95) MS5109 Expected int return value, got text.", bad)
    body = header + 'var StringTrial0 = 0; /*"unclosed*/ Console.WriteLine("🌍"); return StringTrial0; } // '
    raw = b"\xef\xbb\xbf" + body.encode()
    source.write_bytes(raw + b"x" * (PAYLOAD - len(raw)))
    info = compile_source(source, [-1])
    require(len(info["sites"]) == 1 and info["sourceBytes"] == PAYLOAD and
            info["observations"][0]["writes"] == ["🌍"], "BOM, comment, source limit or name collision")
    with source.open("ab") as out:
        out.write(b"x")
    require("1048576" in command_error(source), "Source byte limit")
    source.write_bytes(raw + b"\xff")
    require("Invalid UTF-8" in command_error(source), "Malformed UTF-8 source")
    print("PASS 85/86 raw and escaped scalars, malformed dormant literals, exact source byte limit and repair")

    source.write_text(header + 'var textValue = "' + "x" * (PAYLOAD // 2 + 1) +
                      '"; var joined = textValue + textValue; if (n < 0) { Console.WriteLine("ok"); return 1; } '
                      'else { Console.WriteLine(joined); return 0; }}')
    large = compile_source(source, [-1, 0])
    require(large["observations"][0]["writes"] == ["ok"] and large["observations"][1] ==
            dict(input=0, failure="InvalidValue", writes=[], reads=[2]), "Premature concatenation or lost bound")
    verify(large, folder, "large", source)
    print("PASS dormant oversized concatenation, demanded failure and zero writes on failure")


def command_error(source):
    try:
        compile_source(source)
    except ValueError as error:
        return str(error)
    raise AssertionError(f"Expected a source failure for {source}")


def additional(folder):
    source = folder / "Other.gv"
    source.with_suffix(".gv.json").write_text('{"schema":"give.project.v3","source":"Other.gv"}\n')
    cases = {
        "early": 'Console.WriteLine("before"); return 1 / n;',
        "chain": 'Console.WriteLine("a"); Console.WriteLine(FormatInt(2 / n)); Console.WriteLine("c"); return 0;',
        "skip": 'if (n < 0) { Console.WriteLine("a"); Console.WriteLine("a"); return 0; } '
                'else { Console.WriteLine("a"); return 1; }',
        "index": 'var s = "x💡e\\u0301"; Console.WriteLine(s); return CodePointAt(s, n);',
        "arith": 'var value = n + 1; if (value > 0) { Console.WriteLine(FormatInt(value)); return value - 1; } '
                 'else { return 1; }',
        "repeated": 'Console.WriteLine("' + "a" * 256 + '"); Console.WriteLine("' + "a" * 256 + '"); return 0;',
        "different": 'Console.WriteLine("' + "a" * 256 + '"); Console.WriteLine("' + "b" * 256 + '"); return 0;'
    }
    lengths = {}
    for name, body in cases.items():
        source.write_text("namespace Other; import Give.Console; public int main(int n) { " + body + " }")
        info = compile_source(source, [MIN, -1, 0, 1, 2, 3, 4, MAX])
        oversized = name in ("repeated", "different")
        require((info.get("previewSlots") is None) == oversized and
                (not oversized or info["diagnostics"][0]["code"] == "MS5111"), (name, info["diagnostics"]))
        lengths[name] = verify(info, folder, name, source)
        row = info["observations"][2]
        if name in ("early", "chain"):
            require(row["writes"] == (["before"] if name == "early" else ["a"]) and
                    row["failure"] == "DivisionByZero", row)
        if name == "skip":
            require(info["observations"][0]["writes"] == ["a", "a"] and row["writes"] == ["a"], row)
        if name == "index":
            require(info["observations"][3]["exit"] == 0x1f4a1 and
                    info["observations"][6]["failure"] == "Bounds", info)
    print("PASS ordered writes, drain, blocked successor, scalar indexing, checked arithmetic and skipped guards")
    print("PASS accepted console packages independently reconstructed from all three trial forms")
    print("PASS pair of 256-byte values, listing/inline/pool", lengths["repeated"], lengths["different"])


if __name__ == "__main__":
    subprocess.run([sys.executable, "-B", HERE / "test_model.py"], check=True, timeout=60)
    build_adapter()
    command("dotnet", "build", HERE.parent / "ModelLanguage/Tool", "-c", "Release", "-m:2", "-v:q", "-p:NuGetAudit=false")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(prefix="literal-check.", dir=ROOT / "tmp") as work:
        lessons(Path(work))
        boundaries(Path(work))
        additional(Path(work))
        # A rejection must leave its output absent. Keep the comparison's
        # already translated old.gmb separate from the migration probes.
        migration_files = Path(work) / "migration"
        migration_files.mkdir()
        migration.check(migration_files)
    print("PASS isolated Unicode literal comparison")
