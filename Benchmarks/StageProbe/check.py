"""Audit a StageProbe result and challenge the probe on disposable input copies."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
from statistics import median
import subprocess
import tempfile


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def check(folder, report):
    manifest = folder / "evidence.json"
    evidence = json.loads(manifest.read_bytes())
    require(report["schema"] == "give.stage-probe.v1" and report["evidenceSha256"] == digest(manifest)
            and report["workers"] == 1 and report["indexBytes"] == 0 and report["warmups"] == 4
            and report["pairs"] == 6 and report["faultControls"] == 8, "Unexpected source or measurement settings")
    rows = evidence["empty_controls"] + evidence["cases"]
    by_key = {(r["mode"], r["rows"], r["target_percent"]): r for r in rows}
    require(len(rows) == len(by_key) == len(report["cases"]) == 10, "Incomplete case matrix")
    for case in report["cases"]:
        mode, count, rate = case["mode"], case["rows"], case["targetPercent"]
        row = by_key.pop((mode, count, rate))
        path = folder / f"rows-{count}-{rate}.jsonl"
        require(case["planSha256"] == evidence["plans"][mode] == digest(folder / f"{mode}.json")
                and case["inputSha256"] == row["sha256"] == digest(path), "Identity mismatch")

        # Independently follow the two filters and maps in Case.gv over the actual input.
        lines = path.read_bytes().splitlines()
        require(len(lines) == count, "Wrong row count")
        total = calls = matches = 0
        for line in lines:
            x = int(line)
            calls += 1
            if x < 0:
                continue
            shifted = 3 * x - 7
            if shifted < 1_000_000:
                total += 2 * shifted + 1
                matches += 1
                if mode == "take10" and matches == 10:
                    break
        require(calls == row["logical"]["rows_needed"] == case["expectedCalls"] ==
                case["interpretedCalls"] == case["emittedCalls"], "Decoder demand mismatch")
        require(total == row["logical"]["sum"] == case["sum"], "Incorrect reduction")
        expected = {"jq": str(total), "give": json.dumps([str(total)])}
        require({s["arm"] for s in row["samples"]} == expected.keys()
                and all(s["output"] == expected[s["arm"]] for s in row["samples"]),
                "Source application outputs disagree")
        samples = case["samples"]
        order = [(i, arm) for i in range(report["pairs"])
                 for arm in (("cil", "interpreter") if i % 2 else ("interpreter", "cil"))]
        require([(s["pair"], s["engine"]) for s in samples] == order, "Pair order changed")
        for engine in ("interpreter", "cil"):
            for field in ("wallNs", "allocatedBytes"):
                values = [s[field] for s in samples if s["engine"] == engine]
                require(min(values) >= 0 and median(values) == case["medians"][engine][field],
                        "Incorrect measurement summary")


def challenge(dll, source, temp):
    for path in [source / "full.json", source / "take10.json", *source.glob("rows-*.jsonl")]:
        shutil.copyfile(path, temp / path.name)
    raw = (source / "evidence.json").read_bytes()
    manifest = temp / "evidence.json"
    manifest.write_bytes(raw)
    rejected = []

    def reject(reason):
        result = subprocess.run(["dotnet", dll, temp], capture_output=True, timeout=60)
        require(result.returncode == 1 and not result.stdout and reason.encode() in result.stderr,
                f"Expected rejection for {reason}, saw {result.stderr!r}")
        rejected.append(reason)

    for name in ("full.json", "rows-4096-1.jsonl"):
        path = temp / name
        path.write_bytes(path.read_bytes() + b" ")
        reject(f"SHA-256 mismatch for {name}")
        shutil.copyfile(source / name, path)
    doc = json.loads(raw)
    doc["empty_controls"][0]["logical"]["sum"] += 1
    manifest.write_text(json.dumps(doc))
    reject("Wrong reduction")
    doc = json.loads(raw)
    prefix = next(r for r in doc["cases"] if r["mode"] == "take10")
    prefix["logical"]["rows_needed"] += 1
    prefix["logical"]["undemanded_rows"] -= 1
    manifest.write_text(json.dumps(doc))
    reject("Decoder calls differ")
    return rejected


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("dll", "directory", "result"):
        parser.add_argument(name, type=Path)
    args = parser.parse_args()
    output = json.loads(args.result.read_bytes())
    check(args.directory, output)
    names = ("StageProbe.dll", "Monad.Computation.dll", "Monad.Library.dll",
             "Monad.MapExecution.dll", "RecordBcl.dll", "Monad.Runtime.dll")
    require(args.dll.name == names[0] and output["binaries"] ==
            {name: digest(args.dll.parent / name) for name in names}, "Build identity changed")
    with tempfile.TemporaryDirectory(dir="tmp") as scratch:
        rejected = challenge(args.dll, args.directory, Path(scratch))
    print(json.dumps(dict(ok=True, cases=len(output["cases"]), rejected=rejected,
                          resultSha256=digest(args.result))))
