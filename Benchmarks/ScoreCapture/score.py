"""Revalidate the raw evidence and prepare one record per process configuration."""
import hashlib
import json
import re
import subprocess
import sys
import tarfile
from pathlib import Path

import pipelines as p
import queens as s
from metrics import stats
from queens import HERE, ROOT, TMP, OUT, VERSION, q, require

SURVEY = TMP / "survey"
CARD = TMP / "scorecard.json"


def packages():
    expected = json.loads((HERE / "packages.json").read_bytes())
    files = []
    for cache in ("dedup-aot-cache", "native-aot-packages"):
        paths = sorted((TMP / cache).glob("*/10.0.16/*.nupkg"))
        actual = {f.name: q.digest(f) for f in paths}
        for name, sha in expected.items():
            if cache == "dedup-aot-cache" and name.startswith("microsoft.netcore.app.host."):
                continue
            require(actual.get(name) == sha, "missing or changed cached package " + name)
        require(actual.items() <= expected.items(), "unexpected .NET package")
        files.extend(paths)
    return files


def source(archive):
    with tarfile.open(archive) as tar:
        rev = tar.pax_headers.get("comment", "")
        require(re.fullmatch("[0-9a-f]{40}", rev), "missing archive revision")
        checked = set()
        for member in tar:
            if not member.isfile() or member.name.startswith("Benchmarks/ScoreCapture/"):
                continue
            path = (ROOT / member.name).resolve()
            require(path.is_relative_to(ROOT) and path.read_bytes() == tar.extractfile(member).read(),
                    "source mismatch " + member.name)
            checked.add(member.name)
        require({"Benchmarks/Queens/compare.py", "Benchmarks/Discovery/Frames.gv", "Benchmarks/Jq/Case.gv",
                 "Benchmarks/DedupReference/compare_roi.py", "Experiments/Library/Cil.Search.cs"} <= checked,
                "incomplete archive")
    return dict(revision=rev, archive_sha256=q.digest(archive), files_checked=len(checked))


def check_queens(doc):
    require((doc["runtime"], doc["seed"], doc["cutoff"], doc["repeat"]) ==
            (VERSION, s.SEED, s.DEPTH, s.REPEAT), "Queens protocol")
    require(doc["files"] == s.files(), "Queens artifacts")
    for n in s.SIZES:
        require(doc["oracle"][str(n)] == s.expected(n), "Queens oracle")
    for row, key in zip(doc["rows"], s.order(), strict=True):
        require(type(row["block"]) is int and type(row["B_process_ns"]) is int, "invalid process sample")
        s.validate(row, key)
    for probe, (n, w) in zip(doc["probes"], ((n, w) for n in s.SIZES for w in (0, 1, 2)), strict=True):
        obs = probe["observed"]
        raw = " ".join(str(obs[k]) for k in ("actual", "team", "explicit_created", "explicit_completed",
                                            "taskwait_begins", "completing_threads"))
        case = q.bots.Case("nqueens", n, s.DEPTH if w else 0, w)
        require((probe["size"], probe["threads"]) == (n, w) and case.env(True) == probe["env"]
                and q.audit.inspect(case, raw) == obs, "invalid OMPT probe")


def queens_rows(doc):
    check_queens(doc)
    for size in s.SIZES:
        for mode, w in s.CELLS:
            measured = [r for r in doc["rows"] if r["size"] == size and r["mode"] == mode
                        and r["workers"] == w and r["block"] >= 0]
            participants = [r["output"]["mapThreads"] for r in measured if "output" in r]
            yield dict(family="queens", case=f"N{size}", engine=mode, workers=w,
                       cutoff=None if mode == "bots-serial" else s.DEPTH,
                       input_sha256=hashlib.sha256(f"empty:{size}x{size}".encode()).hexdigest(),
                       work=doc["oracle"][str(size)], map_threads=participants,
                       roi_ms=stats(r["A_ms"] for r in measured),
                       process_ms=stats(r["B_process_ns"]/1e6 for r in measured))


def parsec_rows(doc, audit):
    require(doc["environment"]["runtimes"] == [VERSION] and doc["aot_build"]["runtime"] == VERSION
            and doc["environment"]["processor_override"] is None, "runtime or CPU mismatch")
    require(audit["status"] == "checked" and not audit["warnings"] and audit["artifacts_rehashed"]
            and audit["launches"] == 240 and audit["rejections"]
            and audit["report_sha256"] == q.digest(SURVEY / "matched.out"), "PARSEC audit mismatch")
    require(doc["repeat"] == 9 and doc["cases"] == ["simdev", "mixed"] and doc["cuts"] == ["serial", "pthreads"]
            and doc["variants"] == ["native", "cil-window", "cil-cooperative", "cs-cooperative",
                                    "aot-window", "aot-cooperative"], "PARSEC matrix")
    for run, verified in zip(doc["runs"], audit["runs"], strict=True):
        work = {k: v for k, v in run.items() if k != "rows"}
        require(all(verified[k] == v for k, v in work.items()), "audit work mismatch")
        for name in doc["variants"]:
            rows = [r for r in run["rows"] if r["variant"] == name and r["block"] >= 0]
            ms = stats(r["wall_ns"]/1e6 for r in rows)
            require(ms["median"] == verified["variants"][name]["median_wall_ns"]/1e6, "PARSEC clock")
            yield dict(family="parsec", case=run["case"], engine=name, cuts=run["cuts"],
                       workers=rows[0]["workers"], input_sha256=work["input_sha256"], work=work,
                       peak_workers=[r["details"]["peak_workers"] for r in rows if name != "native"],
                       roi_ms=ms, process_ms=stats(r["process_ns"]/1e6 for r in rows))


def pipeline_rows(doc):
    # Reconstruct the inputs independently of the stored summaries, without writing fixtures.
    gray, dense = p.WORK / "frames.gray", p.WORK / "dense.jsonl"
    frames = p.frames.generate()
    require(gray.read_bytes() == b"".join(frames), "unexpected frame bytes")
    data = dense.read_bytes()
    require(data == b"".join(f"{x}\n".encode() for x in p.jq.generate(262144, 90)), "unexpected jq bytes")
    work = dict(width=160, height=90, frames=64, threshold=32, amount=98, reported=42, suppressed=22,
                pairs=[list(pair) for pair in p.frames.oracle(frames, 32, 98)])
    cases = {"frames": (gray, "ffmpeg", work)}
    for mode in p.jq.MODES:
        cases[mode] = (dense, "jq", dict(rows=262144, target_percent=90, **p.jq.oracle(data, mode)))
    require(doc["seed"] == 3401 and p.summarize(doc, cases) == doc["rows"], "pipeline summary mismatch")
    return doc["rows"]


def assemble(archive):
    raw = [OUT / "queens.json", SURVEY / "matched.out", SURVEY / "matchedaudit.out", TMP / "pipelines.json"]
    queens, dedup, audit, pipelines = (json.loads(f.read_bytes()) for f in raw)
    rerun = subprocess.check_output([sys.executable, "-B", "Benchmarks/RoiAudit/audit.py", raw[1],
                                     "--artifacts-root", ".", "--controls"], cwd=ROOT)
    require(json.loads(rerun) == audit, "independent PARSEC replay failed")
    require(queens["host"] == pipelines["host"] == dedup["environment"]["os"], "different hosts")
    rows = [*queens_rows(queens), *parsec_rows(dedup, audit), *pipeline_rows(pipelines)]
    require(len(rows) == 47, "incomplete scorecard")
    files = raw + packages() + [HERE / name for name in ("score.py", "capture.py", "packages.json")]
    files.append(OUT / "build-aot/bin/SearchHost/release_osx-arm64/SearchHost.dll")
    files.extend(p.WORK / f"build-{case}-aot/bin/Process/release_osx-arm64/Process.dll" for case in p.CASES)
    return dict(schema="give.score.v1", **source(archive), runtime=VERSION,
                host={k: queens[k] for k in ("host", "cpu", "cpus", "sdk", "clang")},
                bots=q.bots.PIN, parsec=dedup["reference"], ffmpeg=pipelines["ffmpeg"], jq=pipelines["jq"],
                files={str(f.relative_to(ROOT)): q.digest(f) for f in files}, rows=rows)
