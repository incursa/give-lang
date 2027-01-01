"""Check ordered Dedup schedules against the window CLI and independent decision traces."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from StreamParity import check as oracle

SCHEDULES = ("window", "rolling", "owned", "adaptive", "cooperative")
WIDTHS = (1, 2, 8)
PEAKS = ("peak_in_flight", "peak_raw_bytes", "peak_reserved_bytes", "peak_workers")
require = oracle.require


def cases():
    for name, blocks, window, _ in oracle.synthetic():
        if name in {"empty", "one-slot", "late", "raw+0"}:
            yield name, b"".join(blocks), "serial", window, oracle.sha(oracle.trace_for(blocks))
        if name == "late":
            # Reuse a slot many times. Alternate tiny and long chunks with a
            # reference to a chunk from just beyond the previous nine slots.
            bank = sorted(set(blocks), key=lambda b: (len(b), b))
            pattern = []
            for i in range(len(bank) // 2):
                pattern.extend([bank[i], bank[-1 - i], bank[max(0, i - 5)]])
            pattern.append(b"z")
            yield "wrap", b"".join(pattern), "serial", 9, oracle.sha(oracle.trace_for(pattern))
    # Pinned generated controls. The second cut policy forces coarse boundaries.
    yield "zeros", bytes(65536), "serial", 17, oracle.SERIAL["zeros"]
    mixed = hashlib.shake_256(b"dedup-r19").digest(1 << 20) * 8
    yield "mixed", mixed, "pthreads", 64, oracle.PTHREADS["mixed"]


def reservation(n, owned):
    if not owned:
        return oracle.charge(n)
    bucket = 1 << (max(16, n) - 1).bit_length()
    return oracle.charge(n) - n + bucket


def check_live_sets(blocks, owned, reported):
    # At any instant the live ordinals are contiguous. For every end ordinal
    # keep the longest suffix satisfying the reported peaks and admission
    # rules. All charges are positive, so shorter suffixes cannot raise a peak.
    count_cap, raw_cap, reserved_cap = reported
    worst = reservation(10_000_000, owned)
    start = raw = reserved = 0
    peaks = [0, 0, 0]
    for end, block in enumerate(blocks):
        n = len(block)
        charge = reservation(n, owned)
        require(n <= raw_cap and charge <= reserved_cap, f"Item {end} exceeds reported peaks")
        while (end - start >= count_cap or raw >= oracle.RAW or reserved + worst > oracle.BUDGET
               or raw + n > raw_cap or reserved + charge > reserved_cap):
            old = len(blocks[start])
            raw -= old
            reserved -= reservation(old, owned)
            start += 1
        raw += n
        reserved += charge
        peaks[0] = max(peaks[0], end - start + 1)
        peaks[1] = max(peaks[1], raw)
        peaks[2] = max(peaks[2], reserved)
    require(tuple(peaks) == reported, f"Unattainable peaks {reported}, possible maxima {peaks}")


def check_budget(doc, blocks, schedule, width, window):
    for key in PEAKS:
        require(type(doc[key]) is int, f"Noninteger {key}")
    if schedule == "window":
        expected, _ = oracle.occupancy(blocks, window, width)
        oracle.check_fields(doc, expected)
    else:
        oracle.check_fields(doc, {"batches": (len(blocks) + window - 1) // window})
    if not blocks:
        oracle.check_fields(doc, dict.fromkeys(PEAKS, 0))
        return
    count, raw, reserved, workers = (doc[key] for key in PEAKS)
    require(1 <= count <= min(len(blocks), window), "Item bound")
    require(1 <= workers <= width, "Worker bound")
    require(raw <= reserved <= oracle.BUDGET, "Reservation bound")
    if schedule != "window":
        check_live_sets(blocks, schedule in {"owned", "adaptive", "cooperative"}, (count, raw, reserved))


def negative_controls():
    # Three 17-byte inputs, two slots. A pooled input, projection and output
    # use 32 bytes each. The third item must reuse a slot.
    blocks = [bytes(17)] * 3
    correct = dict(batches=2, peak_in_flight=2, peak_raw_bytes=34,
                   peak_reserved_bytes=192, peak_workers=1)
    check_budget(correct, blocks, "owned", 2, 2)
    wrong = dict(batches=1, peak_in_flight=3, peak_raw_bytes=33,
                 peak_reserved_bytes=191, peak_workers=3)
    for key, value in wrong.items():
        try:
            check_budget({**correct, key: value}, blocks, "owned", 2, 2)
        except ValueError:
            continue
        raise ValueError(f"Accepted impossible {key}")
    return list(wrong)


def launch(dll, folder, schedule, width, window, cuts):
    command = ["dotnet", dll, "encode", "--input", "input.dat", "--output", "out.ddp",
               "--trace", "out.trace", "--mode", "cil", "--workers", str(width),
               "--window", str(window), "--cuts", cuts]
    if schedule:
        command.extend(["--schedule", schedule])
    return subprocess.run(command, cwd=folder, env=dict(os.environ, DOTNET_PROCESSOR_COUNT=str(width)),
                          stdin=subprocess.DEVNULL, capture_output=True, timeout=60)


def probe(dll, case):
    name, data, cuts, window, golden = case
    row = dict(name=name, cuts=cuts, window=window, input_sha256=oracle.sha(data),
               input_bytes=len(data), decisions_sha256=golden, runs=[])
    baseline = None
    variants = [(schedule, width) for width in WIDTHS for schedule in SCHEDULES]
    if name == "wrap":
        variants.append((None, 2))
    for schedule, width in variants:
        with tempfile.TemporaryDirectory(dir=oracle.TMP) as tmp:
            folder = Path(tmp)
            (folder / "input.dat").write_bytes(data)
            result = launch(dll, folder, schedule, width, window, cuts)
            require(result.returncode == 0, f"{name}/{schedule}/{width}: {result.stderr[-600:]!r}")
            doc = json.loads(result.stdout)
            archive = (folder / "out.ddp").read_bytes()
            trace = (folder / "out.trace").read_bytes()
            require((folder / "input.dat").read_bytes() == data, "Input changed")
        try:
            if baseline is None:
                require(oracle.sha(trace) == golden, "Fixture decision hash mismatch")
                blocks = oracle.decode_trace(data, trace)
                oracle.inspect(archive, data, blocks)
                baseline = (archive, trace)
                row.update(chunks=len(blocks), unique=len(set(blocks)), output_bytes=len(archive),
                           output_sha256=oracle.sha(archive))
            require(trace == baseline[1], "Decision order or trace changed")
            require(archive == baseline[0], "Archive bytes changed")
            duplicates = len(blocks) - row["unique"]
            oracle.check_fields(doc, dict(track="B", mode="cil", scheduler="cil-stream", schedule=schedule or "window",
                                cuts=cuts, window=window, workers=width, verified=True,
                                input_bytes=len(data), input_sha256=row["input_sha256"],
                                output_bytes=len(archive), output_sha256=row["output_sha256"],
                                chunks=len(blocks), unique=row["unique"], duplicates=duplicates,
                                compressions=row["unique"], decisions_sha256=golden, byte_limit=oracle.BUDGET))
            oracle.check_fields(doc["metrics"], {"skipped_deflate": duplicates})
            check_budget(doc, blocks, schedule or "window", width, window)
            run = {k: doc[k] for k in ("schedule", "workers", "batches", "queued", *PEAKS)}
            if doc["schedule"] != "window":
                # One projection per input and one transform per first occurrence.
                work = {k: doc["metrics"][k] for k in ("inline_kernels", "dispatched_kernels")}
                require(all(type(n) is int and n >= 0 for n in work.values()), "Invalid kernel count")
                require(sum(work.values()) == len(blocks) + row["unique"], "Unexpected kernel count")
                run.update(work)
            row["runs"].append(dict(requested=schedule, **run))
        except (ValueError, KeyError) as exc:
            raise ValueError(f"{name}/{schedule}/{width}: {exc}") from exc
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dll", type=Path, default=oracle.TMP / "dedup/bin/Dedup.dll")
    dll = parser.parse_args().dll.resolve(strict=True)
    oracle.TMP.mkdir(exist_ok=True)
    report = Path(tempfile.mkdtemp(prefix="rolling-parity-", dir=oracle.TMP)) / "evidence.json"
    print(report.relative_to(oracle.ROOT), flush=True)
    evidence = dict(ok=False, dlls=oracle.fingerprint(dll), script_sha256=oracle.sha(Path(__file__).read_bytes()),
                    oracle_sha256=oracle.sha(Path(oracle.__file__).read_bytes()),
                    rejected_telemetry=negative_controls(), cases=[])
    try:
        for case in cases():
            row = probe(dll, case)
            evidence["cases"].append(row)
            print(row["name"], row["chunks"], "chunks,", row["unique"], "literals", flush=True)
        with tempfile.TemporaryDirectory(dir=oracle.TMP) as tmp:
            folder = Path(tmp)
            (folder / "input.dat").write_bytes(b"x")
            result = launch(dll, folder, "invalid", 2, 1, "serial")
            require(result.returncode == 1 and set(folder.iterdir()) == {folder / "input.dat"},
                    "Invalid schedule should fail without publishing")
        evidence.update(ok=True, invalid_schedule_rejected=True,
                        encodes=sum(len(c["runs"]) for c in evidence["cases"]))
        print(evidence["encodes"], "encodes passed")
    finally:
        report.write_text(json.dumps(evidence, indent=2) + "\n")


if __name__ == "__main__":
    main()
