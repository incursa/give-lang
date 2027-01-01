# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Offline Apps.dll package and execution checks. No compiler or Manager imports."""

import argparse
import hashlib
import json
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

from cases import cases, demand_program
from oracle import require, verify

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
EXAMPLES = ("calculator", "quote", "shared-quote", "dashboard", "dashboard-serial")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def unique(pairs):
    result = {}
    for key, value in pairs:
        require(key not in result, f"duplicate JSON key {key}")
        result[key] = value
    return result


def invoke(dll, *args, expected=0, text=""):
    proc = subprocess.run(["dotnet", str(dll), *map(str, args)], cwd=ROOT, input=text,
                          capture_output=True, encoding="utf-8", timeout=45, check=False)
    if proc.returncode != expected:
        detail = (proc.stderr or proc.stdout).strip()[:240]
        raise ValueError(f"{args[0]} exit {proc.returncode}, expected {expected}: {detail}")
    return proc.stdout


def check_package(folder):
    for filename in ("app.dll", "app.wasm", "app.json", "index.html"):
        path = folder / filename
        require(path.is_file() and path.stat().st_size, f"missing or empty {filename}")
    require((folder / "app.dll").read_bytes().startswith(b"MZ"), "missing PE signature")
    require((folder / "app.wasm").read_bytes().startswith(b"\x00asm\x01\x00\x00\x00"), "missing Wasm v1 header")
    require(isinstance(json.loads((folder / "app.json").read_text(encoding="utf-8-sig"),
                                  object_pairs_hook=unique), dict), "invalid app.json")


def write_source(work, name, source, manifest):
    path = work / (name + ".msf")
    path.write_text(source, encoding="utf-8")
    path.with_suffix(".app.json").write_text(json.dumps(manifest), encoding="utf-8")
    return path


def execute(dll, work):
    """Run all independent probes even when one app cannot build."""
    refs = ["cli-sha256:" + digest(dll)]
    for filename in ("Monad.Simulation.dll", "Monad.Compiler.dll", "Monad.Computation.dll"):
        path = dll.with_name(filename)
        if path.is_file():
            refs.append(filename + "-sha256:" + digest(path))
    groups = {}

    def record(rule, name, action, extra=()):
        try:
            action()
            error = None
        except (OSError, subprocess.TimeoutExpired, ValueError, TypeError, KeyError, OverflowError) as exc:
            error = str(exc).replace(str(work), "<scratch>") or type(exc).__name__
        print(f"{name}: {error or 'PASS'}", file=sys.stderr)
        groups.setdefault(rule, []).append({
            "kind": "test_" + name.replace("-", "_"),
            "status": "failed" if error else "passed",
            "refs": [f"VER-MSH-APPS-{rule:04d}", *refs, *extra],
            "summary": error or f"Matched {name} oracle.",
        })
        return error is None

    def run(case):
        output = invoke(dll, "exec", work / case.app, "--json", *case.args)
        verify(case, json.loads(output, object_pairs_hook=unique))

    inputs = {name: ROOT / "examples" / "apps" / (name + ".msf") for name in EXAMPLES}
    for name in ("shared", "ordinary"):
        inputs[name] = write_source(work, name, *demand_program(name == "shared"))
    matrix = list(cases())
    for name, source in inputs.items():
        manifest = source.with_suffix(".app.json")
        folder = work / name
        hashes = []

        def build():
            hashes.extend(["source-sha256:" + digest(source), "manifest-sha256:" + digest(manifest)])
            invoke(dll, "build", source, folder)
            check_package(folder)
            hashes.append("package-sha256:" + digest(folder / "app.json"))

        if not record(1, "build_" + name, build, hashes):
            continue
        for case in matrix:
            if case.app == name:
                record(case.rule, name + "_" + case.name, lambda: run(case), hashes)
        if name == "calculator":
            def console():
                output = invoke(dll, "exec", folder, text="19\n2\n4\nq\n")
                require("Answer: 15\n" in output and "Result: 15 " in output, "wrong console subtraction")

            record(2, "console_order", console, hashes)
            for test, override in (("unknown_input", "notaninput=1"), ("overflow_input", "left=2147483648")):
                record(8, test, lambda: invoke(dll, "exec", folder, "--json", override, expected=1), hashes)

    # Each negative differs from a successfully built control in one property.
    if any(e["kind"] == "test_build_shared" and e["status"] == "passed" for e in groups[1]):
        for name in ("instant_cancelable", "reused_read"):
            source, manifest = demand_program(True)
            if name == "instant_cancelable":
                manifest["inputs"][1]["delayMs"] = 0
            else:
                source = source.replace("var early =", "var again = read(remote); var early =")
            invalid = write_source(work, name, source, manifest)
            record(8, name, lambda: invoke(dll, "build", invalid, work / name, expected=1),
                   ["source-sha256:" + digest(invalid),
                    "manifest-sha256:" + digest(invalid.with_suffix(".app.json"))])
    return groups


def snapshot(groups):
    now = datetime.now(timezone.utc)
    version = hashlib.sha256(b"".join((HERE / filename).read_bytes()
                                      for filename in ("gate.py", "cases.py", "oracle.py"))).hexdigest()
    return {
        "snapshot_id": "apps-" + now.strftime("%Y%m%dT%H%M%S%fZ"),
        "generated_at": now.isoformat(),
        "producer": {"name": "Compiled apps CLI oracle", "version": version},
        "requirements": [{"requirement_id": f"REQ-MSH-APPS-{rule:04d}", "observations": entries}
                         for rule, entries in sorted(groups.items())],
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path, help="absolute path to Apps.dll")
    dll = parser.parse_args().dll
    if not dll.is_absolute() or not dll.is_file():
        parser.error("provide the absolute path to a built Apps.dll")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="app-probes-", dir=ROOT / "tmp") as temp:
        groups = execute(dll, Path(temp))
    print(json.dumps(snapshot(groups), indent=2))
    entries = [e for group in groups.values() for e in group]
    expected = len(EXAMPLES) + 2 + len(list(cases())) + 5
    passed = sum(e["status"] == "passed" for e in entries)
    print(f"{passed}/{expected} passed, {expected - len(entries)} unavailable", file=sys.stderr)
    return 0 if passed == len(entries) == expected else 1


if __name__ == "__main__":
    sys.exit(main())
