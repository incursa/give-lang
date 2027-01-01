"""Build and check upstream PARSEC Dedup. See README.md for timing boundaries."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import platform
import statistics
import struct
import subprocess
import sys
import tempfile
import time
import zlib

sys.dont_write_bytecode = True
from prepare import HERE, PIN, WORK, prepare, require, sha

# Golden decisions from upstream DDP. Pthreads may impose extra coarse boundaries.
SERIAL = {
    "test": "dc0d4b92f4d8592befa0b392b7deffa17211dc0894e7802f87d6e9fdd0f10b10",
    "simdev": "2b56cd03b753150564807c0a78894d000cb1bfaff40f92ac310cbcc3af2fc69a",
    "unique": "bef397aca3fe8c88ddb81302d16967d50225000bd123aa45f2314f0ce7c28911",
    "mixed": "082a3774535534da8f850444fdd856ad1214798818c8141609a7aeb5ba0839c9",
    "aligned": "ba31e947679e94cb99bd76b9218bf27dbad56c7f6e92940bd66d3ea424aec320",
    "zeros": "280cbcc25f67870177949494bfad68dd208c3864136b1992c9df495c85a54601",
}
PTHREADS = {
    **SERIAL,
    "unique": "12f8082d122be2506319628ddd6a07a89c8d391c9589e41a8d30c6a9b31897a1",
    "mixed": "66138658ee10944e96e7c455b1f9ecc4dcc35c388a78de074edb512440b9ce8e",
    "aligned": "b2d1f4abf0b4c98b1dbbc2a3192f8c5f17c5b309338779d92f9aafd7bfe788f0",
}
RECORD = struct.Struct("<QB20s")


def verify(source, encoded):
    """Independently reconstruct the DDP stream and compare every input byte."""
    require(len(encoded) >= 5 and encoded[:4] == struct.pack("<I", 123456), "Bad header")
    codec = encoded[4]
    require(codec in (0, 2), "Expected zlib or raw")
    cursor, offset, count = 5, 0, 0
    seen = {}
    digest = hashlib.sha256()
    while cursor < len(encoded):
        require(cursor + 9 <= len(encoded), "Truncated record")
        tag, size = struct.unpack_from("<BQ", encoded, cursor)
        cursor += 9
        require(0 < size <= len(encoded) - cursor, "Invalid payload size")
        payload = encoded[cursor:cursor + size]
        cursor += size
        if tag == 1:
            if codec == 0:
                decoder = zlib.decompressobj()
                chunk = decoder.decompress(payload, len(source) - offset + 1)
                require(decoder.eof and not decoder.unused_data, "Invalid zlib framing")
            else:
                chunk = payload
            require(chunk, "Empty literal")
            key = hashlib.sha1(chunk).digest()
            require(key not in seen, "Repeated literal")
            seen[key] = chunk
        else:
            require(tag == 0 and size == 20 and payload in seen, "Invalid reference")
            key = payload
            chunk = seen[key]
        require(source[offset:offset + len(chunk)] == chunk, f"Byte mismatch at {offset}")
        offset += len(chunk)
        count += 1
        digest.update(RECORD.pack(len(chunk), tag, key))
    require(offset == len(source), "Truncated output")
    return dict(input_sha256=sha(source), input_bytes=len(source), output_sha256=sha(encoded),
                output_bytes=len(encoded), chunks=count, literals=len(seen), duplicates=count-len(seen),
                decisions_sha256=digest.hexdigest(), codec="zlib" if codec == 0 else "none")


def kernel(name, path, runs):
    raw = subprocess.check_output([WORK / "bin/kernel", path, str(runs)], timeout=120)
    pos = 0
    samples = []
    for _ in range(runs):
        elapsed, count = struct.unpack_from("<QQ", raw, pos)
        samples.append(elapsed)
        pos += 16
        records = raw[pos:pos + count * RECORD.size]
        pos += count * RECORD.size
        require(sha(records) == SERIAL[name], f"Kernel decisions differ for {name}")
    require(pos == len(raw), "Invalid sample framing")
    literals = sum(tag for _, tag, _ in RECORD.iter_unpack(records))
    return dict(track="A", variant="kernel", pipeline_threads=1, samples_ns=samples,
                chunks=count, literals=literals, duplicates=count-literals,
                decisions_sha256=sha(records), input_bytes=path.stat().st_size)


def application(name, path, runs, threads):
    variant = "pthreads" if threads else "serial"
    expected = (PTHREADS if threads else SERIAL)[name]
    source = path.read_bytes()
    samples, previous = [], None
    with tempfile.TemporaryDirectory(dir=WORK) as directory:
        root = Path(directory)
        # Keep paths short for the upstream fixed-size config_t members.
        args = ["-c", "-p", "-v", "-t", str(threads or 1), "-i",
                "../inputs/" + path.name, "-o", "out.ddp"]
        for _ in range(runs):
            start = time.perf_counter_ns()
            subprocess.run([WORK / "bin" / variant, *args], cwd=root, check=True,
                           stdout=subprocess.PIPE, timeout=120)
            samples.append(time.perf_counter_ns() - start)
            stats = verify(source, (root / "out.ddp").read_bytes())
            require(stats["codec"] == "zlib" and stats["decisions_sha256"] == expected,
                    f"Unexpected {variant} decisions or compression for {name}")
            require(previous is None or previous == stats, "Unstable output")
            previous = stats
            subprocess.run([WORK / "bin/serial", "-u", "-i", "out.ddp", "-o", "decoded.dat"],
                           cwd=root, stdout=subprocess.PIPE, check=True, timeout=120)
            require((root / "decoded.dat").read_bytes() == source, "Upstream decode mismatch")
            (root / "decoded.dat").unlink()
            (root / "out.ddp").unlink()
    return dict(track="B", variant=variant, argv=args, threads_per_parallel_stage=threads,
                pipeline_threads=3*threads+2 if threads else 1, samples_ns=samples,
                compression_skips=stats["duplicates"], upstream_decode=True, **stats)


def benchmark(options, manifest):
    require(manifest["revision"] == PIN, "Stale build, run prepare")
    require(manifest["prepare_sha256"] == sha((HERE / "prepare.py").read_bytes()),
            "Build script changed, run prepare")
    require(manifest["kernel_source_sha256"] == sha((HERE / "kernel.c").read_bytes()),
            "Kernel source changed, run prepare")
    for variant, digest in manifest["binary_sha256"].items():
        require(sha((WORK / "bin" / variant).read_bytes()) == digest, "Binary mismatch, run prepare")
    runs = options.warmup + options.repeat
    report = dict(build=manifest, exploratory=True, started_utc=datetime.now(timezone.utc).isoformat(),
                  warmup=options.warmup, repeat=options.repeat, cpu_count=os.cpu_count(),
                  python=platform.python_version(), kernel_release=platform.release(),
                  affinity="uncontrolled", verifier_zlib=zlib.ZLIB_RUNTIME_VERSION,
                  attribution={"A": "host C loop with upstream rabin, sha, hashtable objects",
                               "B": "upstream C pipeline and system zlib",
                               "harness": "Python process control and verification outside timed work",
                               "msf": False, "scheduler": "OS pthread scheduling for parallel B"},
                  timing={"A": "in-process serial decisions",
                  "B": "whole encode process including preload, verbose stats and file I/O"},
                  script_sha256={p: sha((HERE / p).read_bytes()) for p in ("prepare.py", "run.py")},
                  results=[])
    for name in options.cases or manifest["inputs"]:
        require(name in manifest["inputs"], f"Run prepare for {name}")
        path = WORK / "inputs" / f"{name}.dat"
        require(sha(path.read_bytes()) == manifest["inputs"][name]["sha256"], "Input mismatch")
        rows = [kernel(name, path, runs)]
        for workers in [0, *options.threads]:
            rows.append(application(name, path, runs, workers))
        require(len({r["output_sha256"] for r in rows if r["variant"] == "pthreads"}) <= 1,
                f"Pthreads worker counts disagree for {name}")
        for row in rows:
            times = row["samples_ns"]
            row["case"] = name
            row["warmup_ns"] = times[:options.warmup]
            row["samples_ns"] = times[options.warmup:]
            row["median_ns"] = statistics.median(row["samples_ns"])
            report["results"].append(row)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for name in ("prepare", "bench", "all"):
        command = commands.add_parser(name)
        if name != "bench":
            command.add_argument("--generated-only", action="store_true")
        if name != "prepare":
            command.add_argument("--warmup", type=int, default=1)
            command.add_argument("--repeat", type=int, default=5)
            command.add_argument("--threads", type=int, nargs="*", default=[1, 2])
            command.add_argument("--cases", nargs="+", choices=SERIAL)
    check = commands.add_parser("verify")
    check.add_argument("input", type=Path)
    check.add_argument("ddp", type=Path)
    check.add_argument("--expect-decisions")
    args = parser.parse_args()
    if args.command == "verify":
        result = verify(args.input.read_bytes(), args.ddp.read_bytes())
        if args.expect_decisions:
            require(result["decisions_sha256"] == args.expect_decisions, "Decision mismatch")
    else:
        if args.command != "prepare":
            require(args.repeat > 0 and args.warmup >= 0 and args.warmup + args.repeat <= 1000,
                    "Expected positive repeat, nonnegative warmup, <=1000 total")
            require(all(1 <= n <= 32 for n in args.threads), "Expected 1..32 threads per stage")
        if args.command == "bench":
            result = json.loads((WORK / "build.json").read_text())
        else:
            result = prepare(args.generated_only)
        if args.command != "prepare":
            result = benchmark(args, result)
            (WORK / "evidence.json").write_text(json.dumps(result, indent=2) + "\n")
    print(json.dumps(result, indent=2))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, OSError, zlib.error, struct.error, subprocess.SubprocessError) as exc:
        sys.exit(f"Dedup reference failed: {exc}")
