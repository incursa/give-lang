"""Check generated application cases, keeping correctness separate from benchmark timings."""

import argparse
from hashlib import sha256
import json
import os
from pathlib import Path
import platform
import subprocess
import sys
import tempfile

sys.dont_write_bytecode = True
import dedup
import files

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
TMP = ROOT / "tmp"
DEDUP = TMP / "dedup/bin/Dedup.dll"
FCLONES = TMP / "fclones/app/Fclones.dll"
C_BIN = TMP / "dedup-reference/bin"
RUST_BIN = TMP / "fclones-reference/target/release"


def invoke(args):
    env = dict(os.environ, DOTNET_PROCESSOR_COUNT="2", RAYON_NUM_THREADS="2",
               MSBUILDDISABLENODEREUSE="1", FCLONES_VERIFY_TRACE="1")
    proc = subprocess.run(args, cwd=ROOT, env=env, stdin=subprocess.DEVNULL, capture_output=True, timeout=90)
    if proc.returncode:
        raise ValueError(f"{args} exited {proc.returncode}: {proc.stderr[-500:]!r}")
    return proc


def check_build(app, binaries):
    # Upstream binary names alone are insufficient evidence of the revision.
    if app == "dedup":
        manifest = C_BIN.parent / "build.json"
        pin = "9484e00b731815533b0014c5db8615865cafa8c0"
        key = "binary_sha256"
    else:
        manifest = RUST_BIN.parents[1] / "build.json"
        pin = "a74f90d293e05856d19a4c0ac2b29b46ef16cf23"
        key = "binaries"
    metadata = json.loads(manifest.read_bytes())
    if metadata["revision"] != pin or any(metadata[key][p.name] != digest(p) for p in binaries):
        raise ValueError(f"Stale or mismatched {app} reference binaries")
    return {"revision": pin, "fixes": metadata.get("fixes", []), "manifest_sha256": digest(manifest)}


def digest(path):
    return sha256(path.read_bytes()).hexdigest()


def compare(expected, observed):
    wrong = {k: (v, observed.get(k)) for k, v in expected.items()
             if type(observed.get(k)) is not type(v) or observed[k] != v}
    if wrong:
        raise ValueError(f"Expected and observed fields differ: {wrong}")
    return {key: observed[key] for key in expected}


def case(rows, **labels):
    row = dict(**labels, ok=False)
    rows.append(row)
    return row


def scan_files(folder, targets, rows):
    for name, items, links, symlinks in files.fixtures():
        path = folder / name
        files.create(path, items, links, symlinks)
        before = files.snapshot(path)
        expected = files.groups(items, links)
        manifest = {n: sha256(b).hexdigest() for n, b in items.items()}
        fingerprint = sha256(json.dumps([manifest, links, symlinks], sort_keys=True).encode()).hexdigest()

        def record(track, engine, **config):
            return case(rows, app="fclones", fixture=name, manifest_sha256=fingerprint,
                        expected=expected, track=track, engine=engine, **config)

        def check_rust(row, response):
            report = json.loads(response.stdout)
            row["actual"] = files.upstream(report, path, items, links)
            files.check_groups(row["actual"], expected)
            row["stats"] = compare(files.report_stats(expected, items, links), report["header"]["stats"])
            files.check_tree(path, items, links, symlinks, before)

        if "upstream" in targets:
            row = record("B", "rust-cli", width=2)
            run = invoke([RUST_BIN / "fclones", "group", "--format", "json", "--no-ignore",
                          "--min", "1", "--max-prefix-size", "4096", "--max-suffix-size", "4096",
                          "--hash-fn", "sha256", "--threads", "default:2,2", "--threads", "main:2", "--", path])
            check_rust(row, run)
            row["ok"] = True

            row = record("A", "rust-discovery-probe", width=2)
            run = invoke([RUST_BIN / "discovery", "probe", "2", path])
            check_rust(row, run)
            probe, = [json.loads(s[6:]) for s in run.stderr.splitlines() if s.startswith(b"PROBE ")]
            if probe["suffix_threshold"] not in (65536, 67108864):
                raise ValueError("Unknown device threshold")
            profile = "ssd" if probe["suffix_threshold"] == 65536 else "other"
            model = files.work(items, links, profile, "host")
            row["work"] = compare(dict(prefix_hashes=model["prefixFiles"], suffix_hashes=model["suffixFiles"],
                                       full_hash_bytes=model["fullBytes"]), probe)
            row["threshold"] = probe["suffix_threshold"]
            row["ok"] = True

        if "ports" in targets:
            for engine in ("host", "cil"):
                for profile, schedule, workers, samples in (("ssd", "groups", 1, 0), ("ssd", "files", 2, 0),
                                                             ("other", "groups", 2, 0), ("ssd", "groups", 2, 1)):
                    row = record("A" if samples else "B", engine, width=workers, schedule=schedule, profile=profile)
                    args = ["dotnet", FCLONES, path, str(workers), profile, schedule, engine]
                    run = invoke(args + ([str(samples)] if samples else []))
                    row["actual"] = json.loads(run.stdout)
                    files.check_groups(row["actual"], expected)
                    files.check_tree(path, items, links, symlinks, before)
                    model = files.work(items, links, profile, engine)
                    model.update(workers=workers, schedule=schedule, engine=engine, groups=len(expected),
                                 reportedPaths=sum(map(len, expected)), threshold=65536 if profile == "ssd" else 67108864)
                    metrics = json.loads(run.stderr)
                    row["work"] = compare(model, metrics)
                    if len(metrics["kernelMs"]) != samples:
                        raise ValueError("Unexpected number of discovery samples")
                    row["ok"] = True


def port_dedup(folder, rows, base, source, blocks, mode):
    cuts, window = base["cuts"], base["window"]
    expected = dict(**base["expected"], mode=mode, cuts=cuts, workers=base["width"], window=window,
                    input_bytes=base["input_bytes"], input_sha256=base["input_sha256"])
    opts = ["--input", source, "--mode", mode, "--workers", str(base["width"]),
            "--window", str(window), "--cuts", cuts]
    # A contains no zlib or archive writes. Distinguish selection from actual work.
    row = case(rows, **base, track="A", engine=mode)
    response = invoke(["dotnet", DEDUP, "kernel", *opts, "--warmup", "0", "--repeat", "1"])
    row["actual"] = compare(dict(**expected, track="A", compressions=0), json.loads(response.stdout))
    row["ok"] = True

    row = case(rows, **base, track="B", engine=mode)
    key = f"{source.stem}-{mode}-{cuts}-{base['width']}"
    archive, trace = folder / (key + ".ddp"), folder / (key + ".trace")
    response = invoke(["dotnet", DEDUP, "encode", *opts, "--output", archive, "--trace", trace])
    row["actual"] = dedup.inspect(archive.read_bytes(), source.read_bytes(), blocks)
    if sha256(trace.read_bytes()).hexdigest() != expected["decisions_sha256"]:
        raise ValueError("Sidecar differs from predicted decisions")
    # All fixtures are below the byte cap, so every batch is window-limited.
    sizes = [sum(map(len, blocks[i:i+window])) for i in range(0, len(blocks), window)]
    work = dict(**expected, **row["actual"], track="B", verified=True, compressions=expected["unique"],
                peak_in_flight=min(window, len(blocks)), batches=len(sizes), peak_raw_bytes=max(sizes))
    metrics = json.loads(response.stdout)
    row["work"] = compare(work, metrics)
    row["work"].update(compare(dict(skipped_deflate=expected["duplicates"]), metrics["metrics"]))
    return row, archive


def scan_dedup(folder, targets, rows):
    for name, data in dedup.fixtures():
        source = folder / f"{name}.dat"
        source.write_bytes(data)
        for policy in ("serial", "pthreads"):
            blocks = list(dedup.chunks(data, policy))
            expected = dedup.summarize(blocks)
            base = dict(app="dedup", fixture=name, input_sha256=sha256(data).hexdigest(),
                        input_bytes=len(data), cuts=policy, expected=expected)
            if "upstream" in targets:
                if policy == "serial":
                    row = case(rows, **base, track="A", width=1, engine="c-decision-driver")
                    out = invoke([C_BIN / "kernel", source, "1"]).stdout
                    row["actual"] = compare({"chunks": len(blocks), "decisions_sha256": expected["decisions_sha256"],
                                             "record_bytes": len(blocks) * 29},
                                            dict(chunks=int.from_bytes(out[8:16], "little"),
                                                 decisions_sha256=sha256(out[16:]).hexdigest(), record_bytes=len(out) - 16))
                    row["ok"] = True
                width = 1 if policy == "serial" else 2
                row = case(rows, **base, track="B", width=width, engine="upstream")
                upstream = folder / f"{name}-{policy}.ddp"
                invoke([C_BIN / policy, "-c", "-p", "-t", str(width), "-i", source, "-o", upstream])
                row["actual"] = dedup.inspect(upstream.read_bytes(), data, blocks)
                if "ports" in targets:
                    decoded = folder / f"{name}-{policy}.decoded"
                    invoke(["dotnet", DEDUP, "decode", "--input", upstream, "--output", decoded])
                    if decoded.read_bytes() != data:
                        raise ValueError("Port decoder disagrees with upstream archive")
                    row["decoded_by_port"] = True
                row["ok"] = True
            if "ports" in targets:
                for workers, window in ((1, 1), (2, 7)):
                    for mode in ("cs", "cil"):
                        cfg = dict(base, width=workers, window=window)
                        row, archive = port_dedup(folder, rows, cfg, source, blocks, mode)
                        if "upstream" in targets:
                            row["identical_to_upstream"] = archive.read_bytes() == upstream.read_bytes()
                            decoded = archive.with_suffix(".raw")
                            invoke([C_BIN / "serial", "-u", "-i", archive, "-o", decoded])
                            if decoded.read_bytes() != data:
                                raise ValueError("Upstream decoder disagrees with port archive")
                            row["decoded_by_upstream"] = True
                        row["ok"] = True
            if source.read_bytes() != data:
                raise ValueError("Input was modified")


def counter_controls():
    expected = {"workers": 1, "fullFiles": 2}
    corrupt = {"wrong-workers": {"workers": 2, "fullFiles": 2},
               "missing-work": {"workers": 1},
               "boolean-count": {"workers": True, "fullFiles": 2}}
    for name, observed in corrupt.items():
        try:
            compare(expected, observed)
        except ValueError:
            continue
        raise AssertionError(f"Undetected negative control: {name}")
    return list(corrupt)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--target", choices=("ports", "upstream", "all", "self"), default="ports")
    parser.add_argument("--app", choices=("both", "dedup", "fclones"), default="both")
    parser.add_argument("--build", action="store_true", help="build the requested .NET ports first")
    args = parser.parse_args()
    targets = {"ports", "upstream"} if args.target == "all" else {args.target}
    TMP.mkdir(exist_ok=True)
    report = Path(tempfile.mkdtemp(dir=TMP, prefix="appchecks-")) / "evidence.json"
    attribution = {
        "dedup": "Host segmentation, parallel maps, serial ownership and sink, SHA-1 and zlib. "
                 "CIL mode supplies callback dispatch, classification and conditional compression.",
        "fclones": "Host inventory, range hashing, regrouping, parallel loops and reporting. "
                   "CIL mode supplies stage admission, thresholds and group filtering.",
        "A": "Decision kernel or discovery probe. Dedup upstream kernel has serial cuts only.",
        "B": "Full encode or duplicate grouping CLI with generated inputs. Output formats differ.",
        "limits": "Workers describe per-stage or per-pool widths. Logical work excludes device I/O, "
                  "actual thread occupancy and elapsed time."}
    result = dict(attribution=attribution, command=["python3", "Benchmarks/AppChecks/check.py", *sys.argv[1:]],
                  scripts={p.name: digest(p) for p in HERE.glob("*.py")},
                  schema="appchecks.v1", scope="correctness only, generated data, no timing claim",
                  target=args.target, app=args.app, python=platform.python_version(),
                  system=platform.system(), arch=platform.machine(), rows=[], ok=False)
    try:
        if "ports" in targets:
            result["dotnet"] = invoke(["dotnet", "--version"]).stdout.decode().strip()
        result["negative_controls"] = dedup.controls() + files.controls() + counter_controls()
        with tempfile.TemporaryDirectory(dir=TMP, prefix="case-") as name:
            for app, check, dll, refs in (("fclones", scan_files, FCLONES, [RUST_BIN / "fclones", RUST_BIN / "discovery"]),
                                          ("dedup", scan_dedup, DEDUP, [C_BIN / n for n in ("kernel", "serial", "pthreads")])):
                if args.app not in (app, "both") or "self" in targets:
                    continue
                if args.build and "ports" in targets:
                    invoke(["sh", HERE.parent / app.capitalize() / "run.sh", "build"])
                if "upstream" in targets:
                    result[app + "_reference"] = check_build(app, refs)
                rules = "DedupRules.dll" if app == "dedup" else "DuplicateRules.dll"
                port_files = [dll, dll.parent / "Monad.Runtime.dll", dll.parent / rules]
                binaries = (port_files if "ports" in targets else []) + (refs if "upstream" in targets else [])
                result[app + "_sha256"] = {p.name: digest(p) for p in binaries}
                check(Path(name), targets, result["rows"])
        if not all(r["ok"] for r in result["rows"]):
            raise ValueError("Incomplete case")
        result["counts"] = {track: sum(r["track"] == track for r in result["rows"])
                            for track in ("A", "B")}
        result["ok"] = True
    except (ValueError, TypeError, OSError, KeyError, AssertionError, subprocess.SubprocessError) as error:
        result["error"] = str(error).replace(str(ROOT), "<root>")
    report.write_text(json.dumps(result, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    print(f"{'PASS' if result['ok'] else 'FAIL'} cases={len(result['rows'])} "
          f"controls={len(result.get('negative_controls', []))} {report.relative_to(ROOT)}")
    if not result["ok"]:
        raise SystemExit(result["error"])


if __name__ == "__main__":
    main()
