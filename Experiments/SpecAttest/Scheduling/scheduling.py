# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Offline Scheduling CLI gate. Use with an absolute path to Apps.dll."""

import argparse
import hashlib
import json
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

from observations import probes, require, verify

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[2]
# Share CLI plumbing with the adjacent suite. The scheduling oracle is separate.
sys.path.insert(0, str(HERE.parent / "Apps"))
from gate import digest, invoke, unique, write_source

APPS = ("trip", "trip-serial", "slow-quote", "fixed", "external", "immediate")
INVALID = {
    "zero": ["0"], "negative": ["-1"], "above": ["257"], "fraction": ["1.5"],
    "missing": [], "duplicate": ["1", "--max-reads", "2"],
}


def fixture(name, refs):
    if name == "immediate":
        return """
int main() {
    var waiting = read(input.waiting);
    var fast = read(input.fast);
    var shown = write(output.total, fast);
    return shown;
}
""", {
            "title": "Immediate", "description": "An immediate input uses no delayed slot.",
            "inputs": [
                {"name": "waiting", "label": "Waiting", "value": 2, "delayMs": 180},
                {"name": "fast", "label": "Fast", "value": 7},
            ],
            "outputs": {"total": "Total"},
        }

    base = "slow-quote" if name in ("fixed", "external") else name
    source = ROOT / "examples" / "apps" / (base + ".msf")
    path = source.with_suffix(".app.json")
    refs.append("original-manifest-sha256:" + digest(path))
    manifest = json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
    for item in manifest["inputs"]:
        require(item["delayMs"] > 0, "sample requires delayed inputs")
        # Scale all positive sample delays by the same factor in scratch.
        item["delayMs"] = max(1, item["delayMs"] // 12)
        if item["name"] == "remote":
            require(item.get("provider") == "timer" and "cancelable" not in item, "expected implicit timer")
            if name == "fixed":
                item["cancelable"] = False
            if name == "external":
                del item["provider"]
    return source.read_text(encoding="utf-8-sig"), manifest


def check_package(name, package, manifest):
    original = {i["name"]: i for i in manifest["inputs"]}
    resolved = package["manifest"]["inputs"]
    require([i["name"] for i in resolved] == list(original), "changed inputs")
    for item in resolved:
        key = item["name"]
        require(item["delayMs"] == original[key].get("delayMs", 0), f"delay changed for {key}")
        require(item["provider"] == original[key].get("provider", "external"), f"wrong provider for {key}")
        require(item["cancelable"] is (name == "slow-quote" and key == "remote"), f"wrong policy for {key}")
    graph = package["graph"]
    require(len(graph["nodes"]) == len({n["id"] for n in graph["nodes"]}), "duplicate node")
    reads = [n for n in graph["nodes"] if n["op"] == "read"]
    require(sorted(n["resource"] for n in reads) == sorted(original), "sample input mismatch")
    if name.startswith("trip"):
        require(len(reads) == 3 and len({n["function"] for n in reads}) == 3, "expected three helper reads")
    writes = [n for n in graph["nodes"] if n["op"] == "write"]
    require(len(writes) == 1 and writes[0]["resource"] == "total"
            and graph["outputs"]["result"] == writes[0]["id"], "expected one total write as result")


def execute(dll, work):
    common = [f"{p.name}-sha256:{digest(p)}" for p in
              (dll, dll.with_name("Monad.Simulation.dll"), dll.with_name("Monad.Compiler.dll"), dll.with_name("Monad.Computation.dll")) if p.is_file()]
    groups = {}

    def record(group, label, action):
        try:
            detail = action()
            passed = True
        except (ValueError, KeyError, IndexError, TypeError, OSError, subprocess.TimeoutExpired) as exc:
            detail = str(exc).replace(str(work), "<scratch>") or type(exc).__name__
            passed = False
        print(f"{label}: {detail}", file=sys.stderr)
        groups.setdefault(group, []).append({
            "kind": "test_" + label.replace("-", "_"), "status": "passed" if passed else "failed",
            "refs": [f"VER-MSH-SCHED-{group:04d}", *common, *refs], "summary": detail,
        })
        return passed

    for name in APPS:
        refs = []
        output = work / name

        def build():
            nonlocal package
            source, manifest = fixture(name, refs)
            path = write_source(work, name, source, manifest)
            refs.extend(["source-sha256:" + digest(path), "manifest-sha256:" + digest(path.with_suffix(".app.json"))])
            invoke(dll, "build", path, output)
            meta = output / "app.json"
            refs.append("package-sha256:" + digest(meta))
            package = json.loads(meta.read_text(encoding="utf-8-sig"), object_pairs_hook=unique)
            check_package(name, package, manifest)
            return "Compiled and verified read policy."

        package = None
        if not record(4, "build_" + name, build):
            continue

        def run(case):
            stdout = invoke(dll, "exec", output, "--json", *case.options())
            return verify(case, package, json.loads(stdout, object_pairs_hook=unique))

        for case in probes():
            if case.app == name:
                record(case.group, case.name, lambda: run(case))

        if name == "trip":
            for label, args in INVALID.items():
                def reject():
                    stdout = invoke(dll, "exec", output, "--json", "--max-reads", *args, expected=1)
                    require(not stdout.strip(), "execution output for invalid limit")
                    return "Rejected invalid limit with exit 1."
                record(5, "invalid_" + label, reject)
    return groups


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dll", type=Path)
    dll = parser.parse_args().dll
    if not dll.is_absolute() or not dll.is_file():
        parser.error("expected absolute path to a built Apps.dll")
    (ROOT / "tmp").mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=ROOT / "tmp", prefix="scheduling-") as work:
        groups = execute(dll, Path(work))

    now = datetime.now(timezone.utc)
    version = hashlib.sha256(b"".join(p.read_bytes() for p in (
        HERE / "scheduling.py", HERE / "observations.py", HERE.parent / "Apps" / "gate.py"))).hexdigest()
    print(json.dumps({
        "snapshot_id": now.strftime("scheduling-%Y%m%dT%H%M%S%fZ"), "generated_at": now.isoformat(),
        "producer": {"name": "Compiled scheduling oracle", "version": version},
        "requirements": [{"requirement_id": f"REQ-MSH-SCHED-{group:04d}", "observations": entries}
                         for group, entries in sorted(groups.items())],
    }, indent=2))
    entries = [entry for group in groups.values() for entry in group]
    passed = sum(e["status"] == "passed" for e in entries)
    expected = len(APPS) + len(INVALID) + len(list(probes()))
    print(f"{passed}/{expected} passed, {expected - len(entries)} unavailable", file=sys.stderr)
    return 0 if passed == len(entries) == expected else 1


if __name__ == "__main__":
    sys.exit(main())
