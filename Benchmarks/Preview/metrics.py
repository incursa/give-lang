"""Translate audited observations into one card per workload, clock and worker limit."""
import math
from statistics import mean, median, stdev

import audit
from evidence import extra, require, require_numbers

MIB = 1 << 20
GIVE = ("jit", "aot", "wasm", "proof", "checked")
TITLES = dict(jit="CIL JIT", aot="Native AOT", wasm="Wasm", proof="Plan", checked="Checked",
              ref="Reference", csAot="C# AOT", cWasm="C Wasm", native="Native C")


def quantile(sorted_values, p):
    require(len(sorted_values) >= (1000 if p == 99 else 100), "Insufficient observations for tail")
    return sorted_values[math.ceil(p * len(sorted_values) / 100) - 1]


def summary(series, stat="median", signed=False):
    """Round only at display time. Each capture keeps its own dispersion flags."""
    require_numbers([abs(v) for v in series] if signed else series, len(series), zero=True)
    values = sorted(series)
    n = len(values)
    mid = median(values)
    cv = stdev(values) / abs(mean(values)) if n > 1 and mean(values) else 0
    result = dict(n=n, lo=values[0], hi=values[-1], median=mid, cv=cv,
                  noisy=cv > .1 or values[-1] - values[0] > .25 * abs(mid))
    for p in (95, 99):
        if n >= (100 if p == 95 else 1000):
            result["p" + str(p)] = quantile(values, p)
    result["value"] = result[stat]
    if n <= 100:
        result["samples"] = series
    return result


class Table:
    def __init__(self):
        self.rows = {}

    def add(self, view, family, case, workers, metric, unit, data, source, note, *,
            ref=None, controls=None, stat="median", direction="less", target=None, label=None):
        key = (view, family, case, workers, metric)
        require(key not in self.rows and data, f"Missing or duplicate metric {key}")
        values = {k: summary(s, stat, metric == "Serial fraction") for k, s in data.items()}
        require(values.keys() <= TITLES.keys(), "Unrecognized measurement")
        references = dict(controls or {})
        if ref:
            references["ref"] = ref
        require(values.keys() - set(GIVE) == references.keys(), "Missing reference label")
        for k, settings in (target or {}).items():
            require(k in values and settings[0] in values, "Target without both deployments")
        self.rows[key] = dict(view=view, family=family, case=case, workers=workers, metric=metric, unit=unit,
                              source=source, note=note, references=references, stat=stat, direction=direction,
                              target=target or {}, label=label or {}, values=values)


def original(table, run):
    def group(f, case, w, family, title, engines, ref, note, region=None, source="ScoreCapture", target=None):
        info = run.primary.get((f, case, w, engines["ref"]))
        if info:
            work = info["work"]
            info = {key: run.primary[f, case, w, name] for key, name in engines.items()}
            require(all(r["work"] == work for r in info.values()), "Mismatched primary work")
            data = {key: r["process_ms"]["samples"] for key, r in info.items()}
            if region:
                table.add("Regions", family, title, w, region, "ms",
                          {key: r["roi_ms"]["samples"] for key, r in info.items()}, source, note, ref=ref)
        else:
            row = run.more[f, case]
            data = {key: row[name] for key, name in engines.items()}
        table.add("Process", family, title, w, "Launch to exit", "ms", data, source, note, ref=ref)
        for field, view, label, unit, scale in (
            ("cpuMs", "CPU", "Process CPU", "ms", 1), ("peakBytes", "Memory", "Peak RSS", "MiB", MIB)):
            samples = {key: [v[field] / scale for v in run.resources[f, case, w, name]["samples"]]
                       for key, name in engines.items()}
            table.add(view, family, title, w, label, unit, samples, "resources",
                      note + " Separate process replay with child resource accounting.", ref=ref,
                      target=target if field == "peakBytes" else None)

    for case in ("mixed", "simdev"):
        for w in (1, 8):
            for name in ("cooperative", "window"):
                engines = dict(ref="native", jit="cil-" + name, aot="aot-" + name)
                chunks = run.primary["parsec", case, w, "native"]["work"]["chunks"]
                note = (f"{chunks:,} chunks, identical cuts, decisions and compressed archive. "
                        "Preload through output close. Managed setup and first use count. " +
                        ("Eight native pipeline threads plus coordinator vs eight managed workers."
                         if w == 8 else "One worker per deployment. Host supplies Rabin, SHA-1 and zlib."))
                group("parsec", case, w, "PARSEC", case + " · " + name, engines, "Native C", note, "Encoder")
            group("parsec", case, w, "PARSEC", case + " · shared scheduler", dict(ref="cs-cooperative", jit="cil-cooperative"),
                  "C# JIT", "Same providers and cooperative runtime. Only the entry and tag rule differ. "
                  "First use and runtime initialization count, so this isolates a deployment cost.",
                  "Encoder", target={"jit": ["ref", "RSS", 1.25]})
    for case in ("N12", "N10"):
        for w in (1, 2):
            for mode in (("serial", "omp") if w == 1 else ("omp",)):
                name = "BOTS " + ("serial" if mode == "serial" else "OpenMP")
                group("queens", case, w, "N-Queens", case + " · " + name, dict(ref="bots-" + mode, jit="jit", aot="aot"),
                      name, "Verified solution count. BOTS partitions before testing. Give counts rejected candidates "
                      "and schedules valid depth-three prefixes. Serial BOTS has no cutoff.", "Search")
    group("frames", "gray8", 1, "FFmpeg", "64 gray8 frames", dict(ref="ffmpeg", jit="jit", aot="aot"),
          "FFmpeg", "Identical 42 frame index and percentage pairs on raw 160 × 90 input. "
          "Different demux, traversal and metadata costs. No video decoding.")
    for mode in ("full", "take10"):
        group("jq", mode, 1, "jq", mode + " · generated", dict(ref="jq", jit="jit", aot="aot"),
              "jq", "262,144 dense records. This harness reads the entire input file before the generated reduction. "
              "The bounded stream appears under Demand. jq parses JSON.")
    for (f, c), row in sorted(run.more.items()):
        family, label, cases = extra.LABELS[f]
        source = {"ripgrep": "Ripgrep", "DuckDB": "Rollup"}.get(family, "ScoreMore")
        group(f, c, 1, family, label + " · " + cases[c], dict(ref="ref", jit="jit", aot="aot"),
              row["reference"], row["note"], source=source)
        if family == "ripgrep":
            direct = run["Ripgrep"]["provenance"]["direct_control_ms"][c]
            for v in direct.values():
                require_numbers(v, 9)
            table.add("Process", family, "Direct host · " + cases[c], 1, "Launch to exit", "ms",
                      dict(ref=direct["jit-direct"], csAot=direct["aot-direct"], jit=row["jit"], aot=row["aot"]),
                      source, "One C# branch or a generated call over the same 32 KiB file provider. "
                      "Both include application startup and the host's counters.", ref="C# JIT", controls={"csAot": "C# AOT"})


def cpu(table, samples):
    def series(engine, variant, workers, field):
        values = []
        for i in range(5):
            group = samples[engine, variant, workers, i]
            values.extend(group["ms"] if field == "ms" else [s[field] for s in group["raw"]["samples"]])
        return values

    for mode, workers in (("serial", 1), ("auto", 1), ("auto", 2)):
        control = "parallel" if workers == 2 else "direct"
        for field, view, metric, unit in (("ms", "Steady", "Pair", "ms"), ("cpuMs", "CPU", "Pair CPU", "ms"),
                                          ("allocatedBytes", "Allocation", "Pair allocation", "B")):
            values = dict(ref=series("csharp", control, workers, field), jit=series("cil", mode, workers, field))
            table.add(view, "CPU pair", mode, workers, metric, unit, values, "cpu",
                      "8 million xorshift updates per lane in the same host loop. Give joins the two results. "
                      "Two logical processors visible, tiering disabled. Five shuffled batches of eleven.",
                      ref="C# " + control, target={"jit": ["ref", "JIT", 1.10]} if field == "ms" else None)
    for engine, mode, w in audit.CPU:
        if engine == "rust" or mode == "fused":
            label = "Rust" if engine == "rust" else "C#"
            table.add("Controls", "CPU pair", label + " · " + mode, w, "Pair", "ms",
                      {"ref": series(engine, mode, w, "ms")}, "cpu",
                      "Standalone control. Fusion shares loop bookkeeping. Rayon work placement and dispatch differ.",
                      ref=label)


def stages(table, inputs):
    jq, stages = inputs
    for (n, rate, mode), row in jq.items():
        title = f"{n:,} · {rate}% · {mode}"
        note = (f'{row["logical"]["rows_needed"]:,} demanded of {n:,} lines, sum {row["logical"]["sum"]:,}. '
                "One worker. Timing cannot infer physical bytes read.")
        for field, view, label in (("wall_ns", "Process", "Launch to exit"), ("cpu_ns", "CPU", "Process CPU")):
            values = {k: [s[field] / 1e6 for s in row["samples"] if s["arm"] == arm and not s["warmup"]]
                      for k, arm in (("ref", "jq"), ("proof", "give"))}
            table.add(view, "jq plan", title, 1, label, "ms", values, "jq",
                      note + " jq parses its query at startup. Give loads an interpreted plan.", ref="jq")
        for field, view, label, unit in (("wallNs", "Steady", "Stage", "ns"),
                                         ("allocatedBytes", "Allocation", "Thread allocation", "B")):
            values = {k: [s[field] for batch in stages for s in batch[n, rate, mode]["samples"]
                          if s["engine"] == arm] for k, arm in (("proof", "interpreter"), ("jit", "cil"))}
            table.add(view, "Integer stage", title, 1, label, unit, values, "stage1 + stage2",
                      note + " Stable input in memory. Six alternating pairs in each of two processes, four warm-ups. "
                      "Tiny cases approach timer resolution. Neither arm is an external reference.")


def incremental(table, rows, multi):
    name = "multi" if multi else "ninja"
    family = "Ninja pair" if multi else "Ninja"
    for w in (1, 2):
        for i, sample in enumerate(rows[w, 0]["steps"]):
            case = sample["name" if multi else "scenario"]
            started = sample["starts"] if multi else sample["actions"]["start"]
            table.add("Controls", family, case, w, "Launch to exit", "ms",
                      dict(ref=[rows[w, t]["steps"][i]["wall_ns"] / 1e6 for t in range(9)]), name,
                      f'{len(started)} started, {len(sample["skipped"])} skipped, {len(sample["blocked"])} blocked. '
                      + ("Ninja may expose part of a pair before failure. The in-memory Give group commits atomically."
                         if multi else "Give replays these actions in memory. File and subprocess costs differ."),
                      ref="Ninja")


def scaling(table, samples):
    engines = {"ref": "bots-omp", "jit": "jit", "aot": "aot"}
    for w in (1, 4, 8):
        def columns(calculate):
            return {key: [calculate(samples[engine, w, t]) for t in range(9)] for key, engine in engines.items()}

        def add(metric, unit, values, note, direction="less"):
            table.add("Scaling", "N-Queens", "N12", w, metric, unit, values, "scaling",
                      "14,200 solutions. Depth-three frontier with a different BOTS task cut. " + note,
                      ref="BOTS OpenMP", direction=direction)
        add("Search", "ms", columns(lambda r: r["regionMs"]), "Same work within each engine.")
        add("Process", "ms", columns(lambda r: r["processMs"]), "Launch through exit.")
        add("Process CPU", "ms", columns(lambda r: r["cpuMs"]), "All threads of one process.")
        add("Peak RSS", "MiB", columns(lambda r: r["peakBytes"] / MIB), "Per child.")
        add("Effective cores", "cores", columns(lambda r: r["cpuMs"] / r["processMs"]),
            "CPU time divided by process wall.", "none")
        add("Utilization", "%", columns(lambda r: 100 * r["cpuMs"] / r["processMs"] / w),
            "Effective cores divided by the worker limit. Includes runtime and driver threads.", "none")
        speed = {key: [median(samples[engine, 1, t]["regionMs"] for t in range(9)) /
                       median(samples[engine, w, t]["regionMs"] for t in range(9))] for key, engine in engines.items()}
        add("Speedup", "×", speed, "One-worker median divided by this median, separately for each engine.", "none")
        if w != 1:
            fraction = {k: [100 * (1 / v[0] - 1 / w) / (1 - 1 / w)] for k, v in speed.items()}
            add("Serial fraction", "%", fraction, "Estimated from speedup. Includes hardware and scheduler effects.", "none")


PERIOD = {"jit": "jit", "aot": "aot", "wasm": "wasm", "checked": "checked",
          "cs-jit": "ref", "cs-aot": "csAot", "c-wasm": "cWasm"}
PERIOD_REFS = {"csAot": "C# AOT", "cWasm": "C Wasm"}


def domain(table, doc):
    for case, row in doc["compute"].items():
        samples = row["engines"]
        series = {dest: [r["ns"] / arm["queries"] for r in arm["samples"]]
                  for name, dest in (PERIOD | dict(proof="proof")).items() for arm in [samples[name]]}
        note = (f'2,048 preloaded queries with {row["failures"]} contract failures. '
                "Owned inputs for both interpreters. Same array ABI for CIL and C#. Same Node and one call per "
                "query for both Wasm modules, 32 argument bytes and 12 result bytes. No linear memory copy.")
        table.add("Steady", "Period", case, 1, "Intersection", "ns/query", series, "domain", note,
                  ref="C# JIT", controls=PERIOD_REFS,
                  target={"jit": ["ref", "JIT", 1.10], "aot": ["csAot", "AOT", 1.10], "wasm": ["cWasm", "Wasm", 1.20]})
        native = samples["native"]
        table.add("Steady", "Period", case + " · native", 1, "Intersection", "ns/query",
                  {"ref": [v["ns"] / native["queries"] for v in native["samples"]], "aot": series["aot"]},
                  "domain", "Optimized C versus Native AOT with the same preloaded data, iterations, status and "
                  "checksum. Native arguments and the managed array ABI differ.", ref="Native C",
                  target={"aot": ["ref", "Native", 1.25]})
        allocations = {dest: [r["allocation"] / samples[name]["queries"] for r in samples[name]["samples"]]
                       for name, dest in (PERIOD | dict(proof="proof")).items() if "wasm" not in name}
        table.add("Allocation", "Period", case, 1, "Thread allocation", "B/query", allocations, "domain",
                  "Current-thread managed allocation during the loop. Zero bytes precludes a ratio.",
                  ref="C# JIT", controls={"csAot": "C# AOT"})
    for group in ("startup", "batch"):
        title = "One CSV row" if group == "startup" else "2,048 CSV rows"
        note = ("Warm filesystem, shuffled fresh processes, verified CSV status and result. The Node host, .NET runtime "
                "and AOT launches differ. C# and C Wasm use the matching host.")
        for view, label, unit, field, factor, stat in (
                ("Startup", "First result p95", "ms", "firstMs", 1, "p95"),
                ("Startup", "First result", "ms", "firstMs", 1, "median"),
                ("Process", "Launch to exit", "ms", "processMs", 1, "median"),
                ("CPU", "Process CPU", "ms", "cpuMs", 1, "median"),
                ("Memory", "Peak RSS", "MiB", "peakBytes", MIB, "median")):
            if group == "batch" and view == "Startup":
                continue
            series = {dest: [s[field] / factor for s in doc[group]["engines"][name]] for name, dest in PERIOD.items()}
            targets = {k: [ref, "RSS", 1.25] for k, ref in (("jit", "ref"), ("aot", "csAot"), ("wasm", "cWasm"))}
            table.add(view, "Period", title, 1, label, unit, series, "domain", note, stat=stat, ref="C# JIT",
                      controls=PERIOD_REFS, target=targets if view == "Memory" else None)
    table.add("Storage", "Period", "Published files", 1, "Installed", "KiB",
              {dest: [doc["installedBytes"][name] / 1024] for name, dest in PERIOD.items()}, "domain",
              "Self-contained .NET deployments. Wasm file, API and launcher exclude the separately installed Node runtime.",
              ref="C# JIT", controls=PERIOD_REFS)


def calendar(table, doc, rows):
    engines = {"ref": "control", "checked": "checked", "proof": "proof"}
    for phase in ("paced", "bulk"):
        group = doc[phase]
        n = group["requests"]
        trials = 3 if phase == "paced" else 9
        title = "1,000/s" if phase == "paced" else "Saturated"
        counts = group["counts"]
        note = (f'{n:,} requests per run, {counts["Publish"]:,} ordered receipts, {counts["Cancelled"]:,} cancellations, '
                f'{counts["Contract"]:,} contract failures and zero optional reads. One shared calendar. '
                "CPU and RSS include launch, 1,024 warm requests and shutdown.")
        for w in (1, 4, 8):
            def columns(fn):
                return {key: [fn(rows[phase][engine, w, t]) for t in range(trials)] for key, engine in engines.items()}

            def add(metric, unit, data, stat="median", direction="less", detail="", target=None):
                table.add("Service", "Calendar", title, w, metric, unit, data, "service", note + detail,
                          ref="C# host", stat=stat, direction=direction, target=target)

            add("Throughput", "req/s", columns(lambda r: n * 1000 / r["ms"]), direction="more",
                detail=" Measured requests only. Paced throughput is constrained by the sender.")
            add("Process CPU", "ms", columns(lambda r: r["cpuMs"]))
            add("Process", "ms", columns(lambda r: r["processMs"]))
            add("Peak RSS", "MiB", columns(lambda r: r["peakBytes"] / MIB),
                target={"proof": ["ref", "RSS", 1.25]} if phase == "bulk" else None)
            if phase != "paced":
                continue
            def times(fn):
                return {key: [fn(ns, lag) / 1000 for record in values
                              for ns, lag in zip(record["latencyNs"], record["scheduleLagNs"], strict=True)]
                        for key, values in columns(lambda r: r).items()}
            for stat in ("p95", "p99"):
                add("Latency " + stat, "µs", times(lambda ns, lag: ns), stat,
                    detail=" From scheduled send to complete response, including client delay. Three processes.",
                    target={"proof": ["ref", "Service", 1.20]} if stat == "p95" else None)
                add("Send to reply " + stat, "µs", times(lambda ns, lag: ns - lag), stat,
                    detail=" From actual send to receipt. Includes backpressure and pipes.")
                add("Sender delay " + stat, "µs", times(lambda ns, lag: lag), stat, direction="none",
                    detail=" Client scheduling lag before write. Not a server clock.")
    for name in audit.service.CASES:
        for key, unit, metric in (("ns", "ns/request", "Direct call"), ("bytes", "B/request", "Allocation")):
            data = {dest: [r[key] / r["count"] for i in range(9) for r in [rows["direct"][engine, name, i]]]
                    for dest, engine in engines.items()}
            table.add("Attribution", "Calendar", name, 1, metric, unit, data, "service",
                      "Private arguments and publication domain in one occupied worker. Excludes framing, queues and "
                      "the response pipe. Managed allocation covers this thread.", ref="C# host")


def demand(table, data):
    for n in audit.demand.SIZES:
        for mode in ("full", "take10"):
            for w in (1, 4):
                for field, label, unit, factor in (
                        ("decoded", "Decoder calls", "rows", 1), ("consumed", "Logical prefix", "B", 1),
                        ("bytes", "Stream read", "B", 1), ("maxOutstanding", "Peak awaiting decode", "B", 1),
                        ("allocated", "Total allocation", "MiB", MIB), ("peakBytes", "Peak RSS", "MiB", MIB),
                        ("cpuMs", "Process CPU", "ms", 1)):
                    observations = [data[n, mode, w, t][field] / factor for t in range(9)]
                    table.add("Demand", "Line stream", f"{n:,} · {mode}", w, label, unit, {"proof": observations},
                              "demand", "Instrumented interpreter. The stream reports bytes returned to the host, "
                              "excluding OS cache fills. One 16 KiB prefix read or bounded full waves. A malformed "
                              "record at byte 77 fails only when demanded.", direction="none")


def project(table, doc):
    results = [("Cold", "Read through verification", [s["throughModelMs"] for s in doc["cold"]]),
               ("Cold", "Serialization", [s["serializeMs"] for s in doc["cold"]]),
               ("Incremental", "Private edit", [s["ms"] for s in doc["warm"]["samples"]])]
    for key, title in (("validEditMs", "Valid edit"), ("invalidEditMs", "Diagnostics"),
                       ("recoveryMs", "Repair"), ("completionMs", "Completion")):
        results.append(("Language server", title, doc["editor"][key]))
    for name, title, observations in results:
        table.add("Editor", "Tariffs", name, None, title + " p95", "ms", {"proof": observations}, "editor",
                  "100,000 lines, 50 files, 800 shared bodies, 100 entries. No unrelated rebind. Cold uses fresh "
                  "processes and excludes serialization. Incremental and language server trials use retained processes. "
                  "No native link required.", stat="p95", direction="none", label={"proof": "Compiler / LSP"})


def collect(run):
    checks = audit.check(run)
    table = Table()
    original(table, run)
    cpu(table, checks["cpu"])
    stages(table, checks["streams"])
    for name in ("ninja", "multi"):
        incremental(table, checks[name], name == "multi")
    scaling(table, checks["scaling"])
    if run.preview:
        domain(table, run["domain"])
        calendar(table, run["service"], checks["calendar"])
        demand(table, checks["demand"])
        project(table, run["editor"])
    return table.rows
