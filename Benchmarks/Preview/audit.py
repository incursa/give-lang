"""Validate the work, trial counts and measured boundaries of Preview controls."""
from itertools import product
from statistics import median
import sys

from evidence import HERE, digest, fields, require, require_numbers, require_rows
from Domain import measure as period
from Service import drive as service
from Demand import measure as demand

sys.path.append(str(HERE.parent))
from Ninja import oracle, multi_oracle

CPU = (("csharp", "direct", 1), ("csharp", "fused", 1), ("csharp", "parallel", 2),
       ("cil", "serial", 1), ("cil", "auto", 1), ("cil", "auto", 2),
       ("rust", "seq", 1), ("rust", "fused", 1), ("rust", "rayon", 1),
       ("rust", "rayon", 2), ("rust", "dispatch", 2))


def process(row):
    require_numbers([row["peakBytes"], row["cpuMs"]], 2)


def cpu(doc):
    require(doc["rust"] is True and doc["rounds"] == 8_000_000 and doc["checksum"] == 2918781402, "CPU settings")
    rows = require_rows(doc["samples"], ("engine", "mode", "workers", "batch"),
                        ((*arm, i) for arm in CPU for i in range(5)))
    for (engine, mode, workers, _), row in rows.items():
        raw = row["raw"]
        require(raw["rounds"] == doc["rounds"] and raw["checksum"] == doc["checksum"] and
                raw["workers"] == workers, "CPU work")
        if engine == "rust":
            require(raw["pair"] == doc["checksum"] and raw["mode"] == mode and raw["pairs"] == 1, "Rust work")
            times = [t / 1e6 for t in raw["samples_ns"]]
        else:
            require(raw["processors"] == 2 and raw["variant"] == mode and
                    (workers == 1 or raw["probe"]["gatePassed"] is True), "CPU worker policy")
            times = [s["wallMs"] for s in raw["samples"]]
            require(median(times) == raw["medianWallMs"], "CPU summary")
        require_numbers(times, 11)
        require(row["ms"] == times, "CPU samples")
    return rows


def streams(run):
    doc = run["jq"]
    require(doc["schema"] == "give.jq.v1" and doc["repeats"] == 9 and doc["workers"] == 1
            and doc["generated"] and not doc["jq_only"] and len(doc["controls"]) == 22, "Wrong jq settings")
    inputs = ((0, 0), (4096, 1), (4096, 90), (262144, 1), (262144, 90))
    rows = require_rows(doc["empty_controls"] + doc["cases"], ("rows", "target_percent", "mode"),
                        ((n, rate, mode) for n, rate in inputs for mode in ("full", "take10")))
    for key, row in rows.items():
        values = require_rows(row["samples"], ("arm", "index"), product(("jq", "give"), range(-1, 9)))
        for (arm, i), item in values.items():
            total = row["logical"]["sum"]
            require(item["warmup"] is (i == -1) and item["output"] == (str(total) if arm == "jq" else f'["{total}"]')
                    and item["cpu_ns"] == item["user_ns"] + item["system_ns"], "jq work or warm-up")
        for field in ("wall_ns", "cpu_ns"):
            for arm in ("jq", "give"):
                series = [values[arm, i][field] for i in range(9)]
                require_numbers(series, 9)
                require(row["medians"][arm][field] == median(series), "jq summary")
    stages = []
    for name in ("stage1", "stage2"):
        report = run[name]
        require(report["schema"] == "give.stage-probe.v1" and report["evidenceSha256"] == run.hashes["jq"]
                and report["pairs"] == 6 and report["faultControls"] == 8 and report["warmups"] == 4
                and report["indexBytes"] == 0 and report["workers"] == report["processors"] == 1 and
                report["runtime"] == run["stage1"]["runtime"] and report["binaries"] == run["stage1"]["binaries"],
                "Stage identities")
        batch = require_rows(report["cases"], ("rows", "targetPercent", "mode"), rows)
        for key, entry in batch.items():
            expected = rows[key]
            require(entry["interpretedCalls"] == entry["emittedCalls"] == entry["expectedCalls"]
                    == expected["logical"]["rows_needed"] and entry["sum"] == expected["logical"]["sum"]
                    and entry["planSha256"] == doc["plans"][key[2]] and entry["inputSha256"] == expected["sha256"],
                    "Different logical demand or answer")
            order = [(i, arm) for i in range(6) for arm in
                     (("cil", "interpreter") if i % 2 else ("interpreter", "cil"))]
            require([(s["pair"], s["engine"]) for s in entry["samples"]] == order, "Stage pair order")
            for arm in ("cil", "interpreter"):
                for field in ("wallNs", "allocatedBytes"):
                    values = [s[field] for s in entry["samples"] if s["engine"] == arm]
                    # Timer quantization can produce a zero duration for an empty input.
                    require_numbers(values, 6, zero=True)
                    require(median(values) == entry["medians"][arm][field], "Stage summary")
        stages.append(batch)
    return rows, stages


def ninja(doc, multi):
    """Replay logged events and output bytes. Inode checks run only in the original lab."""
    require(doc["schema"] == ("give.ninja.multi.v1" if multi else "give.ninja.v1")
            and (doc["generated"] if multi else doc["workload"] == "generated four-action graph")
            and doc["repeats"] == 9, "Ninja settings")
    rows = require_rows(doc["histories"], ("jobs", "trial"), product((1, 2), range(9)))
    for (jobs, _), row in rows.items():
        before = {}
        cases = list(multi_oracle.CASES) if multi else oracle.SCENARIOS
        for item, case in zip(row["steps"], cases, strict=True):
            after = {k: (v.encode("ascii"),) for k, v in item["disk" if multi else "output"].items() if v is not None}
            events = item["events"]
            started = [r[0] for r in events if r[1] == "start"]
            if multi:
                peak = multi_oracle.verify(case, jobs, item["exit"], events, before, after, item["logged"])
                require(item["name"] == case and item["starts"] == started, "Multi-output history")
                blocked = list(multi_oracle.ALL[1:]) if item["exit"] else []
                all_actions = multi_oracle.ALL
            else:
                peak = oracle.verify(case, jobs, item["exit"], events, before, after)
                require(item["scenario"] == case.name and item["actions"] ==
                        {s: [a for a, phase in events if phase == s] for s in ("start", "published", "unchanged", "failed")}
                        and sorted(item["ninja_log_completed"]) == sorted(case.published + case.unchanged),
                        "Ninja history")
                blocked = ["total"] if item["exit"] else []
                all_actions = oracle.ALL
            require(peak == item["peak_active"] and item["blocked"] == blocked and
                    item["skipped"] == [a for a in all_actions if a not in started and a not in blocked]
                    and item["cpu_ns"] == item["user_ns"] + item["system_ns"], "Ninja work")
            require_numbers([item["wall_ns"], item["cpu_ns"]], 2)
            before = after
    return rows


def scaling(doc):
    rows = require_rows(doc["samples"], ("engine", "workers", "trial"),
                        product(("bots-omp", "jit", "aot"), (1, 4, 8), range(9)))
    for (engine, workers, _), row in rows.items():
        process(row)
        require(0 < row["regionMs"] <= row["processMs"] and
                (engine == "bots-omp" or 1 <= row["mapThreads"] <= workers), "Inconsistent search work")
    return rows


def domain(doc):
    build = doc["build"]
    api = build["api"]
    require(build["runtime"] == period.RUNTIME and api["schema"] == "give.numeric.v1" and
            api["leaves"] == ["long"] * 4 and api["output"] == "long" and build["slots"] <= 256,
            "Domain deployment contract")
    require(set(doc["compute"]) == {"valid", "mixed"}, "Domain workloads")
    for case, group in doc["compute"].items():
        data = list(period.rows(case))
        require(group["input"] == digest(period.csv(data)) and group["rows"] == len(data) == 2048 and
                group["failures"] == sum(row[4] != 0 for row in data), "Domain fixture")
        rounds = {k: n for k, _, _, n in period.kernels(HERE)}
        require(group["engines"].keys() == rounds.keys(), "Incomplete domain targets")
        for engine, result in group["engines"].items():
            count = rounds[engine]
            version = (build["node"] if "wasm" in engine else "native" if engine == "native"
                       else f'{build["runtime"]},{"aot" not in engine},1')
            require(result["version"] == version and result["queries"] == count * len(data) and
                    result["statusSum"] == count * sum(row[4] for row in data) and
                    result["checksum"] == str(count * sum(row[5] for row in data) % 2**64), "Domain totals")
            require_numbers([s["ns"] for s in result["samples"]], 9)
            if engine == "native" or "wasm" in engine:
                require(all(s["allocation"] is None for s in result["samples"]), "Wrong allocation boundary")
            else:
                require_numbers([s["allocation"] for s in result["samples"]], 9, zero=True)
            process(result)
    targets = period.commands(HERE).keys()
    require(doc["installedBytes"].keys() == targets, "Deployment list")
    require_numbers(list(doc["installedBytes"].values()), len(targets))
    for key, limit, trials in (("startup", 1, 100), ("batch", 2048, 9)):
        data = list(period.rows("mixed"))[:limit]
        group = doc[key]
        require(group["rows"] == limit and group["engines"].keys() == targets and
                group["input"] == digest(period.csv(r[:4] for r in data)) and
                group["expected"] == digest(period.csv(r[4:] for r in data)), "CSV work")
        for values in group["engines"].values():
            require(len(values) == trials, "Missing launch")
            for row in values:
                require(0 < row["firstMs"] <= row["processMs"], "Invalid first response")
                process(row)


def calendar(doc):
    require(doc["build"]["runtime"] == period.RUNTIME, "Calendar runtime")
    require(doc["warmup"] == service.describe(service.requests(1024)), "Different warm-up")
    runs = {}
    for key, count, rate, n in (("bulk", 8192, 0, 9), ("paced", 2048, 1000, 3)):
        group = doc[key]
        expected = service.describe(service.requests(count, 1024))
        require(fields(group, *expected) == expected and group["rate"] == rate, "Calendar outcomes or request load")
        rows = require_rows(group["samples"], ("engine", "workers", "trial"),
                            product(service.ENGINES, (1, 4, 8), range(n)))
        for row in rows.values():
            process(row)
            require(0 < row["ms"] <= row["processMs"], "Trial exceeds process")
            if rate:
                require_numbers(row["latencyNs"], count)
                require_numbers(row["scheduleLagNs"], count, zero=True)
                arrived = [i * (10**9 // rate) + ns for i, ns in enumerate(row["latencyNs"])]
                require(all(a >= s for a, s in zip(row["latencyNs"], row["scheduleLagNs"])) and
                        max(arrived) / 1e6 == row["ms"], "Invalid latency or arrival series")
        runs[key] = rows
    rows = require_rows(doc["direct"], ("engine", "name", "trial"), product(service.ENGINES, service.CASES, range(9)))
    for row in rows.values():
        require(row["count"] == (256 if row["name"] in ("contract", "cancelled") else 4096), "Direct entry count")
        require_numbers([row["ns"], row["bytes"]], 2)
    return runs | dict(direct=rows)


def stream_work(doc):
    controls = doc["controls"]
    require(controls["dormant"]["decoded"] == 11 and controls["dormant"]["consumed"] == 77
            and controls["dormant"]["error"] is None and controls["dormant"]["reads"] == 1
            and controls["demanded"]["error"].startswith("At byte 77:") and controls["demanded"]["sum"] is None
            and controls["first"]["error"].startswith("At byte 0:") and controls["first"]["decoded"] == 1,
            "Wrong behavior on malformed input")
    cases = require_rows(doc["cases"], ("rows",), [(n,) for n in demand.SIZES])
    samples = require_rows(doc["samples"], ("rows", "mode", "workers", "trial"),
                           product(demand.SIZES, ("take10", "full"), (1, 4), range(9)))
    for (n, mode, w, _), row in samples.items():
        case = cases[n,]
        require(case["full"]["consumed"] == case["size"] and case["full"]["decoded"] == n and
                case["take10"] == dict(decoded=11, consumed=77, sum=controls["dormant"]["sum"]) and
                row["runtime"] == period.RUNTIME and (mode == "full" or row["bytes"] == 16384),
                "Wrong stream demand or runtime")
        demand.validate(row, mode, w, case)
        process(row)
    return samples


def project(doc):
    model, warm, editor = doc["model"], doc["warm"], doc["editor"]
    expected = dict(files=50, lines=100000, entries=100, definitions=800, slots=74850, maximum=120, bytes=12706551)
    require(fields(model, *expected) == expected and fields(warm["cold"], *model) == model,
            "Wrong project size or identity")
    expected = dict(sharedBodies=799, refreshed=4, unrelatedRebinds=0, checkedAndGuidedPairs=800,
                    sharedRunnerCalls=256, failures=128, trials=100)
    require(fields(warm, *expected) == expected and editor["trials"] == 100, "Unmatched project work")
    for key in ("readMs", "throughModelMs", "serializeMs", "allocated", "processMs", "peakBytes", "cpuMs"):
        require_numbers([s[key] for s in doc["cold"]], 100)
    require(all(s["readMs"] <= s["throughModelMs"] and s["throughModelMs"] + s["serializeMs"] <= s["processMs"]
                for s in doc["cold"]), "Compiler clock boundaries")
    require(all(s["unrelatedRebinds"] == 0 and s["refreshed"] == 4 for s in warm["samples"]),
            "Unrelated entry rebinds")
    for key in ("ms", "allocated"):
        require_numbers([s[key] for s in warm["samples"]], 100)
    for key in ("validEditMs", "completionMs", "recoveryMs", "invalidEditMs"):
        require_numbers(editor[key], 100)
    process(warm)
    process(editor)


def check(run):
    result = dict(cpu=cpu(run["cpu"]), streams=streams(run), ninja=ninja(run["ninja"], False),
                  multi=ninja(run["multi"], True), scaling=scaling(run["scaling"]))
    if run.preview:
        require(run["domain"]["build"]["module"] == run["service"]["build"]["module"] and
                run["domain"]["build"]["sdk"] == run["service"]["build"]["sdk"] == run["editor"]["sdk"] ==
                run.score["host"]["sdk"] and run["demand"]["plans"] == run["jq"]["plans"],
                "Release scenarios do not share pinned deployments")
        domain(run["domain"])
        project(run["editor"])
        result.update(calendar=calendar(run["service"]), demand=stream_work(run["demand"]))
    return result
