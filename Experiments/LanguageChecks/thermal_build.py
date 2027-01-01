# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare imported constants with live temperature conversions.

After building Library and RecordRunner, run python3 -IB Experiments/LanguageChecks/thermal_build.py
Pass --requests PATH to GiveLocalRequests.dll for checked and prepared package cases.
Add --targets to compare checked batch, CIL JIT and Node Wasm with a rational oracle.
"""
import argparse
from fractions import Fraction
import hashlib
import json
from pathlib import Path
import random
import runpy
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]
SOURCE = ROOT / "examples/learn/Temperature/ThermalUnits.gv"
PIN = "0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9"
EDIT_PIN = "bd59ba4a8316af763501d52008bbddd47a0503c8044d933218c4891ab76f31f8"
LIMITS = {"Reading": (-1193046649, 1193046293), "Difference": (-1193046471, 1193046471)}
CLIENT = """namespace Check{kind};
import ThermalUnits;

private const int Reference = {reference};

public int main(int n) {{
    var live = {kind}FahrenheitTenths(Celsius{unit}Tenths(n));
    return Require(n != -179 || live == Reference, live);
}}
"""


def run(tool, *args, data=b"", error=None):
    p = subprocess.run(["dotnet", tool, *args], input=data, capture_output=True, timeout=30)
    if error is None:
        assert p.returncode == 0 and not p.stderr, p
    else:
        assert p.returncode == 1 and not p.stdout and p.stderr, p
        if error:
            assert error in p.stderr, p
    return p.stdout


def sha(data):
    return hashlib.sha256(data).hexdigest()


def converted(n, offset):
    numerator = 9 * n + offset
    # Python // floors a negative quotient. Give drops its fractional part.
    return (1 if numerator >= 0 else -1) * (abs(numerator) // 5)


def check_arithmetic(events, n, offset):
    value = converted(n, offset)
    overflow = not -(2**31) <= value < 2**31
    expected = [("Mul", str(n * 9))]
    if offset:
        expected.append(("Add", str(n * 9 + offset)))
    expected.extend([("Div", str(value)), ("Narrow", "Overflow" if overflow else str(value))])
    actual = [(e["operation"], e["value"]) for e in events if e["operation"] in ("Mul", "Add", "Div", "Narrow")]
    assert actual == expected, (n, actual, expected)
    return None if overflow else str(value)


def target_rows(offset, *, stale_reference=False):
    # int(Fraction) truncates toward zero. Keep this independent of both the
    # emitted plan and the integer division code used to check trace events.
    def answer(n):
        value = int(Fraction(9 * n + offset, 5))
        if not -(2**31) <= value < 2**31:
            return "1,0"
        if stale_reference and n == -179:
            assert value == -1
            return "4,0"
        return f"0,{value}"

    inputs = set(range(-1024, 1025))
    for pair in LIMITS.values():
        for bound in pair:
            inputs.update(range(bound - 5, bound + 6))
    inputs.update([-(2**31), 2**31 - 1])
    rng = random.Random(731)
    inputs.update(rng.randrange(-(2**31), 2**31) for _ in range(512))
    for n in sorted(inputs):
        yield str(n), answer(n)
    for bad in ("", "+", "4,5", "4 ", "-2147483649", "2147483648", "9" * 8200):
        yield bad, "5,0"
    for encoded in ("+00042", "-0179", "0"):
        yield encoded, answer(int(encoded))


def targets(folder, plan, offset, *, stale_reference=False):
    deploy = runpy.run_path(str(ROOT / "Experiments/NumericHost/check.py"))["deploy"]
    deploy(folder / plan.stem, plan, target_rows(offset, stale_reference=stale_reference), ["int"], False)


def check(args, folder, source, module, pin, kind, offset, *, edited=False):
    entry = f"Check{kind}.main"
    caller = folder / (kind + ".gv")
    caller.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=caller.name)))
    binding = ("--module", module, pin)
    low, high = LIMITS[kind]

    def conversion(n):
        return f"{kind}FahrenheitTenths(Celsius{kind}Tenths({n}))"

    def build(n=-179, *, skipped=False, swap=False):
        reference = "Choose(false)" if skipped else conversion(n)
        unit = ("Difference" if kind == "Reading" else "Reading") if swap else kind
        text = CLIENT.format(kind=kind, reference=reference, unit=unit)
        if skipped:
            text += f"""
private int Choose(bool tooHot) {{
    if (tooHot) {{ return {conversion(high + 1)}; }}
    return {conversion(n)};
}}
"""
        caller.write_bytes(text.encode())
        direct = json.loads(run(args.library, "project-build-trace", "--source", source, caller))
        sealed = json.loads(run(args.library, "project-build-trace", *binding, caller))
        assert direct["librarySha256"] == sha(source.read_bytes()) and direct["moduleSha256"] is None
        assert direct["sources"] == [sha(caller.read_bytes()), sha(source.read_bytes())]
        assert sealed == dict(direct, librarySha256=None, libraryManifestSha256=None, moduleSha256=pin)
        assert not direct["truncated"]
        expected = None
        if swap:
            expected = "MS3058"
            site = direct["diagnostic"]["site"]
            assert site["document"] == 0 and text[site["start"]:][:site["length"]] == f"Celsius{unit}Tenths(n)"
        else:
            events = [e for e in direct["events"] if e["initializer"] == "Reference"]
            result = check_arithmetic(events, n, offset)
            narrow, = [e for e in events if e["operation"] == "Narrow"]
            assert narrow["site"]["document"] == 1 and narrow["initializerSite"]["document"] == 0
            assert narrow["site"]["line"] == (14 if kind == "Reading" else 19)
            if result is None:
                expected = "GV2015"
                assert narrow["phase"] == "fault" and direct["diagnostic"]["site"] == narrow["initializerSite"]
                assert not any(e["operation"] == "Freeze" for e in events)
            else:
                assert (events[-1]["operation"], events[-1]["value"]) == ("Freeze", result)
                if skipped:
                    assert all(e["value"] != str(high + 1) for e in events)
        assert direct["success"] is (expected is None)
        assert (direct["diagnostic"] or {}).get("code") == expected
        error = expected.encode() if expected else None
        command = ("package", "--entry", entry)
        package = run(args.library, *command, source, caller, error=error)
        pinned = run(args.library, *command, *binding, caller, error=error)
        assert pinned == package
        if error:
            run(args.library, "link", module, pin, caller, error=error)
        return package

    if not edited:
        build(swap=True)
        build(low - 1)
        build(high + 1)
        build(skipped=True)
    package = build()
    plan = folder / (kind + ("-revised" if edited else "-reference") + ".plan")
    plan.write_bytes(run(args.library, "link", module, pin, caller))
    rows = [-179, -178, -177, -1, 0, 10] if edited else [
        low - 1, low, -179, -178, -177, -1, 0, 10, high, high + 1]
    cases = []
    for n in rows:
        data = str(n).encode()
        trace = json.loads(run(args.library, "linked-trace", module, pin, caller, "-", data=data))
        assert trace["planSha256"] == sha(plan.read_bytes()) and not trace["truncated"]
        result = check_arithmetic(trace["events"], n, offset)
        if n == -179:
            comparison, = [e for e in trace["events"] if e["operation"] == "Same"]
            assert comparison["value"] == "true"
        assert trace["output"] == result and trace["failure"] == ("Overflow" if result is None else None)
        if result is None:
            # The structured trace identifies the fault. Runner stderr is localized.
            run(args.runner, plan, "-", data=data, error=b"")
            cases.append(dict(input=str(n), failure="Overflow"))
        else:
            observed = json.loads(run(args.runner, plan, "-", data=data))
            assert observed == result, (kind, n, observed, result)
            cases.append(dict(input=str(n), value=result))
    if args.requests:
        flags = ("--entry", entry, *binding, caller)
        report = json.loads(run(args.requests, "--package", "inspect", *flags))
        assert report["identity"]["packageSha256"] == sha(package)
        caller.with_suffix(".gv.tests.json").write_text(json.dumps(dict(schema="give.tests.v1", cases=cases)))
        reply = run(args.requests, "--package", "test", *flags)
        assert f"{len(cases)} cases, checked and prepared".encode() in reply, reply
    if args.targets:
        if not edited:
            saved = folder / (kind + "-lesson.plan")
            saved.write_bytes(run(args.library, "link", module, pin, SOURCE.with_name(caller.name)))
            targets(folder, saved, offset)
        if edited and kind == "Difference":
            # The offset changed only in Reading. Check reuse against the
            # exact Difference plan already exercised on all three targets.
            assert plan.read_bytes() == (folder / "Difference-reference.plan").read_bytes()
        else:
            targets(folder, plan, offset)
    print(f"{entry} reference {converted(-179, offset)}, {len(rows)} live cases, pin {pin[:12]}")


def test(args, folder):
    def pack(source, pin):
        module = folder / (pin + ".json")
        module.write_bytes(run(args.library, "pack", "ThermalUnits", source))
        assert sha(module.read_bytes()) == pin
        return module

    original = pack(SOURCE, PIN)
    for kind in LIMITS:
        check(args, folder, SOURCE, original, PIN, kind, 1600 if kind == "Reading" else 0)
    edited = folder / SOURCE.name
    edited.write_bytes(SOURCE.read_bytes().replace(b"1600L", b"1605L"))
    edited.with_suffix(".gv.json").write_bytes(SOURCE.with_suffix(".gv.json").read_bytes())
    revised = pack(edited, EDIT_PIN)
    caller = folder / "Reading.gv"
    for module, stale in ((revised, PIN), (original, EDIT_PIN)):
        run(args.library, "project-build-trace", "--module", module, stale, caller, error=b"MS5299")
        run(args.library, "link", module, stale, caller, error=b"MS5299")
    check(args, folder, edited, revised, EDIT_PIN, "Reading", 1605, edited=True)
    check(args, folder, edited, revised, EDIT_PIN, "Difference", 0, edited=True)
    old = json.loads(run(args.library, "linked-trace", original, PIN, caller, "-", data=b"-179"))
    assert old["output"] == "-2" and old["failure"] is None
    if args.targets:
        # Hard-code the old reference into the revised caller to prove the
        # comparison actually runs and the other inputs bypass that guard.
        caller.write_text(CLIENT.format(kind="Reading", unit="Reading", reference="-2"))
        stale = folder / "Reading-stale.plan"
        stale.write_bytes(run(args.library, "link", revised, EDIT_PIN, caller))
        targets(folder, stale, 1605, stale_reference=True)


if __name__ == "__main__":
    if not __debug__:
        raise RuntimeError("Run without -O to enable graph and result checks")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--library", type=Path, default=ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll")
    parser.add_argument("--runner", type=Path, default=ROOT / "Experiments/RecordRunner/bin/Release/net10.0/RecordRunner.dll")
    parser.add_argument("--requests", type=Path, help="Also test checked and prepared retained packages")
    parser.add_argument("--targets", action="store_true", help="Also check batch, JIT and Node Wasm")
    with tempfile.TemporaryDirectory(prefix="give-thermal-") as directory:
        test(parser.parse_args(), Path(directory))
