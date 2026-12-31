"""Extract validated measurements from real Survey drivers. No launches here."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import tarfile

from run import ROOT, OUT, LOG, cases

SCHEMA = "give.survey.v1"
SHA = re.compile("[0-9a-f]{64}")


def check(condition, detail):
    if not condition:
        raise ValueError(detail)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def canonical(value):
    return digest(json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode())


def command(*args):
    return subprocess.check_output(args, text=True).strip()


def machine():
    return dict(os=platform.system(), version=platform.mac_ver()[0], arch=platform.machine(),
                cpu=command("sysctl", "-n", "machdep.cpu.brand_string"),
                model=command("sysctl", "-n", "hw.model"), logical=os.cpu_count(),
                memory=int(command("sysctl", "-n", "hw.memsize")),
                sdk=command("dotnet", "--version"), python=platform.python_version(),
                clang=command("clang", "--version").splitlines()[0])


def stats(samples):
    check(samples and all(type(v) in (int, float) and 0 <= v and math.isfinite(v)
                          for v in samples), "invalid observations")
    med = statistics.median(samples)
    cv = statistics.stdev(samples) / statistics.mean(samples) if len(samples) > 1 and any(samples) else 0
    return dict(n=len(samples), median=med, min=min(samples), max=max(samples),
                cv=cv, variable=cv > .1 or max(samples) - min(samples) > med * .25)


class Series:
    def __init__(self, revision, archive):
        self.logs = {r["name"]: r for r in map(json.loads, LOG.read_text().splitlines())}
        self.host = machine()
        self.data = dict(schema=SCHEMA, revision=revision, source_sha256=digest(archive.read_bytes()),
                         host=self.host, host_sha256=canonical(self.host), metrics=[],
                         evidence_sha256={}, captures={})

    def file(self, path):
        p = Path(path).resolve()
        check(p.is_relative_to(ROOT / "tmp"), f"evidence outside tmp: {p}")
        content = p.read_bytes()
        self.data["evidence_sha256"][str(p.relative_to(ROOT))] = digest(content)
        return content

    def raw(self, name, path=None, text=False):
        log = self.logs[name]
        check(log["code"] == 0, f"failed command {name}")
        self.data["captures"][name] = log
        stdout = OUT / (name + ".out")
        content = self.file(stdout)
        if path:
            content = self.file(path)
        return content.decode() if text else json.loads(content)

    def add(self, family, case, variant, boundary, workers, fixture, work, values, source,
            reason="", unit="ms", observations=None):
        samples = list(values)
        info = stats(samples)
        if not reason and len(samples) < 5:
            reason = "Fewer than five observations."
        check(type(workers) is int and workers >= 0, "worker budget")
        identifier = "/".join((family, case, variant, str(workers), boundary, unit))
        path = str(Path(source).resolve().relative_to(ROOT))
        check(path in self.data["evidence_sha256"], path)
        if isinstance(fixture, str):
            check(SHA.fullmatch(fixture), "missing input digest")
        row = dict(id=identifier, family=family, case=case, variant=variant, boundary=boundary,
                   unit=unit, workers=workers, input_sha256=fixture if isinstance(fixture, str)
                   else canonical(fixture), work=work, work_sha256=canonical(work),
                   samples=samples, **info, comparable=not reason,
                   label="descriptive" if reason else "comparable",
                   reason=reason or "Checked work and output. Compare this variant and boundary across revisions only.",
                   evidence=path)
        if observations is not None:
            row["observations"] = observations
        self.data["metrics"].append(row)

    def parsec(self, name="matched", audit_name="matchedaudit"):
        doc, audit = self.raw(name), self.raw(audit_name)
        check(audit["report_sha256"] == digest(self.file(OUT / (name + ".out"))), "ROI raw digest")
        check(doc["repeat"] == (9 if name == "matched" else 5), "unexpected ROI sample size")
        env = doc["environment"]
        check(audit["status"] == "checked" and not audit["warnings"] and audit["artifacts_rehashed"],
              "ROI evidence audit")
        check(self.raw("aotcheck")["build"]["native_sha256"] == doc["aot_build"]["native_sha256"],
              "AOT consistency")
        check(env["processor_override"] is None and env["runtimes"] == [doc["aot_build"]["runtime"]]
              and doc["warmup_blocks"] == 1, "runtime parity")
        check(audit["launches"] == len(doc["runs"]) * (doc["repeat"] + 1) * len(doc["variants"]),
              "missing ROI launches")
        for run, oracle in zip(doc["runs"], audit["runs"], strict=True):
            check(all(oracle[k] == v for k, v in run.items() if k != "rows"), "ROI oracle")
            cuts = run["cuts"]
            count = 1 if cuts == "serial" else 8
            for variant in doc["variants"]:
                rows = [r for r in run["rows"] if r["variant"] == variant]
                check([r["block"] for r in rows] == list(range(-1, doc["repeat"])), "ROI order")
                native = variant == "native"
                for row in rows:
                    check(row["workers"] == count and row["process_ns"] >= row["wall_ns"] > 0,
                          "ROI boundary or budget")
                    check(all(row[k] == run[k] for k in ("chunks", "literals", "output_sha256",
                                                          "decisions_sha256")), "ROI output drift")
                    if native:
                        argv = row["argv"]
                        check("-p" in argv and argv[argv.index("-t") + 1] ==
                              ("1" if count == 1 else "2"), "native preload / stage width")
                    else:
                        details = row["details"]
                        check(details["workers"] == count and 1 <= details["peak_workers"] <= count
                              and details["compressions"] == run["literals"], "managed work mismatch")
                rows = rows[1:]
                work = {k: run[k] for k in ("cuts", "input_bytes", "output_bytes", "chunks", "literals",
                                             "duplicates", "codec", "output_sha256", "decisions_sha256")}
                work.update(reference=doc["reference"], zlib=env["zlib"], preload=True,
                            runtime="native" if native else env["runtimes"][0],
                            budget=("serial" if count == 1 else
                                    "three pairs of stage threads plus input and reorder" if native else
                                    "caller and up to seven helpers"),
                            window=None if native else 64, warmup_blocks=1, seed=doc["seed"])
                observed = {} if native else dict(peak_kernels=[r["details"]["peak_workers"] for r in rows])
                for key, boundary in (("wall_ns", "roi-wall"), ("cpu_ns", "roi-cpu"),
                                      ("process_ns", "process")):
                    values = [r[key] for r in rows]
                    check(statistics.median(values) == oracle["variants"][variant]["median_" + key],
                          "ROI median mismatch")
                    self.add("parsec" if name == "matched" else "parsec-scan", run["case"] + "-" + cuts,
                             variant, boundary, count, run["input_sha256"], work,
                             (v / 1e6 for v in values), OUT / (name + ".out"), observations=observed)


    def scan(self):
        self.parsec("partition", "partitionaudit")

    def queens(self):
        path = Path("tmp/queens/evidence.json")
        d = self.raw("queens", path)
        for board in d["boards"]:
            n, cutoff, valid = board["size"], board["cutoff"], board["valid"]
            fixture = dict(n=n, initial="empty", ordered_columns=True, cutoff=cutoff)
            counts = dict(solutions=valid[-1], candidates=n * sum(valid[:-1]), pairs=board["pairs"],
                          rejected=n * sum(valid[:-1]) - sum(valid[1:]), frontier=valid[cutoff])
            check(valid[-1] == {10: 724, 12: 14200}[n], "solution count")
            for c in board["cases"]:
                arm, w, rows = c["engine"], c["workers"], c["samples"]
                work = dict(counts, cutoff=cutoff, tiering=False, warmups=1)
                check([r["trial"] for r in rows] == list(range(1, len(rows) + 1)), "search trials")
                if arm in ("serial", "omp"):
                    diagnostic = c["probe"]["observed"]
                    check(diagnostic["actual"] == valid[-1] and diagnostic["team"] == w and
                          diagnostic["candidate_tests"] == counts["candidates"] and
                          all(";successful;" in r["row"] for r in rows), "BOTS native search")
                    work.update(explicit_tasks=diagnostic["explicit_created"],
                                rejected_in_tasks=diagnostic["rejected_in_explicit_tasks"],
                                source="BOTS", counts="diagnostic and independent oracle")
                else:
                    for row in rows:
                        out = row["output"]
                        check(all(out[k] == v for k, v in counts.items()) and out["workers"] == w
                              and out["engine"] == arm and out["size"] == n, "managed search")
                    work.update(source="managed", counts="timed", runtime=rows[0]["output"]["runtime"])
                for boundary, values, expected in (
                        ("search", [r["A_ms"] for r in rows], c["A_median_ms"]),
                        ("process", [r["B_process_ns"] / 1e6 for r in rows], c["B_median_ms"])):
                    check(math.isclose(statistics.median(values), expected), "Queens median")
                    self.add("queens", f"n{n}-d{cutoff}", arm, boundary, w, fixture, work, values, path)

    def decomposition(self):
        path = Path("tmp/queens-diagnosis/evidence.json")
        data = self.raw("qdiag", path)
        for rule, medians in data["medians"].items():
            runs = [r for r in data["cases"] if r["variant"] == rule]
            counts = runs[0]["result"]
            check(len(runs) == 2 and all(r["result"] == counts and r["checks"] == 2915
                                        for r in runs), "diagnostic trial mismatch")
            for engine, median in medians.items():
                samples = [x["ticks"] * 1e3 / r["frequency"] for r in runs for x in r["samples"]
                           if x["trial"] > 0 and x["engine"] == engine]
                check(len(samples) == 10 and math.isclose(statistics.median(samples), median),
                      "diagnostic median")
                self.add("queens-layout", rule, engine, "warm-search", 1, dict(n=runs[0]["n"], rule=rule),
                         dict(counts, runtime=runs[0]["runtime"], batches=2), samples, path)
        path = Path("tmp/queens-profile/profile-1.json")
        profile = self.raw("qprof", path)
        for counters in ("all", "placement", "none"):
            for rule in ("original", "bridge", "delta", "cil"):
                values = []
                for r in profile["runs"]:
                    check(sum(r["byPrefix"]) == 14200, "queen solution profile")
                    for x in r["samples"]:
                        if x["trial"] > 0 and x["counters"] == counters and x["rule"] == rule:
                            check(x["solutions"] == 14200 and x["frontier"] == 756, "profile work")
                            values.append(x["ticks"] * 1e3 / r["frequency"])
                self.add("queens-profile", counters, rule, "warm-search", 1, dict(n=12, cutoff=3),
                         dict(counters=counters, solutions=14200, frontier=756), values, path,
                         "Short diagnostic series varying counters and pair arithmetic.")

    def locate(self, key):
        stdout = self.raw(key, text=True)
        matches = re.findall(r'(?:^|\s)(\S*/evidence\.json)(?:\s|$)', stdout)
        check(matches, f"{key} driver did not report a capture")
        return Path(matches[-1])

    def records(self):
        path = self.locate("jq")
        d = self.raw("jq", path)
        check(not d["jq_only"] and len(d["controls"]) == 22, "semantic jq controls")
        stage = self.raw("stage")
        verified = self.raw("stagecheck")
        check(verified["ok"] and verified["cases"] == len(stage["cases"]) == 10
              and verified["resultSha256"] == digest(self.file(OUT / "stage.out"))
              and stage["evidenceSha256"] == digest(self.file(path)), "probe identity")
        for c in d["cases"]:
            name = f"{c['rows']}-{c['target_percent']}-{c['mode']}"
            for arm in ("jq", "give"):
                rows = [x for x in c["samples"] if x["arm"] == arm and not x["warmup"]]
                expected = str(c["logical"]["sum"])
                check(len(rows) == d["repeats"] and all(x["output"] == (expected if arm == "jq"
                      else json.dumps([expected])) for x in rows), "fresh pipeline output")
                work = dict(c["logical"], rows=c["rows"], limit=c["mode"],
                            provider=d["jq"] if arm == "jq" else "Give")
                self.add("jq", name, arm, "process", d["workers"], c["sha256"], work,
                         (x["wall_ns"] / 1e6 for x in rows), path,
                         "CLI protocol and decoding differ. Only logical demand is known.")
        for c in stage["cases"]:
            name = f"{c['rows']}-{c['targetPercent']}-{c['mode']}"
            check(c["expectedCalls"] == c["interpretedCalls"] == c["emittedCalls"], "decoder mismatch")
            work = dict(rows=c["rows"], limit=c["mode"], calls=c["expectedCalls"], total=c["sum"],
                        runtime=stage["runtime"], warmups=stage["warmups"])
            for arm in ("interpreter", "cil"):
                for measure, unit, scale in (("wallNs", "ms", 1e6), ("allocatedBytes", "bytes", 1)):
                    values = [x[measure] for x in c["samples"] if x["engine"] == arm]
                    check(len(values) == stage["pairs"] and
                          statistics.median(values) == c["medians"][arm][measure], "probe samples")
                    self.add("stage", name, arm, "warm-memory", 1, c["inputSha256"], work,
                             (v / scale for v in values), OUT / "stage.out",
                             "Decoder demand too small for stable timing." if unit == "ms"
                             and c["expectedCalls"] < 100 else "", unit)

    def frames(self):
        path = self.locate("discovery")
        d = self.raw("discovery", path)
        p = d["primary"]
        fixture = d["input"]["sha256"]
        work = dict(width=160, height=90, frames=64, amount=p["amount"], threshold=p["threshold"],
                    reported=len(p["records"]), suppressed=p["suppressed"], records=canonical(p["records"]))
        check(work["reported"] == 42 and work["suppressed"] == 22 and d["input"]["frames"] == 64
              and d["work"]["count8"] == 115200, "frame counts")
        for arm in ("ms", "cs"):
            values = [r["ticks"] * 1e3 / p["A"]["frequency"] for r in p["A"]["samples"] if r["arm"] == arm]
            check(len(values) == 6, "scan samples")
            self.add("blackframe", "gray8", arm, "warm-scan", 1, fixture, dict(work, **d["work"]),
                     values, path)
        for arm in ("ms_host", "ffmpeg"):
            rows = [r for r in p["B"]["samples"] if r["arm"] == arm]
            check(len(rows) == 6 and len({r["output_sha256"] for r in rows}) == 1, "frame output")
            self.add("blackframe", "gray8", arm, "process", 1, fixture,
                     dict(work, provider=d["ffmpeg"] if arm == "ffmpeg" else "Give"),
                     (x["ns"] / 1e6 for x in rows), path,
                     "Includes reporting and demux or managed startup. No matched FFmpeg kernel.")
        path = self.locate("segments")
        s = self.raw("segments", path)
        check(s["pairs"] == p["records"] and s["hashes"]["frames.gray"] == fixture, "segment parity")
        k = s["kernel"]
        self.add("blackframe", "gray8", "segments", "warm-scan", 1, fixture, work,
                 (r["ticks"] * 1000 / k["frequency"] for r in k["samples"] if r["round"] >= 0), path)
        self.add("blackframe", "gray8", "segments", "process", 1, fixture, work,
                 (r["ns"] / 1e6 for r in s["process"] if r["arm"] == "segments"), path,
                 "Whole host including file loading and output.")


    def pairs(self):
        d = self.raw("cpu")
        fixture = dict(left=123456789, right=987654321, rounds=8000000)
        for key, runs in d["rows"].items():
            arm, w = key.rsplit("-", 1)
            check(len(runs) == 2, "CPU batches")
            times = []
            for r in runs:
                raw = r["raw"]
                check(len(r["ms"]) == 7 and raw["rounds"] == fixture["rounds"] and
                      raw["workers"] == int(w) and raw.get("pair", raw.get("checksum")) == 2918781402,
                      "pair result")
                expected = ([v / 1e6 for v in raw["samples_ns"]] if arm.startswith("rust-")
                            else [v["wallMs"] for v in raw["samples"]])
                check(expected == r["ms"], "CPU raw times")
                times.extend(expected)
            check(statistics.median(times) == d["summary"][key], "CPU summary")
            self.add("cpu", "pair-8m", arm, "warm-pair", int(w), fixture,
                     dict(pair=2918781402, tiering=False, batches=2, repeats=7,
                          warmups=3 if arm.startswith("rust-") else 4), times, OUT / "cpu.out")
        path = Path("tmp/wasm/node.json")
        wasm = self.raw("wasm", path)
        check(wasm["oracle"]["8000000"]["pair"] == 2918781402, "Wasm oracle")
        for r in wasm["rows"]:
            if r["rounds"] != fixture["rounds"]:
                continue
            values = [x / r["reps"] for x in r["batchMs"]]
            check(math.isclose(statistics.median(values), r["medianMs"]), "Wasm median")
            self.add("wasm", "pair-8m", r["mode"], "warm-" + r["path"], max(1, r["workers"]),
                     fixture, dict(pair=2918781402, node=wasm["version"], reps=r["reps"],
                                   worker_threads=r["workers"]), values, path)
        for group in ("raw", "request"):
            for mode in ("inline", "auto"):
                path = Path(f"tmp/wasm/cold-{group}-{mode}.json")
                cold = self.raw("wasmfresh", path)
                check(all(x["correct"] and x["exit_code"] == 0 for x in cold["samples"]), "Node process")
                self.add("wasm", "pair-8m", mode, "process-" + group, 1 if mode == "inline" else 2,
                         fixture, dict(pair=2918781402, node=wasm["version"], reps=5),
                         (x["wall_ns"] / 1e6 for x in cold["samples"] if x["phase"] == "measure"), path)
        sched = self.raw("scheduler")
        for r in sched["rows"]:
            if r["roundsPerChain"] not in (8000000, None):
                continue
            pair = r["workload"] == "xorshift-pair"
            check(r["expected"] == (2918781402 if pair else 3617886483), "scheduler checksum")
            work = dict(batch=r["batch"], expected=r["expected"], grain=sched["grainRounds"])
            if r["variant"] == "plan":
                counts = r["lastMetrics"]
                check(counts["started"] == counts["completed"] and counts["blocked"] == 0, "plan work")
                work.update(completed=counts["completed"], skipped=counts["skipped"])
            self.add("scheduler", r["workload"], r["variant"], "warm-plan", r["workers"],
                     fixture if pair else dict(skew="synthetic-v1", seeds=sched["seeds"]),
                     work, (v / 1e6 for v in r["ns"]), OUT / "scheduler.out")

    def deployment(self):
        path = Path("tmp/native/evidence.json")
        native = self.raw("native", path)
        wasm = self.raw("wasm", "tmp/wasm/node.json")
        app_path = self.locate("nativeaot")
        app = self.raw("nativeaot", app_path)
        for size, oracle in wasm["oracle"].items():
            fixture = dict(left=123456789, right=987654321, rounds=int(size))
            for arm, r in native["A"][size].items():
                check(r["checked"]["pair"] == oracle["pair"], "LLVM parity")
                if int(size) < 1000:
                    continue
                self.add("native", size, arm, "warm-pair", 2 if arm.endswith("2") else 1,
                         fixture, r["checked"], (x / 1e6 for x in r["samples_ns"]), path)
            rows = [r for r in app["cases"] if r["track"] == "A" and str(r["args"][2]) == size]
            check({r["runtime"] for r in rows} == {"jit", "aot"}, "deployment coverage")
            for row in rows:
                work = row["expected"]
                check(work["pair"] == oracle["pair"], "Native AOT parity")
                if int(size) < 1000:
                    continue
                self.add("deployment", size, row["runtime"] + "-" + row["variant"], "warm-pair",
                         work["workers"], fixture, dict(work, runtime=app["build"]["runtime"]),
                         (x["elapsed_ns"] / 1e6 / work["reps"] for x in row["samples"]), app_path)
        for arm, r in native["B"].items():
            check(r["checked"] == dict(rows=65536, digest=4105621761), "Dense digest")
            self.add("native", "dense", arm, "process", 1, dict(seed=152026, rows=65536),
                     r["checked"], (x / 1e6 for x in r["samples_ns"]), path)
        for row in app["cases"]:
            if row["track"] == "B":
                self.add("deployment", "shipping", row["runtime"], "process", 1,
                         app["orders_sha256"], dict(row["expected"], runtime=app["build"]["runtime"]),
                         (x["wall_ns"] / 1e6 for x in row["samples"]), app_path)

    def runtime(self):
        d = self.raw("memory")
        check(d["ok"], "memory correctness")
        for r in d["trials"]:
            fixture = dict(group=r["group"], iterations=r["iterations"], inputBytes=d["inputBytes"])
            work = {k: r[k] for k in ("calls", "skips", "expectedU32", "hostCopyBytes", "snapshotBytes")}
            checks = {x["checksum"] for x in r["samples"]}
            check(len(checks) == 1, "memory checksum")
            work["checksum"] = checks.pop()
            for key, unit, factor in (("nsPerOp", "ms", 1e6), ("bytesPerOp", "bytes", 1)):
                self.add("memory", r["group"], r["variant"], "warm-op", 1, fixture, work,
                         (v[key] / factor for v in r["samples"]), OUT / "memory.out",
                         "Short operation measured in batches." if key == "nsPerOp" and r["medianNs"] < 100
                         else "", unit)
        d = self.raw("access")
        check(d["ok"], "access correctness")
        for gen in (True, False):
            arm = "generated" if gen else "host"
            for claim in ("Shared", "Exclusive"):
                rows = [r for r in d["a"] if r["generated"] == gen and r["rounds"] == 8000000
                        and r["claim"] == claim]
                check(all(r["result"] == 2918781402 for r in rows), "claim checksum")
                self.add("access", claim, arm, "warm-pair", 2, dict(seeds=d["seeds"], rounds=8000000),
                         dict(pair=2918781402, claim=claim), (r["nsPerPair"] / 1e6 for r in rows),
                         OUT / "access.out")
            for mode in ("OnDemand", "Prefetch", "Eager"):
                rows = [r for r in d["b"] if r["generated"] == gen and r["mode"] == mode]
                keys = ("files", "selected", "pairs", "bytes", "fullHashes", "digest")
                counts = [{k: r["scan"][k] for k in keys} for r in rows]
                check(counts and all(c == counts[0] for c in counts), "access bytes")
                self.add("access", mode, arm, "warm-files", 2, dict(generator=d["workload"]),
                         counts[0], (r["ms"] for r in rows), OUT / "access.out")
        path = Path("tmp/dynamic/evidence.json")
        for r in self.raw("dynamic", path)["cases"]:
            if r["scenario"] != "tree":
                continue
            check(r["nodes"] == 29905 and r["leaves"] == 14953 and r["iterations"] == 7211968,
                  "dynamic traversal")
            work = {k: r[k] for k in ("nodes", "leaves", "iterations", "total", "fingerprint", "capacity")}
            self.add("dynamic", "width-" + str(r["width"]), r["mode"], "warm-tree", r["workers"],
                     dict(seed=42, depth=r["depth"]), work, (v / 1e6 for v in r["evidence"]["samplesNs"]), path)
        d = self.raw("cooperative")
        check(d["ok"] and d["reuseCases"] == 48, "cooperative controls")
        for r in d["measurements"]:
            self.add("cooperative", str(r["rounds"]), "coop" if r["cooperative"] else "baseline",
                     "warm-stream", r["workers"], dict(items=96, rounds=r["rounds"]),
                     dict(transformed=r["transformed"], checksum=r["checksum"]),
                     (v * 1e3 / d["frequency"] for v in r["elapsed"]), OUT / "cooperative.out")
        for case in self.raw("streaming")["runs"]:
            for arm, r in case["variants"].items():
                m = r["metrics"]
                check(r["ok"] and r["decisionSha256"] == case["expected"]["decisions"] and
                      m["committed"] == m["hashes"] == 1024 and m["compressions"] == 768, "stream work")
                self.add("streaming", case["name"], arm, "warm-stream", r["limits"]["workers"],
                         dict(generator=case["name"], rawBytes=m["rawBytes"]),
                         dict(case["expected"], payload=r["payloadSha256"], limits=r["limits"]),
                         r["samplesMs"], OUT / "streaming.out")
        for r in self.raw("logs"):
            self.add("logscan", str(r["records"]), "cil", "process", 4, r["sha256"],
                     dict(records=r["records"], expected_ratio=[3, 1, 1]), r["ms"], OUT / "logs.out")


    def trees(self):
        d = self.raw("uts")
        expected = {"T1": (4130071, 3305118, 10, "1b0607dd20722ac1"),
                    "T3": (4112897, 3599034, 1572, "30cc16e1abec82e3")}
        for name, expected_result in expected.items():
            for engine in ("CSharp", "MonadCil"):
                for workers, cutoff in ((1, 0), (2, 0), (2, 1), (2, 256), (2, 65536)):
                    rows = [r for r in d["samples"] if (r["tree"], r["engine"], r["workers"], r["cutoff"])
                            == (name, engine, workers, cutoff)]
                    check(len(rows) == d["repeats"] and all(tuple(r["result"][k] for k in
                          ("nodes", "leaves", "depth", "checksum")) == expected_result and
                          r["hashes"] == r["branchCalls"] == expected_result[0] for r in rows), "UTS work")
                    self.add("uts", name + "-" + str(cutoff), engine, "warm-search", workers,
                             dict(reference=d["reference"], tree=name), dict(rows[0]["result"], cutoff=cutoff),
                             (r["wallMs"] for r in rows), OUT / "uts.out")

    def files(self):
        for name in ("ninja", "multi"):
            path = self.locate(name)
            d = self.raw(name, path)
            field = "scenario" if name == "ninja" else "name"
            for jobs in (1, 2):
                histories = [h for h in d["histories"] if h["jobs"] == jobs]
                for step in histories[0]["steps"]:
                    rows = [r for h in histories for r in h["steps"] if r[field] == step[field]]
                    def events(r):
                        starts = r["actions"]["start"] if name == "ninja" else r["starts"]
                        return dict(starts=sorted(starts), skipped=sorted(r["skipped"]),
                                    blocked=sorted(r["blocked"]), status=r["exit"],
                                    output=r.get("output", r.get("disk")))
                    check(all(events(x) == events(step) for x in rows), "build event mismatch")
                    fixture = dict(scenario=step[field], inputs=step.get("edits", step.get("number")))
                    self.add("ninja", step[field], name, "process", jobs, fixture, events(step),
                             (x["wall_ns"] / 1e6 for x in rows), path, "Upstream process and filesystem control.")
        d = self.raw("fclones")
        for case, ds in d["datasets"].items():
            for profile, arms in ds["profiles"].items():
                for row in arms:
                    work = row["work"]
                    check(work["groups"] == 9 and work["reportedPaths"] == 18, "file groups")
                    for key, region in (("warmDiscoveryMs", "warm-discovery"),
                                        ("A_discoveryMs", "first-discovery"), ("B_processMs", "process")):
                        self.add("fclones", case + "-" + profile, work["engine"] + "-" + work["schedule"],
                                 region, work["workers"], ds["manifestSha256"],
                                 dict(work, report=ds["reportSha256"]), row[key], OUT / "fclones.out",
                                 "Device scheduling and filesystem caches are not isolated.")
        path = self.locate("alternating")
        alt = self.raw("alternating", path)
        check(alt["manifest"] == d["datasets"][alt["scale"]]["manifestSha256"], "alternate fixture")
        for label in alt["medians"]:
            rows = [r for r in alt["rows"] if r["variant"] == label and r["trial"] != alt["warmupTrial"]]
            self.add("fclones-cli", alt["scale"], label, "process", alt["workersPerPool"],
                     alt["manifest"], dict(profile=alt["profile"], model=alt["model"]),
                     (r["wallMs"] for r in rows), path, "Hash providers and worker pools differ across binaries.")

    def plans(self):
        for r in self.raw("optimizer")["results"]:
            if r["rounds"] != 8000000:
                continue
            check(r["pair"] == 2918781402, "optimizer checksum")
            for arm in ("inline", "forked", "interleaved"):
                self.add("optimizer", "pair-8m", arm, "warm-pair", 2 if arm == "forked" else 1,
                         dict(left=123456789, right=987654321, rounds=r["rounds"]),
                         dict(pair=r["pair"], reps=r["reps"]), (x["nsPerPair"] / 1e6 for x in r[arm]),
                         OUT / "optimizer.out")
        data = self.raw("tasks")
        check(len(data["graphs"]) == len(self.raw("shapes")["graphs"]) == 11, "graph checks")
        for shape, graph in data["graphs"].items():
            g = graph["check"]
            for row in graph["rows"]:
                a = row["A"]
                check(a["tasks"] == g["tasks"] and a["edges"] == g["edges"], "graph work")
                for arm, values in a["ticks"].items():
                    w = 2 if arm in ("planLevels2", "cpu2") else 1
                    self.add("taskbench", shape + "-" + str(row["iterations"]), arm, "warm-point", w,
                             dict(revision=data["pin"], shape=shape, iterations=row["iterations"]),
                             dict(tasks=a["tasks"], edges=a["edges"], batch=a["batch"], depth=a["depth"]),
                             (v * 1000 / a["frequency"] / a["batch"] / a["tasks"] for v in values),
                             OUT / "tasks.out", "Private diagnostic. Three batches and cached native bridge.")
        path = Path("tmp/bots/evidence.json")
        data = self.raw("bots", path)
        for c in data["cases"]:
            cmd = c["command"]
            w = int(c["env"]["OMP_NUM_THREADS"])
            check(all(";successful;" in r["row"] for r in c["samples"]), "BOTS verification")
            for key, boundary, factor in (("A_kernel_us", "kernel", 1e3), ("B_process_ns", "process", 1e6)):
                self.add("bots", "-".join(cmd[cmd.index("-n")+1:]).replace("--", "-"), cmd[0], boundary, w,
                         dict(command=cmd), dict(reference=data["revision"], verified=True),
                         (r[key] / factor for r in c["samples"]), path, "Standalone OpenMP or serial reference.")


    def references(self):
        ref = self.raw("utsref")
        for name, (_, counts) in ref["cases"].items():
            for variant in ("native", "CSharp-1", "CSharp-2", "MonadCil-1", "MonadCil-2"):
                rows = [r for r in ref["samples"] if r["tree"] == name and r["variant"] == variant]
                check(len(rows) == ref["repeats"], "UTS reference trials")
                self.add("uts-ref", name, variant, "process", 2 if variant.endswith("-2") else 1,
                         dict(tree=name, reference=ref["revision"]), dict(tree=counts),
                         (r["wallNs"] / 1e6 for r in rows), OUT / "utsref.out",
                         "Three launches. Managed variants also verify an order-independent checksum.")


def revision_info(archive, revision):
    """Bind a run to an untouched source tree and fingerprint the survey overlay separately."""
    with tarfile.open(archive, "r:") as bundle:
        full = bundle.pax_headers.get("comment", "")
        check(re.fullmatch("[a-f0-9]{7,40}", revision) and full.startswith(revision)
              and re.fullmatch("[a-f0-9]{40}", full), "archive revision mismatch")
        for entry in bundle:
            if not entry.isfile() or entry.name.startswith("Benchmarks/Survey/"):
                continue
            p = ROOT / entry.name
            check(p.resolve().is_relative_to(ROOT) and p.read_bytes() == bundle.extractfile(entry).read(),
                  f"source differs from archive: {entry.name}")
    survey = Path(__file__).parent
    overlay = {p.name: digest(p.read_bytes()) for p in sorted(survey.iterdir())
               if p.suffix in (".sh", ".py", ".txt")}
    return dict(source_revision=full, survey_sha256=canonical(overlay), overlay=overlay)


def assess(data):
    check(data["schema"] == SCHEMA and data["host_sha256"] == canonical(data["host"]), "host digest")
    rows = data["metrics"]
    check(rows and len({r["id"] for r in rows}) == len(rows), "empty series or duplicate identifiers")
    for r in rows:
        check(r["work_sha256"] == canonical(r["work"]) and SHA.fullmatch(r["input_sha256"]),
              "work identity")
        check(all(r[k] == v for k, v in stats(r["samples"]).items()), "summary disagreement")
        check(r["evidence"] in data["evidence_sha256"] and r["reason"] and
              r["label"] == ("comparable" if r["comparable"] else "descriptive"), "eligibility")
    for path, value in data["evidence_sha256"].items():
        p = ROOT / path
        check(p.resolve().is_relative_to(ROOT / "tmp") and value == digest(p.read_bytes()),
              f"raw evidence changed: {path}")


GROUPS = ("parsec", "scan", "queens", "decomposition", "frames", "records", "pairs", "deployment",
          "runtime", "trees", "files", "plans", "references")


def collect(revision, archive, groups=GROUPS):
    os.chdir(ROOT)
    series = Series(revision, archive)
    series.data.update(revision_info(archive, revision))
    for group in groups:
        check(group in GROUPS, "unknown group")
        getattr(series, group)()
    if set(groups) == set(GROUPS):
        for key, cmd in cases(revision).items():
            series.raw(key, text=True)
            check(series.logs[key]["command"] == cmd, f"unexpected command for {key}")
        check("PASS 9000 timed edits" in series.raw("compiler", text=True), "compiler replay")
    series.data["metrics"].sort(key=lambda x: x["id"])
    assess(series.data)
    return series.data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--revision", required=True)
    parser.add_argument("--archive", type=Path, required=True)
    parser.add_argument("--out", type=Path, default=Path("tmp/series.json"))
    parser.add_argument("--groups", nargs="+", choices=GROUPS, default=GROUPS)
    parser.add_argument("--verify", action="store_true", help="require exact re-extraction without writing")
    args = parser.parse_args()
    data = collect(args.revision, args.archive, args.groups)
    if args.verify:
        check(json.loads(args.out.read_bytes()) == data, "series differs from re-extraction")
    else:
        tmp = args.out.with_suffix(".writing")
        tmp.write_text(json.dumps(data, indent=2, allow_nan=False) + "\n")
        tmp.replace(args.out)
    rows = data["metrics"]
    print(args.out, len(rows), "metrics,", sum(x["comparable"] for x in rows),
          "comparable,", sum(x["variable"] for x in rows), "variable")


if __name__ == "__main__":
    main()
