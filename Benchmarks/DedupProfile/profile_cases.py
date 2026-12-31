"""Generated data only. Verify outputs before reporting stage diagnostics."""
import argparse
import json
import math
from pathlib import Path
import platform
import statistics
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
WORK = HERE.parents[1] / "tmp" / "dedup-profile"
BIN = WORK / "bin"
sys.path.insert(0, str(HERE.parent / "Dedup"))
from measure import PIN, VECTORS, controls, sha


def require(ok, error):
    if not ok:
        raise ValueError(error)


def validate(row, name, cuts, raw, native_hash):
    require(row["verified"] and row["input_sha256"] == sha(raw), "Input or control mismatch")
    require(row["decisions_sha256"] == VECTORS[name][cuts == "pthreads"], "Wrong decisions")
    if native_hash:
        require(row["output_sha256"] == native_hash, "Archive differs from native")
    for sample in row["samples"]:
        m = sample["measured"]
        pieces = m["eighths"]
        require(len(pieces) == 8 and pieces[-1]["through_chunk"] == row["chunks"], "Missing chunks")
        require(sum(s["literals"] for s in pieces) == row["unique"], "Literal count differs")
        for s in pieces + [m["head"], m["tail"], m["all"]]:
            require(s["scan_unoverlapped_ms"] <= s["scan_ms"] <= s["wall_ms"], "Bad scan overlap")
            if row["workers"] == 1:
                require(s["scan_unoverlapped_ms"] == s["scan_ms"], "Unexpected serial overlap")
        for key in ("wall_ms", "cpu_ms", "scan_ms", "scan_unoverlapped_ms", "project_ms", "decide_ms", "deflate_ms",
                    "commit_ms", "coordinator_other_ms", "observed_wait_ms"):
            require(all(s[key] >= 0 for s in pieces), "Negative " + key)
            require(math.isclose(sum(s[key] for s in pieces), m["all"][key], abs_tol=1e-6),
                    "Invalid interval partition " + key)
        require(0 < m["literal_98_chunk"] <= m["last_literal_chunk"] <= row["chunks"] and
                0 <= m["literal_98_ms"] <= m["last_literal_ms"] <= m["all"]["wall_ms"],
                "Invalid first-occurrence timing")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--workers", nargs="+", type=int, default=[8])
    parser.add_argument("--cuts", choices=("pthreads", "serial"), default="pthreads")
    parser.add_argument("--schedule", nargs="+", default=["adaptive", "cooperative"],
                        choices=("adaptive", "cooperative", "owned", "window", "rolling"))
    parser.add_argument("--reference", type=Path, help="Trusted DedupReference ROI build directory")
    parser.add_argument("--out", type=Path, help="Fresh report path, defaults to stdout")
    args = parser.parse_args()
    require(1 <= args.repeat <= 50 and all(1 <= w <= 256 for w in args.workers), "Bad repeat or workers")
    require(not args.out or not args.out.exists(), "Use a fresh output path")
    binary = None
    if args.reference:
        manifest = json.loads((args.reference / "roi-build.json").read_bytes())
        binary = (args.reference / "bin" / (args.cuts + "-roi")).resolve()
        require(manifest["revision"] == PIN and sha(binary.read_bytes()) ==
                manifest["binary_sha256"][binary.name], "Reference pin or binary mismatch")

    rows = []
    with tempfile.TemporaryDirectory(dir=WORK) as work:
        folder = Path(work)
        for name, data in controls(None):
            if name not in ("mixed", "aligned", "unique"):
                continue
            (folder / "in.dat").write_bytes(data)
            native = None
            if binary:
                subprocess.run([binary, "-c", "-p", "-t", "2" if args.cuts == "pthreads" else "1",
                                "-i", "in.dat", "-o", name + ".ddp"], cwd=folder,
                               check=True, capture_output=True, timeout=60)
                native = sha((folder / (name + ".ddp")).read_bytes())
            for schedule in args.schedule:
                for workers in args.workers:
                    row = json.loads(subprocess.check_output(
                        ["dotnet", BIN / "DedupProfile.dll", "in.dat", args.cuts, schedule,
                         str(workers), str(args.repeat), "."], cwd=folder, timeout=180))
                    validate(row, name, args.cuts, data, native)
                    rows.append(dict(name=name, native_sha256=native, **row))
                    tail = [sample["measured"]["tail"] for sample in row["samples"]]
                    print(f"{name} {schedule} ×{workers} tail {tail[0]['literals']} literals, "
                          f"{statistics.median(t['cpu_cores'] for t in tail):.2f} CPU cores, "
                          f"{statistics.median(t['scan_ms'] for t in tail):.2f} ms scan", file=sys.stderr)
    report = dict(schema="dedup-profile.v1", diagnostic_only=True, generated=True, reference_pin=PIN,
                  native_binary_sha256=sha(binary.read_bytes()) if binary else None,
                  platform=platform.system(), arch=platform.machine(), warmup_pairs=1,
                  profile_sha256={p.name: sha(p.read_bytes()) for p in sorted(HERE.iterdir())
                                  if p.suffix in {".cs", ".csproj", ".py", ".sh"}},
                  dll_sha256={n: sha((BIN / n).read_bytes()) for n in
                              ("DedupProfile.dll", "DedupRules.dll", "Monad.Runtime.dll")}, rows=rows)
    text = json.dumps(report, indent=2, allow_nan=False)
    if args.out:
        with args.out.open("x") as out:
            out.write(text + "\n")
    else:
        print(text)


if __name__ == "__main__":
    main()
