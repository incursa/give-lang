"""Trace PARSEC Dedup pthreads on generated controls. No production files changed."""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import shlex
import shutil
import statistics
import subprocess
import sys
import tarfile
import tempfile

sys.dont_write_bytecode = True
HERE = Path(__file__).resolve().parent
REF = HERE.parent / "DedupReference"
sys.path.insert(0, str(REF))
from prepare import PIN, TREE, WORK, sha, require
from run import PTHREADS, verify

GOLDEN = {**PTHREADS,
          "batch20": "8f5bf7c758a14f0e8b6b44dd6d6efb929d159067bfdf106ff02d34a1ac5fd373",
          "late21": "ff704eae6b1aa6fedbb609af22f0b119244500c798aab44f5f542234172c2fbc"}

OUT = WORK.parent / "dedup-native-profile"
ENCODER = "68073b655b148bff0ad1fb0064c62049376c50490d9a904152566dfc86c3c909"
STAGES = ("fragment", "fetch", "fine", "lookup", "compress", "write")


def instrument(path, fetch_one):
    require(sha(path.read_bytes()) == ENCODER, "Different encoder.c")
    lines = path.read_text().splitlines(keepends=True)
    if fetch_one:
        # Experimental change only to the refinement dequeue limit.
        lines[650] = lines[650].replace("MAX_PER_FETCH", "1")
    before = {1: '#include "trace.h"', 1475: "memset(traces, 0, sizeof traces);",
              981: "uint64_t fragment_start = stamp();"}
    after = {1172: "record(FRAGMENT, 0, fragment_start, 0, anchorcount);",
             1524: "dump_trace();"}
    for number, stage, lane, segment, value in (
            (651, "FETCH", "args->tid", "0", "r > 0 ? r : 0"),
            (667, "FINE", "args->tid", "chunk->sequence.l1num", "offset"),
            (556, "LOOKUP", "args->tid", "chunk->sequence.l1num", "!isDuplicate"),
            (427, "COMPRESS", "args->tid", "chunk->sequence.l1num", "1"),
            (1270, "WRITE", "0", "chunk->sequence.l1num", "1"),
            (1321, "WRITE", "0", "chunk->sequence.l1num", "1")):
        before[number] = "uint64_t t0 = stamp();"
        after[number] = f"record({stage}, {lane}, t0, {segment}, {value});"
    for n, line in enumerate(lines, 1):
        if n in before:
            line = before[n] + "\n" + line
        if n in after:
            line += after[n] + "\n"
        lines[n-1] = line
    path.write_text("".join(lines))


def build(root, mode):
    cmd = ["git", "-C", WORK / "git", "archive", TREE + ":src"]
    data = subprocess.check_output(cmd, env=dict(os.environ, GIT_NO_LAZY_FETCH="1"))
    with tarfile.open(fileobj=io.BytesIO(data)) as archive:
        for item in archive:
            if item.isfile():
                dest = (root / item.name).resolve()
                require(dest.is_relative_to(root), "Invalid archive path")
                dest.parent.mkdir(exist_ok=True, parents=True)
                dest.write_bytes(archive.extractfile(item).read())
    instrument(root / "encoder.c", mode == "fetch-one")
    if sys.platform == "darwin":
        path = root / "mbuffer.c"
        path.write_text(path.read_text().replace("#define ENABLE_SPIN_LOCKS\n", ""))
    baseline = json.loads((WORK / "roi-build.json").read_text())
    require(baseline["revision"] == PIN and baseline["package_tree"] == TREE, "Wrong baseline")
    require(sha((root / "mbuffer.c").read_bytes()) == baseline["mbuffer_pthreads_sha256"],
            "Mutex configuration mismatch")
    shutil.copyfile(HERE / "trace.h", root / "trace.h")
    hooks = REF / "roi_hooks"
    for name, digest in baseline["adapter_sha256"].items():
        require(sha((hooks / name).read_bytes()) == digest, "Different ROI adapter")
    shutil.copyfile(hooks / "hooks.h", root / "hooks.h")
    cc = os.environ.get("CC", "cc")
    flags = ["-std=gnu11", "-O3", "-I.", "-DENABLE_PARSEC_HOOKS"]
    prefix = os.environ.get("OPENSSL_PREFIX")
    if not prefix and sys.platform == "darwin":
        prefix = next((str(Path(p) / "opt/openssl@3") for p in ("/opt/homebrew", "/usr/local")
                       if (Path(p) / "opt/openssl@3/include/openssl/e_os2.h").exists()), None)
    if prefix:
        flags.append("-I" + prefix + "/include")
    subprocess.run([cc, *flags, "-D_XOPEN_SOURCE=600", "-c", hooks / "clock.c",
                    "-o", "roi_clock.o"], cwd=root, check=True)
    env = dict(os.environ, CC=cc, CFLAGS=shlex.join(flags), LDFLAGS="roi_clock.o", LIBS="")
    subprocess.run(["make", "-j2", "version=pthreads"], cwd=root, env=env,
                   check=True, stdout=sys.stderr)
    (root / "dedup").replace(OUT / mode)
    return dict(encoder_sha256=sha((root / "encoder.c").read_bytes()),
                binary_sha256=sha((OUT / mode).read_bytes()),
                compiler=subprocess.check_output([cc, "--version"], text=True).splitlines()[0])


def overlap(a, b):
    # Disjoint, sorted per-worker intervals. Intersection length in ns.
    i = j = total = 0
    while i < len(a) and j < len(b):
        x, y = a[i], b[j]
        total += max(0, min(x[1], y[1]) - max(x[0], y[0]))
        if x[1] <= y[1]:
            i += 1
        else:
            j += 1
    return total


def union(intervals):
    spans = []
    for start, end, *_ in intervals:
        if spans and spans[-1][1] >= start:
            spans[-1] = (spans[-1][0], max(spans[-1][1], end))
        else:
            spans.append((start, end))
    return spans


def analyze(path, stats):
    stages = {name: [[], []] for name in STAGES}
    for line in path.read_text().splitlines():
        stage, worker, start, end, segment, value = map(int, line.split())
        lane = stages[STAGES[stage]][worker]
        require(start <= end and (not lane or lane[-1][1] <= start), "Invalid trace interval")
        lane.append((start, end, segment, value))
    events = {name: sorted(a + b) for name, (a, b) in stages.items()}
    coarse, fetch, fine, lookup, compress, write = events.values()
    require(len(fine) == len(lookup) == len(write) == stats["chunks"], "Lost chunks")
    require(sum(e[3] for e in fine) == stats["input_bytes"], "Lost bytes")
    require(len(compress) == sum(e[3] for e in lookup) == stats["literals"], "Lost literals")
    require(len(coarse) == 1 and sum(e[3] for e in fetch) == coarse[0][3], "Missing segments")
    groups = sorted({e[2] for e in fine})
    require(groups == list(range(coarse[0][3])), "Incorrect segment IDs")
    misses = [sum(e[3] for e in lane) for lane in stages["lookup"]]
    origin = min(e[0] for e in coarse + fetch)
    last = max(e[1] for e in compress)
    fine_end = max(e[1] for e in fine)
    by_stage = {name: dict(start_ns=min(e[0] for e in rows)-origin,
                           end_ns=max(e[1] for e in rows)-origin,
                           lane_ns=[sum(e[1]-e[0] for e in lane) for lane in stages[name]])
                for name, rows in events.items()}
    return dict(stages=by_stage, fetches=[[e[3] for e in lane if e[3]] for lane in stages["fetch"]],
                misses_by_lane=misses,
                partial_batch_items=sum(n % 20 for n in misses),
                segments=[dict(worker=next(i for i, lane in enumerate(stages["fine"])
                                           if any(e[2] == s for e in lane)),
                               start_ns=min(e[0] for e in fine if e[2] == s)-origin,
                               end_ns=max(e[1] for e in fine if e[2] == s)-origin,
                               bytes=sum(e[3] for e in fine if e[2] == s),
                               fine=sum(e[2] == s for e in fine),
                               compress=sum(e[2] == s for e in compress))
                          for s in groups],
                fine_with_compress_ns=overlap(union(fine), union(compress)),
                fine_overlap_ns=overlap(*stages["fine"]),
                fine_overlap_after_compression_ns=overlap(*[
                    [(max(t, last), u) for t, u, _, _ in lane if u > last]
                    for lane in stages["fine"]]),
                fine_end_minus_last_compression_ns=fine_end-last,
                fine_after_compress=sum(e[1] > last for e in fine),
                lookups_after_compress=sum(e[1] > last for e in lookup),
                writes_after_compress=sum(e[1] > last for e in write),
                last_write_minus_last_compression_ns=write[-1][1]-last,
                last_miss_ns=max(e[1] for e in lookup if e[3])-origin)


def invoke(exe, folder):
    p = subprocess.run([exe, "-c", "-p", "-t", "2", "-i", "input", "-o", "out"],
                       cwd=folder, capture_output=True, timeout=60, check=True)
    require(p.stderr.startswith(b"MONAD_ROI ") and p.stderr.count(b"\n") == 1, "Missing ROI")
    return (folder / "out").read_bytes(), json.loads(p.stderr[10:])


def controls():
    # First 18 complete XOF chunks, then chunks 1021 and 41 (zero based).
    # Their boundaries were located with the serial reference kernel.
    x = hashlib.shake_256(b"dedup-r19").digest(8 << 20)
    yield "mixed", x[:1 << 20] * 8
    yield "unique", x
    yield "aligned", x[:1052048] * 8
    filler = x[180261:180261+5797]
    group = x[:82250] + x[4343184:4343184+9140] + filler * 347
    require(len(group) == (2 << 20) + len(filler), "Invalid generated group")
    data = group * 4
    yield "batch20", data
    yield "late21", data[:-1] + bytes([data[-1] ^ 1])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repeat", type=int, default=5)
    args = parser.parse_args()
    require(args.repeat > 0, "Need positive repeat")
    OUT.mkdir(exist_ok=True, parents=True)
    modes = ("stock", "fetch-one")
    baseline = json.loads((WORK / "roi-build.json").read_text())
    oracle = WORK / "bin/pthreads-roi"
    require(sha(oracle.read_bytes()) == baseline["binary_sha256"][oracle.name], "Stale reference")
    builds = {}
    for mode in modes:
        with tempfile.TemporaryDirectory(dir=OUT) as tmp:
            builds[mode] = build(Path(tmp).resolve(), mode)
    report = {}
    for case, data in controls():
        with tempfile.TemporaryDirectory(dir=OUT) as tmp:
            folder = Path(tmp)
            (folder / "input").write_bytes(data)
            golden, ref = invoke(oracle, folder)
            stats = verify(data, golden)
            require(stats["decisions_sha256"] == GOLDEN[case], "Golden mismatch")
            if case in ("batch20", "late21"):
                require(stats["chunks"] == 1464 and stats["literals"] == (20 if case == "batch20" else 21),
                        f"Unexpected work for {case}: {stats}")
            rows = []
            for i in range(args.repeat):
                for mode in modes[::(-1 if i%2 else 1)]:
                    archive, roi = invoke(OUT / mode, folder)
                    require(archive == golden, "Different archive")
                    trace = folder / "trace.tsv"
                    analysis = analyze(trace, stats)
                    if mode == "fetch-one":
                        require(all(n == 1 for lane in analysis["fetches"] for n in lane),
                                "Invalid experimental dequeue")
                    if analysis["partial_batch_items"]:
                        require(analysis["fine_after_compress"] == 0, "Invalid partial-batch ordering")
                    rows.append(dict(mode=mode, roi=roi, **analysis))
                    trace.unlink()
            report[case] = dict(reference=ref, **stats, rows=rows)
    evidence = dict(baseline=baseline, builds=builds, repeat=args.repeat, threads_per_stage=2,
                    instrument_sha256={name: sha((HERE / name).read_bytes())
                                       for name in ("profile_native.py", "trace.h")},
                    all_archives_equal=True, cases=report)
    (OUT / "results.json").write_text(json.dumps(evidence, indent=2) + "\n")
    print("Median milliseconds. gap = last fine end minus last compression end")
    print("case      mode       ROI    overlap  after   gap   writer-tail   after-runs")
    for case, result in report.items():
        for mode in modes:
            rows = [r for r in result["rows"] if r["mode"] == mode]
            metrics = [statistics.median(r["roi"]["wall_ns"] for r in rows)]
            metrics.extend(statistics.median(r[k] for r in rows) for k in (
                "fine_overlap_ns", "fine_overlap_after_compression_ns",
                "fine_end_minus_last_compression_ns", "last_write_minus_last_compression_ns"))
            count = sum(r["fine_overlap_after_compression_ns"] > 0 for r in rows)
            print(f"{case:9} {mode:10}", *(f"{x / 1e6:7.3f}" for x in metrics), f"  {count}/{len(rows)}")


if __name__ == "__main__":
    main()
