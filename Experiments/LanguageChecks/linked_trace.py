# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Check linked scalar replay after building Library and RecordRunner.

Usage: python3 -B Experiments/LanguageChecks/linked_trace.py
       [--library PATH] [--runner PATH]
The test creates only temporary Give sources. It does not build or launch an editor.
"""
from __future__ import annotations

import argparse
from codecs import BOM_UTF8
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SAVED = ROOT / "examples/learn/Temperature"
MODULE_PIN = "0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9"
COMPARE_PIN = "209e35d392ba031ddce83f0a7807f088769d0433c1947a73f68ba6e3d1caaa41"


def check(ok: bool, reason: str) -> None:
    if not ok:
        raise AssertionError(reason)


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def run(*args: object, input_data: bytes | None = None, expected: bool = True) -> subprocess.CompletedProcess[bytes]:
    result = subprocess.run([str(a) for a in args], input=input_data,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, check=False)
    if expected:
        check(result.returncode == 0,
              f"{args[1]} failed: {result.stderr.decode('utf-8', errors='replace')[:400]}")
    else:
        check(result.returncode != 0, f"{args[1]} unexpectedly accepted")
        check(not result.stdout, f"{args[1]} published output on refusal")
    return result


def source(folder: Path, name: str, text: str | bytes) -> Path:
    folder.mkdir(parents=True, exist_ok=True)
    path = folder / name
    path.write_bytes(text.encode("utf-8") if isinstance(text, str) else text)
    (folder / (name + ".json")).write_text(
        json.dumps({"schema": "give.project.v3", "source": name}, separators=(",", ":")) + "\n")
    return path


def span(text: str, word: str, occurrence: int = 0, document: int = 0) -> dict[str, int]:
    index = -1
    for _ in range(occurrence + 1):
        index = text.find(word, index + 1)
        check(index >= 0, f"missing lexical word {word!r}")
    before = text[:index]
    tail = before.rsplit("\n", 1)[-1]
    length = len(word.encode("utf-16-le")) // 2
    column = len(tail.encode("utf-16-le")) // 2 + 1
    return {"document": document, "start": len(before.encode("utf-16-le")) // 2,
            "length": length, "line": before.count("\n") + 1, "column": column,
            "endLine": before.count("\n") + 1, "endColumn": column + length}


def event(trace: dict, slot: int, phase: str) -> dict:
    found = [row for row in trace["events"] if row["slot"] == slot and row["phase"] == phase]
    check(len(found) == 1, f"expected one {phase} event at slot {slot}, got {len(found)}")
    return found[0]


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path,
                        default=ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll")
    parser.add_argument("--runner", type=Path,
                        default=ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll")
    args = parser.parse_args()
    check(args.library.is_file() and args.runner.is_file(), "build Library and RecordRunner first")
    library_source = SAVED / "ThermalUnits.gv"
    library_text = library_source.read_bytes().decode("utf-8")
    reading = SAVED / "Reading.gv"
    compare = """namespace TemperatureComparison;
import ThermalUnits;

public int main(int n) {
    var first = ReadingFahrenheitTenths(CelsiusReadingTenths(n));
    var second = ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5));
    return first - second;
}
"""
    first = "ReadingFahrenheitTenths(CelsiusReadingTenths(n))"
    second = "ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5))"
    narrow = "Narrow(numerator / Five)"
    with tempfile.TemporaryDirectory(prefix="give-linked-trace-") as raw:
        folder = Path(raw)
        module = folder / "ThermalUnits.module.json"
        module.write_bytes(run("dotnet", args.library, "pack", "ThermalUnits", library_source).stdout)
        check(digest(module.read_bytes()) == MODULE_PIN, "saved module pin changed")

        def link(caller: Path, pin: str = MODULE_PIN, module_file: Path = module,
                 expected: bool = True) -> subprocess.CompletedProcess[bytes]:
            return run("dotnet", args.library, "link", module_file, pin, caller, expected=expected)

        def trace(caller: Path, value: int, pin: str = MODULE_PIN,
                  module_file: Path = module, expected: bool = True) -> dict | subprocess.CompletedProcess[bytes]:
            result = run("dotnet", args.library, "linked-trace", module_file, pin, caller, "-",
                         input_data=str(value).encode("ascii"), expected=expected)
            return json.loads(result.stdout) if expected else result

        caller = source(folder, "Compare.gv", compare)
        plan = link(caller).stdout
        check(digest(plan) == COMPARE_PIN, "ordinary linked plan bytes changed")
        # The runner consumes the same saved bytes as ordinary `give run-plan`.
        plan_file = folder / "Compare.plan.json"
        plan_file.write_bytes(plan)
        observed = run("dotnet", args.runner, plan_file, "-", input_data=b"5")
        check(json.loads(observed.stdout) == "-9", "ordinary linked runner result")

        base = trace(caller, 5)
        check(base["schema"] == "give.linked-trace.v1" and
              base["entry"] == "TemperatureComparison.main" and
              base["input"] == "5" and base["output"] == "-9" and base["failure"] is None,
              "linked trace envelope or output")
        check(base["sourceSha256"] == digest(caller.read_bytes()) and
              base["manifestSha256"] == digest(Path(str(caller) + ".json").read_bytes()) and
              base["moduleSha256"] == MODULE_PIN and base["planSha256"] == COMPARE_PIN,
              "capture source, manifest, module or plan identity")
        check(base["sources"] == [digest(caller.read_bytes()), digest(library_source.read_bytes())],
              "linked source digest order")
        check(base["resultSlot"] == 32 and len(base["origins"]) == 32 and
              not base["truncated"] and not base["activationTruncated"], "incomplete linked trace")
        check(base["activations"] == [{"method": "main", "parent": None,
              "slot": None, "iteration": None}] and
              base["eventActivations"] == [1] * len(base["events"]), "invented call frames")
        check(base["origins"][14] == [span(compare, first), span(library_text, narrow, document=1)] and
              base["origins"][30] == [span(compare, second), span(library_text, narrow, document=1)],
              "first and second caller/library Narrow spans")
        check(base["origins"][16] == [span(compare, "n + 5")] and
              base["origins"][31] == [span(compare, "first - second")], "addition/subtraction spans")
        check(event(base, 15, "value")["value"] == "329" and
              event(base, 31, "value")["value"] == "338" and
              event(base, 32, "value")["value"] == "-9", "two conversions or subtraction")

        second_fault = trace(caller, 1193046290)
        check(second_fault["origins"] == base["origins"], "second fault changed lexical map")
        check(second_fault["failure"] == "Overflow" and second_fault["output"] is None and
              event(second_fault, 15, "value")["value"] == "2147483642" and
              event(second_fault, 17, "value")["value"] == "1193046295" and
              event(second_fault, 31, "fault")["value"] == "Overflow" and
              event(second_fault, 32, "fault")["value"] == "Overflow", "second Narrow failure order")
        first_fault = trace(caller, 1193046294)
        check(first_fault["origins"] == base["origins"], "first fault changed lexical map")
        check(first_fault["failure"] == "Overflow" and first_fault["output"] is None and
              event(first_fault, 15, "fault")["value"] == "Overflow" and
              not any(e["slot"] in (17, 31) for e in first_fault["events"]) and
              event(first_fault, 32, "fault")["value"] == "Overflow",
              "first Narrow fault admitted second call")

        # The editable selection serializes its own raw helper and project
        # identity. It must describe precisely the same checked run as a pin.
        helper = source(folder, "ThermalUnits.gv", BOM_UTF8 + library_source.read_bytes())
        project = helper.with_suffix(".gv.json")

        def editable(caller_path, value, pinned_trace):
            wire = json.loads(run("dotnet", args.library, "linked-source-trace", helper, caller_path, "-",
                                  input_data=str(value).encode()).stdout)
            check(wire == {**pinned_trace, "schema": "give.linked-trace.v2", "moduleSha256": None,
                           "librarySha256": digest(helper.read_bytes()),
                           "libraryManifestSha256": digest(project.read_bytes()) if project.exists() else None},
                  f"source and pinned recordings differ for {value}")

        editable(caller, 5, base)
        editable(caller, 1193046294, first_fault)
        project.unlink()
        editable(caller, 1193046290, second_fault)
        helper.write_bytes(library_source.read_bytes())
        editable(caller, 5, base)
        project.write_text('{"schema":"give.project.v3","source":"Wrong.gv"}')
        missing_input = folder / "not-opened"
        rejected = run("dotnet", args.library, "linked-source-trace", helper, caller, missing_input, expected=False)
        check(b"not-opened" not in rejected.stderr, "opened input before rejecting helper project")
        project.unlink()

        twin = source(folder / "Twin", "Twin.gv", compare)
        twin_trace = trace(twin, 5)
        check(twin_trace["planSha256"] == COMPARE_PIN and
              twin_trace["origins"] == base["origins"] and
              twin_trace["sourceSha256"] == base["sourceSha256"] and
              twin_trace["manifestSha256"] != base["manifestSha256"],
              "equal offsets across different file names")
        same_a = source(folder / "DirA", "Compare.gv", compare)
        same_b = source(folder / "DirB", "Compare.gv", compare)
        equal_a = trace(same_a, 5)
        equal_b = trace(same_b, 5)
        # CLI hashes cannot distinguish identical text and manifest at two paths.
        check(equal_a == equal_b, "same-name path identity changed; review the editor binding test")

        spaced = source(folder / "Edit", "Compare.gv", compare.replace("var second =", "var  second ="))
        spaced_trace = trace(spaced, 5)
        spaced_text = spaced.read_bytes().decode("utf-8")
        check(spaced_trace["planSha256"] == COMPARE_PIN and
              spaced_trace["manifestSha256"] == base["manifestSha256"] and
              spaced_trace["sourceSha256"] != base["sourceSha256"] and
              spaced_trace["origins"][30][0] == span(spaced_text, second),
              "whitespace edit did not rebind lexical span")

        crlf_text = compare.replace("public int main(int n) {",
                                    "// 📐 UTF-16 source-location control\npublic int main(int n) {").replace("\n", "\r\n")
        crlf = source(folder / "CRLF", "Compare.gv", crlf_text)
        crlf_trace = trace(crlf, 5)
        check(crlf_trace["planSha256"] == COMPARE_PIN and
              crlf_trace["sourceSha256"] == digest(crlf.read_bytes()) and
              crlf_trace["manifestSha256"] == base["manifestSha256"] and
              crlf_trace["origins"][14][0] == span(crlf_text, first) and
              crlf_trace["origins"][30][0] == span(crlf_text, second) and
              span(crlf_text, "📐")["length"] == 2,
              "CRLF/supplementary UTF-16 locations")

        edited_text = "// comment-only library edit\n" + library_text
        edited_lib = source(folder / "EditedLibrary", "ThermalUnits.gv", edited_text)
        edited_module = folder / "EditedLibrary.module.json"
        edited_module.write_bytes(run("dotnet", args.library, "pack", "ThermalUnits", edited_lib).stdout)
        edited_pin = digest(edited_module.read_bytes())
        check(edited_pin != MODULE_PIN, "source edit retained module pin")
        refused = trace(caller, 5, module_file=edited_module, expected=False)
        check(b"incorrect SHA-256 pin" in refused.stderr, "stale module pin refusal")
        edited_trace = trace(caller, 5, pin=edited_pin, module_file=edited_module)
        check(edited_trace["planSha256"] == COMPARE_PIN and
              edited_trace["sources"][1] == digest(edited_lib.read_bytes()) and
              edited_trace["origins"][14][1] == span(edited_text, narrow, document=1),
              "comment-only module rebind")

        add_first_text = compare.replace("var first = ReadingFahrenheitTenths(CelsiusReadingTenths(n));",
                                         "var first = ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5));")
        add_first_text = add_first_text.replace("var second = ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5));",
                                                "var second = ReadingFahrenheitTenths(CelsiusReadingTenths(n));")
        add_first = source(folder, "AddFirst.gv", add_first_text)
        add_fault = trace(add_first, 2147483647)
        check(add_fault["failure"] == "Overflow" and add_fault["output"] is None and
              event(add_fault, 3, "fault")["operation"] == "Add" and
              add_fault["origins"][2] == [span(add_first_text, "n + 5")] and
              not any(e["operation"] == "Narrow" and e["phase"] == "value"
                      for e in add_fault["events"]), "true first n + 5 overflow")

        reading_trace = trace(reading, 5)
        check(reading_trace["resultSlot"] == 15 and reading_trace["output"] == "329" and
              reading_trace["events"][-1]["slot"] == 15 and
              reading_trace["origins"][14][1] == span(library_text, narrow, document=1),
              "single conversion invented a caller return step")
        wrong = source(folder, "WrongUnits.gv", """namespace WrongNominalClient;
import ThermalUnits;
public int main(int value) {
    var difference = CelsiusDifferenceTenths(value);
    return ReadingFahrenheitTenths(difference);
}
""")
        invalid = trace(wrong, 5, expected=False)
        check(b"MS3058" in invalid.stderr and b"WrongUnits.gv(5,36)" in invalid.stderr,
              "wrong nominal constructor accepted or diagnostic moved")

        # A single pin can hold several source files. Follow a nested
        # helper through a sibling file and then a local private function.
        prices = "namespace Kitchen;\nprivate int Double(int n) {return n+n;}\n" \
                 "public int Price(int n) {return Double(n) + 1;}\n"
        total = "namespace Kitchen;\npublic int Total(int n) {return Price(n) + 2;}\n"
        desk = "namespace Desk;\nimport Kitchen;\npublic int main(int n) {return Total(n);}\n"
        a, b = source(folder, "Price.gv", prices), source(folder, "Total.gv", total)
        diner = source(folder, "Desk.gv", desk)
        for index, pair in enumerate(((a, b), (b, a))):
            packed = run("dotnet", args.library, "pack", "Kitchen", *pair).stdout
            split = folder / f"split{index}.json"
            split.write_bytes(packed)
            pin = digest(packed)
            s = json.loads(packed)["sources"]
            i, j = s.index(prices) + 1, s.index(total) + 1
            nested = trace(diner, 7, pin, split)
            check(nested["output"] == "17" and nested["planSha256"] == digest(link(diner, pin, split).stdout),
                  "multi-source link disagrees with recorded plan")
            check(nested["origins"][1] == [span(desk, "Total(n)"), span(total, "Price(n)", document=j),
                  span(prices, "Double(n)", document=i), span(prices, "n+n", document=i)],
                  "nested call origin order or physical file")
            attempt = desk.replace("return Total(n);", "var v=Attempt(Total(n));return if(v.ok==0){0}else{v.value};")
            recovery = trace(source(folder, "Recovered.gv", attempt), 2147483647, pin, split)
            check(recovery["failure"] is None and recovery["output"] == "0" and
                  event(recovery, 2, "fault")["handledBy"] == "Attempt", "handled failure escaped")

        # The trace path is narrower than general package execution.
        read = "namespace Kitchen; read int Read(int n); public int Total(int n){return Read(n);}"
        wide = "namespace Kitchen; public long Total(int n){return Widen(n);}"
        for body, result_type, error in ((read, "int", b"self-contained pure scoped module"),
                                         (wide, "long", b"pure int main(int)")):
            lib = source(folder, "Rejected.gv", body)
            client = source(folder, "Other.gv", desk.replace("int main", f"{result_type} main"))
            artifact = run("dotnet", args.library, "pack", "Kitchen", lib).stdout
            split.write_bytes(artifact)
            refused = trace(client, 5, digest(artifact), split, expected=False)
            check(error in refused.stderr, "expected a replay profile refusal")
            refused = run("dotnet", args.library, "linked-source-trace", lib, client, missing_input, expected=False)
            check(error in refused.stderr, "editable link read input before rejecting the signature")
        for bad in [b"2147483648", b"-2147483649", b"5\0", b"5\n6", b""]:
            run("dotnet", args.library, "linked-trace", module, MODULE_PIN, caller, "-",
                input_data=bad, expected=False)
        print("PASS linked trace: editable and pinned, optional project, multi-source calls, recovery, hashes, two call sites, two Narrow faults, UTF-16 edits, pin and type refusals")
        print("LIMIT identical same-named source+manifest in two directories yields identical capture JSON; "
              "the editor must bind physical document/session identity separately")


if __name__ == "__main__":
    main()
