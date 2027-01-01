# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Compare current checked builds to the measured kernels, without timing or executing them."""
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import gzip
import json
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
LIBRARY = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
MATCHED = ROOT / "Benchmarks/Matched/Give"
PERIOD = ROOT / "examples/periods"


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def compiler(*args):
    return subprocess.check_output(["dotnet", LIBRARY, *args], cwd=ROOT, timeout=60)


def archive(name):
    return json.loads(gzip.decompress((ROOT / "Benchmarks" / name).read_bytes()))


def inspect(work, name, source, revision, expected):
    plan = work / (name + ".json")
    plan.write_bytes(source)
    target = work / name
    compiler("compile-plan", "--target", "cil,wasm", plan, target)
    actual = json.loads(compiler("explain-plan", plan))
    dll, wasm = target / "GiveNumeric.dll", target / "GiveNumeric.wasm"
    api = json.loads((target / "api.json").read_bytes())
    if (actual["schema"] != "give.lowering.v1" or actual["api"] != api or
            actual["targets"] != ["cil", "wasm"] or actual["strategy"] != "checked-numeric" or
            actual["assemblyBytes"] != dll.stat().st_size or actual["wasmBytes"] != wasm.stat().st_size or
            api["planSha256"] != digest(plan) or api["wasmSha256"] != digest(wasm) or
            api["assemblySha256"] != digest(dll)):
        raise ValueError("Build and inspection disagree for " + name)
    differences = sorted(k for k in expected.keys() | api.keys() if expected.get(k) != api.get(k))
    return dict(measured=revision, differences=differences, lowering=actual)


def compare(work):
    pins = archive("MatchedDelta/evidence.json.gz")["pins"]
    builds = {}
    for family, domain in pins["domains"].items():
        recorded = domain["new"]
        expected = dict(recorded["api"], planSha256=recorded["plan.json"],
                        assemblySha256=recorded["kernel/GiveNumeric.dll"],
                        wasmSha256=recorded["kernel/GiveNumeric.wasm"])
        source = compiler("project-plan", MATCHED / (family + ".gv.json"))
        builds[family] = inspect(work, family, source, pins["candidate"], expected)
        checks = builds[family]["lowering"]["numeric"]["checks"]
        if len(checks) != recorded["checks"] or sum(c["proven"] for c in checks) != recorded["proven"]:
            builds[family]["differences"].append("proofCounts")

    period = archive("Preview/release-evidence/period.json.gz")
    module = work / "time.json"
    module.write_bytes(compiler("pack", "Incursa.Time", PERIOD / "Instants.gv", PERIOD / "Periods.gv"))
    source = compiler("link", module, digest(module), PERIOD / "Intersection.gv")
    recorded = period["runs"]["preview-a"]["build"]
    builds["period"] = inspect(work, "period", source, period["revisions"]["preview"], recorded["api"])
    if digest(module) != recorded["module"]:
        builds["period"]["differences"].append("module")
    if set(builds) != {"alpha", "capacity", "civil", "orient", "route", "period"}:
        raise ValueError("Incomplete kernel set")
    return builds


if __name__ == "__main__":
    (ROOT / "tmp").mkdir(exist_ok=True)
    with TemporaryDirectory(dir=ROOT / "tmp") as tmp:
        builds = compare(Path(tmp))
    print(json.dumps(builds, indent=2, sort_keys=True))
    # A later compiler can legitimately differ. Keep the measured pins and
    # distinguish that change from an invalid manifest or a failed build.
    for key, result in builds.items():
        difference = result["differences"]
        print(key, result["measured"][:7], "changed " + ", ".join(difference) if difference
              else "matches measured artifacts", file=sys.stderr)
