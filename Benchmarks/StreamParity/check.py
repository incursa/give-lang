"""Exercise the Dedup streaming CLI on ordinal and memory boundaries."""

import argparse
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

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[2]
TMP = ROOT / "tmp"
sys.path.insert(0, str(ROOT / "Benchmarks/AppChecks"))
sys.path.insert(0, str(ROOT / "Benchmarks/DedupReference"))
from dedup import chunks, inspect
from run import SERIAL, PTHREADS, PIN

RAW = 8 << 20
BUDGET = 128 << 20
RECORD = struct.Struct("<QB20s")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def synthetic():
    # Borrow only the AppChecks cut oracle to construct one bank of anchors.
    # Drop the final (possibly incomplete) chunk. The remaining chunks can be
    # concatenated in any order because serial cuts reset their rolling state.
    seed = hashlib.shake_256(b"stream-parity-v1").digest(512 * 1024)
    blocks = list(chunks(seed, "serial"))[:-1]
    yield "empty", [], 1, 2
    yield "single", [b"x"], 1, 1
    # The zlib bound at 8176 is exactly 8192. The next byte doubles its bucket.
    for length in (8176, 8177):
        yield f"bucket-{length}", [blocks[67][:length]], 2, 2
    grain = [blocks[i] for i in (23, 100, 116)]
    require(sum(map(len, grain)) == 32767, "Bad grain fixture")
    yield "grain-below", grain, 4, 2
    yield "grain-at", grain + [b"x"], 4, 2
    # Alternate short and long work, with repeats around window boundaries.
    order = [67, 41, 23, 13, 67, 41, 67, 23, 51, 90, 13, 67, 51, 23, 13]
    yield "ordinal", [blocks[i] for i in order] + [b"tail"], 7, 2
    yield "one-slot", [blocks[i] for i in order], 1, 2
    yield "late", blocks + [blocks[0], blocks[-1], blocks[0]], 11, 2
    # Three different anchor triples put the same ordinal at RawLimit ±1.
    for delta, triple in ((-1, (48, 90, 82)), (0, (20, 116, 58)), (1, (19, 146, 52))):
        prefix = [blocks[67]] * 583 + [blocks[i] for i in triple]
        require(sum(map(len, prefix)) == RAW + delta, "Bad boundary fixture")
        yield f"raw{delta:+d}", prefix + [blocks[67], blocks[0], blocks[67]], 4096, 2


def trace_for(blocks):
    seen = set()
    trace = bytearray()
    for raw in blocks:
        trace.extend(RECORD.pack(len(raw), int(raw not in seen), hashlib.sha1(raw).digest()))
        seen.add(raw)
    return bytes(trace)


def decode_trace(data, trace):
    require(len(trace) % RECORD.size == 0, "Partial decision record")
    blocks = []
    offset = 0
    for size, _, _ in RECORD.iter_unpack(trace):
        require(0 < size <= len(data) - offset, "Invalid record size")
        blocks.append(data[offset:offset + size])
        offset += size
    require(offset == len(data), "Incomplete trace")
    require(trace_for(blocks) == trace, "Invalid ordinal tag or fingerprint")
    return blocks


def charge(n):
    bound = max(16, 13 + (16389 * n + 16383) // 16384)
    return n + 32 + (1 << (bound - 1).bit_length())


def windows(blocks, limit):
    start = total = 0
    for end, block in enumerate(blocks, 1):
        total += len(block)
        if end - start == limit or total >= RAW:
            yield blocks[start:end]
            start, total = end, 0
    if start < len(blocks):
        yield blocks[start:]


def occupancy(blocks, limit, workers):
    seen = set()
    batches = peak_count = peak_raw = peak_reserved = helpers = 0
    for group in windows(blocks, limit):
        batches += 1
        reserved = 0
        fresh = []
        for block in group:
            # The byte cap should never change the original grouping here.
            require(reserved + charge(10_000_000) <= BUDGET, "Fixture would trigger early preflight")
            reserved += charge(len(block))
            if block not in seen:
                seen.add(block)
                fresh.append(block)
        peak_count = max(peak_count, len(group))
        peak_raw = max(peak_raw, sum(map(len, group)))
        peak_reserved = max(peak_reserved, reserved)
        # A duplicate contributes to projection only. The caller takes lane 1.
        for demand in (group, fresh):
            lanes = min(workers, len(demand), sum(map(len, demand)) // 16384)
            helpers += max(0, lanes - 1)
    return dict(batches=batches, peak_in_flight=peak_count, peak_raw_bytes=peak_raw,
                peak_reserved_bytes=peak_reserved), helpers


def reference(root):
    manifest = json.loads((root / "build.json").read_bytes())
    require(manifest["revision"] == PIN, "Unpinned reference")
    for policy in ("serial", "pthreads"):
        require(sha((root / "bin" / policy).read_bytes()) == manifest["binary_sha256"][policy],
                f"Unexpected {policy} binary")
    return manifest


def cases(root, manifest):
    for name, blocks, window, workers in synthetic():
        yield name, b"".join(blocks), "serial", window, workers, sha(trace_for(blocks))
    if manifest:
        for name in ("zeros", "aligned", "unique", "mixed"):
            item = manifest["inputs"][name]
            require(item["kind"] == "generated", "Expected generated control")
            data = (root / "inputs" / (name + ".dat")).read_bytes()
            require(sha(data) == item["sha256"], f"Changed control {name}")
            for policy, golden in (("serial", SERIAL), ("pthreads", PTHREADS)):
                yield name, data, policy, 64, 2, golden[name]


def run(command, cwd):
    start = time.perf_counter_ns()
    result = subprocess.run(command, cwd=cwd, stdin=subprocess.DEVNULL, capture_output=True, timeout=90,
                            env=dict(os.environ, DOTNET_PROCESSOR_COUNT="2"))
    elapsed = time.perf_counter_ns() - start
    require(result.returncode == 0, f"{command} failed: {result.stderr[-600:]!r}")
    return result.stdout, elapsed


def check_fields(doc, expected):
    for key, value in expected.items():
        actual = doc.get(key)
        require(type(actual) is type(value) and actual == value,
                f"{key}: observed {actual!r}, expected {value!r}")


def encode(folder, dll, label, mode, data, policy, window, workers, golden, streaming):
    output, trace = label + ".ddp", label + ".trace"
    raw, elapsed = run(["dotnet", dll, "encode", "--input", "raw.dat", "--output", output,
                        "--trace", trace, "--mode", mode, "--workers", str(workers),
                        "--window", str(window), "--cuts", policy], folder)
    doc = json.loads(raw)
    decisions = (folder / trace).read_bytes()
    archive = (folder / output).read_bytes()
    blocks = decode_trace(data, decisions)
    require(sha(decisions) == golden, "Decision stream differs from fixture or pinned reference")
    unique = len(set(blocks))
    occupancy_fields, helpers = occupancy(blocks, window, workers)
    inspect(archive, data, blocks)
    if not streaming:
        del occupancy_fields["peak_reserved_bytes"]
    check_fields(doc, dict(track="B", mode=mode, workers=workers, window=window, cuts=policy,
                           chunks=len(blocks), unique=unique, duplicates=len(blocks) - unique,
                           compressions=unique, verified=True, input_bytes=len(data), output_bytes=len(archive),
                           input_sha256=sha(data), output_sha256=sha(archive), decisions_sha256=golden,
                           **occupancy_fields))
    metrics = doc["metrics"]
    check_fields(metrics, {"skipped_deflate": len(blocks) - unique})
    sample = dict(process_ns=elapsed, allocated_bytes=metrics["allocated_bytes"],
                  encode_ns=metrics["encode_ticks"] * 10**9 // metrics["frequency"], zlib=doc["zlib"])
    if streaming:
        check_fields(doc, dict(scheduler="cil-stream" if mode == "cil" else "cs-control", byte_limit=BUDGET))
        require(0 <= doc["queued"] <= helpers, "Exceeded demand or grain helper limit")
        require(int(bool(blocks)) <= doc["peak_workers"] <= min(len(blocks), workers, doc["queued"] + 1),
                "Bad worker bounds")
        sample.update(helper_limit=helpers)
        require(occupancy_fields["peak_raw_bytes"] <= doc["peak_reserved_bytes"] <= doc["byte_limit"],
                "Reservation does not cover the input or exceeds the cap")
        sample.update({k: doc[k] for k in ("scheduler", "peak_workers", "queued", "peak_reserved_bytes")})
    return archive, decisions, occupancy_fields, sample


def probe(folder, name, data, policy, window, workers, golden, options):
    (folder / "raw.dat").write_bytes(data)
    row = dict(name=name, cuts=policy, workers=workers, window=window, input_bytes=len(data),
               input_sha256=sha(data), decisions_sha256=golden, samples={})
    expected_archive = expected_trace = None
    if options.reference and data:
        # Short relative names for the native CLI. Only generated inputs.
        run([options.reference / "bin" / policy, "-c", "-p", "-t", "1" if policy == "serial" else "2",
             "-i", "raw.dat", "-o", "reference.ddp"], folder)
        expected_archive = (folder / "reference.ddp").read_bytes()
        row["native_sha256"] = sha(expected_archive)
    variants = [(version, path, mode) for version, path in (("base", options.baseline), ("new", options.candidate))
                if path for mode in ("cs", "cil")]
    repeats = options.repeat if name in ("aligned", "unique") and policy == "serial" else 1
    for attempt in range(repeats):
        for version, path, mode in variants:
            key = f"{version}-{mode}"
            try:
                archive, trace, window_fields, sample = encode(
                    folder, path, f"{key}-{attempt}", mode, data, policy, window, workers, golden, version == "new")
                if expected_archive is None:
                    expected_archive = archive
                row.update(window_fields)
                if expected_trace is None:
                    expected_trace = trace
                    row.update(chunks=len(trace) // RECORD.size,
                               literals=sum(tag for _, tag, _ in RECORD.iter_unpack(trace)), archive_sha256=sha(archive))
                require(archive == expected_archive, "Archive differs from reference or peer")
                require(trace == expected_trace, "Trace differs from peer")
                row["samples"].setdefault(key, []).append(sample)
            except ValueError as error:
                raise ValueError(f"{name} {policy} {key}: {error}") from error
        variants.reverse()
    require((folder / "raw.dat").read_bytes() == data, "Input changed")
    if repeats > 1:
        row["median"] = {k: {field: statistics.median(s[field] for s in runs)
                             for field in ("process_ns", "encode_ns", "allocated_bytes")} for k, runs in row["samples"].items()}
    return row


def controls():
    blocks = [b"one", b"two", b"one"]
    data = b"".join(blocks)
    valid = trace_for(blocks)
    require(decode_trace(data, valid) == blocks, "Failed control trace")
    size = RECORD.size
    wrong = {
        "ordinal": valid[size:2*size] + valid[:size] + valid[2*size:],
        "late-literal": valid[:2*size] + valid[:size],
        "missing-tail": valid[:-size],
        "truncated": valid[:-1],
        "wrong-key": valid[:-1] + bytes([valid[-1] ^ 1]),
    }
    for label, trace in wrong.items():
        try:
            decode_trace(data, trace)
        except ValueError:
            continue
        raise ValueError(f"Accepted bad {label} trace")
    require(charge(8176) == 16400 and charge(8177) == 24593, "Wrong bucket transition")
    require(occupancy(blocks, 3, 2)[0]["peak_reserved_bytes"] == 201, "Wrong repeated charge")
    return list(wrong)


def fingerprint(dll):
    return {p.name: sha(p.read_bytes()) for p in sorted(dll.parent.glob("*.dll"))}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--candidate", type=Path, default=TMP / "dedup/bin/Dedup.dll")
    parser.add_argument("--baseline", type=Path, help="Archived 0fa9bd4 Dedup.dll")
    parser.add_argument("--reference", type=Path, help="Prepared DedupReference directory")
    parser.add_argument("--repeat", type=int, default=1, choices=range(1, 11),
                        help="Measured process samples per variant on serial aligned and unique controls")
    options = parser.parse_args()
    if options.repeat > 1 and not options.reference:
        parser.error("--repeat requires --reference")
    options.candidate = options.candidate.resolve(strict=True)
    if options.baseline:
        options.baseline = options.baseline.resolve(strict=True)
        require(options.baseline.read_bytes() != options.candidate.read_bytes(), "Identical Dedup binaries")
    manifest = None
    if options.reference:
        options.reference = options.reference.resolve(strict=True)
        manifest = reference(options.reference)
    TMP.mkdir(exist_ok=True)
    report = Path(tempfile.mkdtemp(prefix="stream-parity-", dir=TMP)) / "evidence.json"
    print(report.relative_to(ROOT), flush=True)
    evidence = dict(track="B", ok=False, rejected=controls(), script_sha256=sha(Path(__file__).read_bytes()),
                    limits=dict(raw=RAW, byte_limit=BUDGET, grain=16384, max_item=10_000_000),
                    python=platform.python_version(), os=platform.system(), arch=platform.machine(),
                    sdk=run(["dotnet", "--version"], ROOT)[0].decode().strip(), dotnet_processor_count=2,
                    repeat=options.repeat, candidate=fingerprint(options.candidate), cases=[])
    if options.baseline:
        evidence["baseline"] = fingerprint(options.baseline)
    if manifest:
        evidence["reference"] = {k: manifest[k] for k in ("revision", "fixes", "zlib_runtime", "binary_sha256")}
    try:
        for args in cases(options.reference, manifest):
            with tempfile.TemporaryDirectory(dir=TMP) as folder:
                row = probe(Path(folder), *args, options)
            evidence["cases"].append(row)
            if "median" in row:
                print(row["name"], json.dumps(row["median"]), flush=True)
        evidence["launches"] = sum(len(samples) for row in evidence["cases"] for samples in row["samples"].values())
        evidence["native_encodes"] = sum("native_sha256" in row for row in evidence["cases"])
        evidence["ok"] = True
        print(f'{len(evidence["cases"])} cases, {evidence["launches"]} managed, '
              f'{evidence["native_encodes"]} native encodes passed')
    finally:
        report.write_text(json.dumps(evidence, indent=2) + "\n")


if __name__ == "__main__":
    main()
