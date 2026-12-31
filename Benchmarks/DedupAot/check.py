"""Compare fresh ROI outputs from one Native AOT build and its file-matched JIT host."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import tempfile

TMP = Path(__file__).resolve().parents[2] / "tmp"
AOT = TMP / "dedup-aot"
# Cover both byte ownership paths, caller-only execution, duplicate skips and full compression.
CASES = [
    ("mixed", "pthreads", "indexed", 8, "cil"),
    ("unique", "pthreads", "partitioned", 8, "cil"),
    ("mixed", "pthreads", "cooperative", 2, "cil"),
    ("mixed", "serial", "cooperative", 2, "cil"),
    ("aligned", "pthreads", "adaptive", 2, "cil"),
    ("unique", "serial", "owned", 2, "cil"),
    ("zeros", "serial", "window", 1, "cil"),
    ("zeros", "pthreads", "rolling", 2, "cil"),
    ("mixed", "pthreads", "cooperative", 2, "cs"),
]


def require(condition, reason):
    if not condition:
        raise ValueError(reason)


def sha(file):
    return hashlib.sha256(file.read_bytes()).hexdigest()


def check(work, jit, inputs):
    native = AOT / "Dedup"
    info = json.loads((AOT / "build.json").read_bytes())
    require(sha(native) == info["native_sha256"], "stale native executable")
    for name in ("DedupRules.dll", "Monad.Runtime.dll"):
        require(sha(jit / name) == info["dlls"][name], f"JIT and AOT used different {name}")
    rows = []
    for i, (name, cuts, schedule, workers, mode) in enumerate(CASES):
        source = inputs / (name + ".dat")
        options = ["--input", source, "--workers", str(workers), "--window", "64",
                   "--cuts", cuts, "--schedule", schedule, "--mode", mode]
        records = []
        archives = []
        for kind, cmd in [("native", [native]), ("jit", ["dotnet", jit / "Dedup.dll"])]:
            dest = work / f"{i}.{kind}.ddp"
            row = json.loads(subprocess.check_output([*cmd, "roi", *options, "--output", dest], timeout=60))
            expected = dict(track="roi", cuts=cuts, schedule=schedule, workers=workers, mode=mode, window=64,
                            input_bytes=source.stat().st_size, output_bytes=dest.stat().st_size)
            require(expected.items() <= row.items(), f"{kind} reported the wrong configuration or size")
            require(row["wall_ns"] > 0 and row["cpu_ns"] >= 0, f"{kind} invalid timing")
            require(row["chunks"] == row["unique"] + row["duplicates"] and
                    row["compressions"] == row["unique"], f"{kind} incorrect compression counts")
            records.append({k: row[k] for k in ("chunks", "unique", "duplicates", "compressions")})
            archives.append(dest.read_bytes())
        require(records[0] == records[1] and archives[0] == archives[1], f"{name} {cuts} JIT/AOT mismatch")
        reference = inputs / (source.name + (".ddp" if cuts == "serial" else ".pt.ddp"))
        if reference.is_file():
            require(reference.read_bytes() == archives[0], f"{name} {cuts} reference mismatch")
        rows.append(dict(input=name, input_sha256=sha(source), **expected, **records[0],
                         reference_checked=reference.is_file(),
                         archive_sha256=hashlib.sha256(archives[0]).hexdigest()))

    # Invalid requests must fail before producing an output or overwriting an existing one.
    existing = work / "existing"
    existing.write_bytes(b"keep")
    fresh = work / "fresh"
    for command, destination, extra in [("roi", existing, []), ("roi", fresh, ["--workers", "0"]),
                                       ("encode", fresh, [])]:
        result = subprocess.run([native, command, "--input", inputs / "zeros.dat", "--output", destination,
                                 *extra], capture_output=True, timeout=10)
        require(result.returncode == 1 and result.stderr and not result.stdout, "unexpected CLI failure behavior")
    require(existing.read_bytes() == b"keep" and not fresh.exists() and not list(work.glob("*.part")),
            "invalid command changed output")
    return dict(build=info, jit_sha256=sha(jit / "Dedup.dll"), rejections=3, cases=rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--jit-dir", type=Path, default=TMP / "dedup/bin")
    parser.add_argument("--inputs", type=Path, default=TMP / "dedup-reference/inputs")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(dir=TMP, prefix="dedup-aot-check-") as directory:
        print(json.dumps(check(Path(directory), args.jit_dir, args.inputs), indent=2))
