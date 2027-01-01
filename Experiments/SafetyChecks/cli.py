# SPDX-FileCopyrightText: Samuel McAravey
# SPDX-License-Identifier: Apache-2.0

"""Exercise source and retained safety queries without promoting assumptions."""
import itertools
import json
import math
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

ROOT = Path(__file__).resolve().parents[2]
CLI = ROOT / "Experiments/Library/bin/Release/net10.0/Monad.Library.dll"
DIVISION = ROOT / "Experiments/TotalityCases/Division.gv"
MIN, MAX = -(1 << 31), (1 << 31) - 1


def command(*args, reject=False):
    proc = subprocess.run(["dotnet", CLI, *args], cwd=ROOT, capture_output=True, check=False)
    if reject:
        assert proc.returncode == 1 and not proc.stdout and proc.stderr, proc
    else:
        assert proc.returncode == 0 and not proc.stderr, proc.stderr
    return proc.stdout


def query(*args):
    record = json.loads(command("explain-safety", *args))
    assert record["schema"] == "give.safety.v1"
    assert record["kind"] == ("calls" if args[0] == "--entry" else "divisions")
    evidence = record["evidence"]
    if evidence["unknownReason"] is not None:
        assert not any(evidence.get(k) for k in ("sites", "cover", "cases"))
        return evidence

    def size(box):
        return math.prod(d["high"] - d["low"] + 1 for d in box)

    domain = [{"low": 0, "high": 1} if kind == "bool" else {"low": MIN, "high": MAX}
              for kind in record["inputs"]]
    assert evidence["domain"] == domain
    boxes = [part["box"] for part in evidence["cover"]]
    for part in boxes:
        assert len(part) == len(domain)
        assert all(d["low"] <= x["low"] <= x["high"] <= d["high"] for x, d in zip(part, domain))
    for left, right in itertools.combinations(boxes, 2):
        assert any(a["high"] < b["low"] or b["high"] < a["low"] for a, b in zip(left, right))
    assert sum(map(size, boxes)) == size(domain)
    return evidence


def main():
    with TemporaryDirectory() as scratch:
        root = Path(scratch)
        source = root / "Ratio.gv"
        raw = "record Ratio{int x; int y;} int main(Ratio q){return q.x / q.y;}"
        source.write_text(raw, encoding="utf-8")
        report = query(source)
        site, = report["sites"]
        assert raw[site["span"]["start"]:site["span"]["end"]] == "q.x / q.y"
        for key, divisor in (("overflow", -1), ("zero", 0)):
            prop = site[key]
            assert site["demanded"] and prop["verdict"] == "Witness"
            point = prop["witness"]
            assert point["failure"] == prop["hazard"] and point["slot"] == site["slot"]
            assert point == report["cover"][point["partition"]]["firstFailure"]
            assert point["inputs"][1] == divisor
            if divisor == -1:
                assert point["inputs"][0] == MIN
        assert "budget" in query(source, "--budget", "0")["unknownReason"]
        for value in ("-1", "1.5", "500001", "oops"):
            command("explain-safety", source, "--budget", value, reject=True)

        adjacent = root / "Ratio.gv.json"
        adjacent.write_text(json.dumps({"schema": "give.project.v3", "source": source.name}))
        assert report == query(adjacent) == query(source)
        before = command("project-plan", source)
        source.write_text(raw.replace("q.x / q.y", "q.x * q.y"))
        assert query(source)["unknownReason"]
        source.write_text("long main(long x){return x;}")
        assert query(source)["unknownReason"]
        source.write_text("int main(){return missing;}")
        command("explain-safety", source, reject=True)
        source.write_text(raw)
        adjacent.write_text(json.dumps({"schema": "give.project.v3", "source": "Other.gv"}))
        command("explain-safety", source, reject=True)
        adjacent.write_text(json.dumps({"schema": "give.project.v3", "source": source.name}))
        assert query(source) == report and command("project-plan", source) == before

        package = root / "division.json"
        package.write_bytes(command("package", DIVISION))
        prior = package.read_bytes()
        for name, faults in {
            "Raw": {"DivisionByZero", "Overflow"}, "Exact": {"Contract"},
            "Demand": {"DivisionByZero", "Overflow"}, "Nonzero": {"Contract", "Overflow"}, "OrZero": set(),
        }.items():
            result = query("--entry", package, "Division." + name)
            assert result["verdict"] == ("Witness" if faults else "Proved")
            assert {p["witness"]["failure"] for p in result["cover"] if p["witness"]} == faults
            if name == "Demand":
                assert all(not p["witness"] or p["witness"]["inputs"][0] == 1 for p in result["cover"])
        assert query("--entry", package, "Division.Raw", "--budget", "1")["verdict"] == "Unknown"
        command("explain-safety", "--entry", package, "Division.Choose", reject=True)
        assert package.read_bytes() == prior
        package.write_bytes(b"{}")
        command("explain-safety", "--entry", package, "Division.Raw", reject=True)
    print("PASS safety CLI, exact coverage, checked failures, five retained exports, budget and stale advice controls")


if __name__ == "__main__":
    main()
