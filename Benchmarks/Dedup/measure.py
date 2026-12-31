"""Offline correctness + exploratory timing. Optional native executables from DedupReference."""
import argparse
import hashlib
import json
import os
import platform
from pathlib import Path
from statistics import median
import subprocess
import tempfile
import time

HERE = Path(__file__).resolve().parent
WORK = HERE.parents[1] / "tmp" / "dedup"
BIN = WORK / "bin"
PIN = "9484e00b731815533b0014c5db8615865cafa8c0"

# Independent decision digests from the pinned native encoder, grouped by cutting policy.
VECTORS = {
    "mixed": ("082a3774535534da8f850444fdd856ad1214798818c8141609a7aeb5ba0839c9",
              "66138658ee10944e96e7c455b1f9ecc4dcc35c388a78de074edb512440b9ce8e"),
    "aligned": ("ba31e947679e94cb99bd76b9218bf27dbad56c7f6e92940bd66d3ea424aec320",
                "b2d1f4abf0b4c98b1dbbc2a3192f8c5f17c5b309338779d92f9aafd7bfe788f0"),
    "unique": ("bef397aca3fe8c88ddb81302d16967d50225000bd123aa45f2314f0ce7c28911",
               "12f8082d122be2506319628ddd6a07a89c8d391c9589e41a8d30c6a9b31897a1"),
    "zeros": ("280cbcc25f67870177949494bfad68dd208c3864136b1992c9df495c85a54601",) * 2,
    "test": ("dc0d4b92f4d8592befa0b392b7deffa17211dc0894e7802f87d6e9fdd0f10b10",) * 2,
    "simdev": ("2b56cd03b753150564807c0a78894d000cb1bfaff40f92ac310cbcc3af2fc69a",) * 2,
}
OFFICIAL = {
    "test": "dc122cd797e76d1e0b07efe6262829098581816f1727d9a883bd4052a4e659ef",
    "simdev": "0a4de51504d2e72aee2c969b421f4af9b8fa40f5d9e67ca1815c4d9271cff30a",
}


def sha(data):
    return hashlib.sha256(data).hexdigest()


def require(ok, label):
    if not ok:
        raise ValueError(label)


def invoke(*args):
    return json.loads(subprocess.check_output(["dotnet", BIN / "Dedup.dll", *args], timeout=120))


def controls(reference):
    stream = hashlib.shake_256(b"dedup-r19").digest(8 << 20)
    yield "mixed", stream[:1 << 20] * 8
    yield "aligned", stream[:1052048] * 8
    yield "unique", stream
    yield "zeros", bytes(65536)
    if reference and "simdev" in reference["inputs"]:
        for case, expected in OFFICIAL.items():
            data = (reference["root"] / "inputs" / (case + ".dat")).read_bytes()
            require(sha(data) == expected, case)
            yield case, data


def native(binary, folder, *args):
    subprocess.run([binary.resolve(), *args], cwd=folder, stdout=subprocess.DEVNULL,
                   check=True, timeout=120)


def load_reference(root):
    if not root:
        return None
    manifest = json.loads((root / "build.json").read_bytes())
    require(manifest["revision"] == PIN, "Wrong native revision")
    for binary in ("serial", "pthreads", "kernel"):
        require(sha((root / "bin" / binary).read_bytes()) == manifest["binary_sha256"][binary],
                "Stale reference binary")
    return dict(manifest, root=root)


def file_checks(folder, binaries):
    # Avoid every fine cut via independent polynomial long division.
    table = []
    for i in range(256):
        v = i << 32
        for bit in reversed(range(32, 40)):
            if v >> bit:
                v ^= 0x145c2b6a1 << (bit - 32)
        table.append(v)
    data = bytearray(hashlib.shake_256(b"dedup-skew-r19").digest(10_000_001))
    h = 0
    for i, value in enumerate(data):
        if i >= 32:
            h ^= data[i - 32]
        h = ((h << 8) & 0xffffffff) ^ value ^ table[h >> 24]
        if h & 4095 == 0:
            h ^= 1
            data[i] ^= 1
    path, archive, trace = folder / "max.dat", folder / "max.ddp", folder / "trace"
    path.write_bytes(data[:-1])
    row = invoke("encode", "--input", path, "--output", archive, "--trace", trace)
    require(row["verified"] and row["chunks"] == 1 and len(trace.read_bytes()) == 29 and
            sha(trace.read_bytes()) == row["decisions_sha256"] ==
            "6a7ada143b6b79e4ab67688e42963f9ab700f4c0608411a95d080f758d2f198b", "Max chunk")
    if binaries:
        native(binaries / "serial", folder, "-c", "-i", "max.dat", "-o", "native.ddp")
        require(archive.read_bytes() == (folder / "native.ddp").read_bytes(), "Max native mismatch")
    path.write_bytes(data)
    for dest, reason in ((archive, b"Destination exists"), (folder / "over.ddp", b"decoder bound")):
        failure = subprocess.run(["dotnet", BIN / "Dedup.dll", "encode", "--input", path,
                                  "--output", dest], capture_output=True, timeout=120)
        require(failure.returncode != 0 and reason in failure.stderr, reason)
    require(sha(archive.read_bytes()) == row["output_sha256"] and not (folder / "over.ddp").exists()
            and not list(folder.glob("*.part*")), "Failed write left partial or clobbered output")
    return {"max_chunk_sha256": row["output_sha256"], "oversize_rejected": True,
            "no_overwrite": True, "trace_verified": True}


def measure(name, raw, folder, cfg, report):
    path = folder / "input.dat"
    path.write_bytes(raw)
    digest = sha(raw)
    report["inputs"][name] = {"kind": "PARSEC core" if name in OFFICIAL else "generated",
                              "sha256": digest, "bytes": len(raw)}
    if cfg.native:
        stream = subprocess.check_output([cfg.native / "kernel", path, "1"], timeout=120)
        require(len(stream) == 16 + 29 * int.from_bytes(stream[8:16], "little") and
                sha(stream[16:]) == VECTORS[name][0], "Native A decisions")
    for mode in ("cs", "cil"):
        row = invoke("kernel", "--mode", mode, "--input", path, "--repeat", str(cfg.repeat))
        require(row["decisions_sha256"] == VECTORS[name][0] and row["input_sha256"] == digest, name)
        row["median_ms"] = 1000 * median(row["ticks"]) / row["frequency"]
        report["A"].append(dict(row, case=name))

    for i, cuts in enumerate(("serial", "pthreads")):
        expected = VECTORS[name][i]
        wire = None
        if cfg.native:
            native(cfg.native / cuts, folder, "-c", "-p", "-t", str(i + 1),
                   "-i", "input.dat", "-o", "native.ddp")
            wire = (folder / "native.ddp").read_bytes()
            decoded = invoke("decode", "--input", folder / "native.ddp", "--output", folder / (cuts + ".raw"))
            require(decoded["decisions_sha256"] == expected and
                    (folder / (cuts + ".raw")).read_bytes() == raw, "native -> host")
        for workers in (1, 2):
            rows = {}
            for n in range(cfg.repeat):
                for mode in (("cs", "cil") if n % 2 == 0 else ("cil", "cs")):
                    with tempfile.TemporaryDirectory(dir=folder) as sub:
                        output = Path(sub) / "archive.ddp"
                        start = time.perf_counter_ns()
                        row = invoke("encode", "--mode", mode, "--cuts", cuts, "--workers", str(workers),
                                     "--input", path, "--output", output)
                        wall = time.perf_counter_ns() - start
                        archive = output.read_bytes()
                        if wire is None:
                            wire = archive
                        require(row["verified"] and row["decisions_sha256"] == expected and
                                row["input_sha256"] == digest and row["output_sha256"] == sha(archive) and
                                row["compressions"] == row["unique"] and
                                row["metrics"]["skipped_deflate"] == row["duplicates"] and
                                row["scheduler"] == ("cil-stream" if mode == "cil" else "cs-control") and
                                row["peak_reserved_bytes"] <= row["byte_limit"] and
                                1 <= row["peak_workers"] <= workers and (workers > 1 or row["queued"] == 0) and
                                row["peak_in_flight"] <= row["window"] and wire == archive,
                                (name, mode, cuts, workers, n))
                        if cfg.native and workers == 1 and n == 0:
                            native(cfg.native / cuts, Path(sub), "-u", "-i", "archive.ddp", "-o", "raw")
                            require((Path(sub) / "raw").read_bytes() == raw, "host -> native")
                        sample = row.pop("metrics")
                        sample["process_ns"] = wall
                        for key in ("queued", "peak_workers"):
                            sample[key] = row.pop(key)
                        if n == 0:
                            rows[mode] = dict(row, case=name, native_exact=bool(cfg.native), samples=[])
                        rows[mode]["samples"].append(sample)
            for row in rows.values():
                row["median_encode_ms"] = median(1000 * s["encode_ticks"] / s["frequency"] for s in row["samples"])
                row["median_process_ms"] = median(s["process_ns"] / 1e6 for s in row["samples"])
                report["B"].append(row)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--reference", type=Path, help="Trusted prepared DedupReference directory")
    parser.add_argument("--repeat", type=int, default=3)
    parser.add_argument("--out", type=Path, required=True)
    cfg = parser.parse_args()
    require(1 <= cfg.repeat <= 100 and not cfg.out.exists(), "Use a fresh report path and repeat 1..100")
    subprocess.run(["sh", HERE / "run.sh", "build"], check=True)
    reference = load_reference(cfg.reference)
    cfg.native = cfg.reference / "bin" if reference else None
    report = {
        "schema": "dedup.1", "upstream_pin": PIN, "exploratory": True, "repeat": cfg.repeat,
        "environment": {"os": platform.system(), "release": platform.release(), "arch": platform.machine(),
                        "logical_cpus": os.cpu_count(), "sdk": subprocess.check_output(
                            ["dotnet", "--version"], text=True).strip(), "tiered_compilation": False},
        "source_sha256": {p.name: sha(p.read_bytes()) for p in sorted(HERE.iterdir()) if p.is_file()},
        "assembly_sha256": {n: sha((BIN / n).read_bytes()) for n in
                            ("Dedup.dll", "DedupRules.dll", "Monad.Runtime.dll")},
        "reference": {k: reference[k] for k in ("revision", "binary_sha256", "compiler", "fixes",
                                                "package_tree", "prepare_sha256")} if reference else None,
        "scope": {"A": "warm serial cuts + SHA-1 + claim + decision capture, no I/O or compression",
                  "B": "cold encode including I/O and decision digest; process includes startup and verification",
                  "cil": "generated stream driver and branch polarity from the verified item graph",
                  "runtime": "both modes use bounded iteration, worker admission, leases and ordinal effects",
                  "cs": "direct runtime control with hand-written polarity",
                  "host": "chunker, SHA-1, index, system zlib, sink and decoder"},
        "checks": invoke("check"), "inputs": {}, "A": [], "B": [],
    }
    with tempfile.TemporaryDirectory(dir=WORK) as folder:
        report["checks"].update(file_checks(Path(folder), cfg.native))
    for name, data in controls(reference):
        with tempfile.TemporaryDirectory(dir=WORK) as folder:
            measure(name, data, Path(folder), cfg, report)
    with cfg.out.open("x") as output:
        json.dump(report, output, indent=2)
        output.write("\n")
    print(json.dumps({"verified": True, "cases": len(report["inputs"]), "A": len(report["A"]),
                      "B": len(report["B"]), "native_exact": bool(cfg.native)}))


if __name__ == "__main__":
    main()
