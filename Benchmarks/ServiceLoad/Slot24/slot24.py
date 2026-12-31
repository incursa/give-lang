"""Offline verification and rendering for the offered-load Balance comparison."""
import gzip
import json
from pathlib import Path
import re
from statistics import median
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))
from evidence import digest, replay
from oracle import ARMS, CELLS, require

FILE = HERE / "load.jsonl.gz"
RAW = "ad4394c2695132bbd3d8ae06ce4f5e7e572b4a2f13f075eaec0f07baf8f3fffe"
PIN = "22bf312cf4d24331da09a69e6627b7c033878f900dab83bc607addb9adfd5a92"
INTEGRATED = "bfa4182641572bacaf9af96daa0ca5998be96d9e28b83eba92e3ad8d058baebb"


def label(mode, rt):
    return mode.title() + " " + rt.upper()


def span(t):
    return f'{t["median"]:.3f} [{t["lo"]:.3f}, {t["hi"]:.3f}]'


def alert(p):
    return bool(p["admission_late"] or p["release_late"] or p["window_misses"])


def check():
    data = replay(FILE, RAW, PIN)
    with gzip.open(FILE) as stream:
        header = json.loads(next(stream))
        first = last = json.loads(next(stream))
        for line in stream:
            last = json.loads(line)
    m = header["manifest"]
    a = m["artifacts"]
    require(a["reference"] == INTEGRATED and a["order"] == m["order"], "integrated identity")
    for name, sha in a["source"].items():
        require(Path(name).name == name and digest((HERE.parent / name).read_bytes()) == sha, name)
    for rt in ("jit", "aot"):
        c = m["checks"][rt]
        require(c["reference"] == INTEGRATED and c["executable"] == a["deployments"][rt]["ServiceLoad"]
                and c["controls"] == 120 and c["virtual"] and len(c["rows"]) == 6, "control identity")
        for key, row in c["rows"].items():
            held = key.startswith("held/")
            require(row["requests"] == row["asset"] == row["offset"] == 16384 and row["errors"] == 128
                    and row["peak"] == (8 if held else 1) and row["releases"] == (16384 if held else 0)
                    and row["queued"] == 48, "virtual check")
    idle = [float(re.search(r"([0-9.]+)% idle", block[when][-1])[1])
            for block in header["host"] for when in ("before", "after")]
    return data, idle, first["start"], last["end"]


def main():
    data, idle, start, finish = check()
    all_rows = data["processes"]
    groups = {(m, rt, arm): [p for p in all_rows if tuple(p["key"][1:]) == (m, rt, arm)]
              for m, rt in CELLS for arm in ARMS}
    require(all(len(g) == 12 for g in groups.values()), "pairs")
    require(sum(p["errors"] for p in all_rows) == 18432 and sum(p["n"] for p in all_rows) == 2359296,
            "work")
    matched = [x["metrics"] for x in data["contrasts"] if x["reference"] == "matched"]
    require(len(matched) == 4 and all(x["arrival_us.p95"]["hi"] < 1.20 for x in matched), "intervals")
    print("""# Slot 24 · Balance under fixed offered load

[Protocol](../Protocol.md) · [Raw archive](load.jsonl.gz) · [Independent oracle](../oracle.py)

**The median scheduled-arrival p95 fell within 1.20× isolated C# in all four comparisons.** The four exploratory intervals also stayed below 1.20. Four of the 48 individual block ratios exceeded that threshold. The same call mix and fault rate were enforced for every process.

**Queueing and tail variability limit that result.** Every Give process triggered at least one overload warning. So did 44 of 48 matched and 41 of 48 direct processes. With held providers on JIT, seven Give processes had a total of 28 replies after the window. Matched had none. All requests drained. Completed JIT p99 was 1.364× matched and held AOT p99 was 1.497× matched. Held JIT p99 ranged from 0.488× to 4.379×, changing direction by block parity. The result describes this one burst schedule. It offers no production latency guarantee.

**Resource use remained higher.** Held requests consumed about 36% more process CPU than matched on JIT and 23% more on AOT. They allocated about 41% and 40% more managed bytes respectively. Investigate the pending call and settlement path separately from the scheduling delays.

## Paired arrival-to-consumption latency

Each process scheduled 1,024 bursts of 16 requests, one burst per millisecond, with eight in-flight slots. Measure from the original scheduled arrival through actual consumption, including queue wait, late dispatch, continuation scheduling and error handling. Held Asset is released at least 200 µs after issue, with Offset completed and the service pending. This common delay and the local dispatcher's wakeup precision can dominate the tail.

Each entry is a median of 12 same-block Give/reference ratios. Brackets show positions 3 and 10. The paired median may differ from the ratio of the two absolute medians. Only matched C# is the declared 1.20 comparator. Direct omits isolation and some failure semantics. No 1.20 decision applies to p99 or direct.

| Case | Reference | p95 ratio | Range | Pairs >1.20 | p99 ratio | p99 range |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in data["contrasts"]:
        x = r["metrics"]
        t, u = x["arrival_us.p95"], x["arrival_us.p99"]
        print(f'| {label(r["mode"], r["deployment"])} | {r["reference"]} | {span(t)} | '
              f'{t["minimum"]:.3f}–{t["maximum"]:.3f} | {sum(a > 1.2 for a in t["raw"])}/12 | '
              f'{span(u)} | {u["minimum"]:.3f}–{u["maximum"]:.3f} |')
    print("""
## Absolute latency in µs

Medians of the 12 per-process nearest-rank quantiles, including all designated failures. Service starts at admission and includes any hold. Queue ends at admission. Quantiles of those components do not add. Release lateness starts at the provider's eligibility deadline.

| Case | Arm | Arrival p50 | p95 | p99 | Queue p95 | Service p95 | Service p99 | Success p95 | Error p95 | Release late p95 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for (mode, rt, arm), g in groups.items():
        metrics = ("arrival_us.p50", "arrival_us.p95", "arrival_us.p99", "queue_us.p95", "service_us.p95",
                   "service_us.p99", "success_us.p95", "failure_us.p95", "release_late_us.p95")
        values = []
        for metric in metrics:
            key, field = metric.split(".")
            values.append("—" if g[0][key] is None else f"{median(p[key][field] for p in g):.2f}")
        print(f'| {label(mode, rt)} | {arm} | ' + " | ".join(values) + " |")
    print("""
## Throughput, CPU and allocation

Offered rate 16,000 requests/s. Throughput uses all completions over the longer of the arrival window and actual drain. Success rate excludes the 128 scheduled failures per process. Values are process medians unless marked minimum. Process user and kernel time include the dispatcher. Managed bytes include work during settlement and exclude preallocated telemetry and result serialization. Peak memory was outside this study.

| Case | Arm | Within window/s | Achieved/s | Min achieved/s | Success/s | CPU µs/request | Managed B/request |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for (mode, rt, arm), g in groups.items():
        values = [median(p[k] for p in g) for k in ("window_rate", "achieved", "success_rate", "cpu_us", "allocated")]
        values.insert(2, min(p["achieved"] for p in g))
        print(f'| {label(mode, rt)} | {arm} | ' + " | ".join(f"{v:.3f}" for v in values) + " |")
    print("""
## Overload diagnostics

All 2,359,296 requests made exactly two provider attempts in order and produced the expected reply or original designated exception. A total of 18,432 faults gives the same 0.78125% rate in every arm. Across the entire study, 29,110 admissions and 1,015 releases were at least 1 ms late. There were 36 replies beyond the 1.024 s arrival window, including eight direct JIT replies. Every late reply was drained.

A warning is any late admission, late release or window miss. Counts below sum over 12 processes. Peaks and longest drain use maxima. Queued includes an arriving burst before its first admission. Execution time in the host, timer precision and contention all affect these warnings.

| Case | Arm | Warning blocks | Late admissions | Late releases | Window misses | Blocks with misses | Peak queued | Peak active | Longest drain µs |
| --- | --- | --- | ---: | ---: | ---: | --- | ---: | ---: | ---: |""")
    for (mode, rt, arm), g in groups.items():
        def selected(predicate):
            return ", ".join(str(p["key"][0]) for p in g if predicate(p)) or "—"
        counts = " | ".join(str(sum(p[k] for p in g)) for k in ("admission_late", "release_late", "window_misses"))
        print(f'| {label(mode, rt)} | {arm} | {selected(alert)} | {counts} | {selected(lambda p:p["window_misses"])} | '
              f'{max(p["queued"] for p in g)} | {max(p["peak"] for p in g)} | {max(p["drain_us"] for p in g):.2f} |')
    print("""
## Order and secondary contrasts

The p95 comparison with matched stayed below 1.20 for both arm-order groups in every cell. Below, each ratio is Give divided by the stated reference. First and last mean Give ran earlier or later than its reference. Inspect order changes and ranges before drawing conclusions. Throughput shown to six decimal places because the arrival cap limits it.

| Case | Ref | Metric | Ratio [interval] | Range | Odd / even | First / last |
| --- | --- | --- | ---: | ---: | ---: | ---: |""")
    for r in data["contrasts"]:
        for key, v in r["metrics"].items():
            if key in ("screen", "overload_blocks") or v is None:
                continue
            def fmt(x):
                return f"{x:.6f}" if key in ("achieved", "success_rate") else f"{x:.3f}"
            print(f'| {label(r["mode"],r["deployment"])} | {r["reference"]} | {key} | '
                  f'{fmt(v["median"])} [{fmt(v["lo"])}, {fmt(v["hi"])}] | {fmt(v["minimum"])}–{fmt(v["maximum"])} | '
                  f'{fmt(v["odd"])} / {fmt(v["even"])} | {fmt(v["first"])} / {fmt(v["last"])} |')
    print(f"""
## Scope and clean replay

From {start} to {finish}, 144 serial processes ran on Apple M4 Pro arm64, macOS 27.2.1, SDK 10.0.302 and self-contained .NET 10.0.16. One advertised processor, tiering disabled. UTC is for ordering. Latency uses the process clock. Second CPU snapshots around blocks ranged from {min(idle):.2f}% to {max(idle):.2f}% idle, median {median(idle):.2f}%. The first and second half medians were {median(idle[:12]):.2f}% and {median(idle[12:]):.2f}%. No host process was controlled and no sample was removed.

The scheduler uses actual issue and release times with local nanosleep pacing. Within a burst, arrivals share the same deadline and compete for capacity. Provider readiness, callback completion and OS wakeup can be correlated across bursts. Neither the nominal request count nor this single run proves independence or supports a general p95 or p99 guarantee. Interpret small changes cautiously.

Both deployments passed 120 controls and six virtual traces apiece before measurement. Integrated source manifest {INTEGRATED}. The same Flows and runtime inputs were linked for the new host. The raw archive preserves the preflight pins, process output, complete event rows and host samples. Run from the repository root using Python 3.10+ with the original ServiceLoad files present. No SDK, executable launches, builds or reservation are needed. The JSON output includes all process metrics, order groups and warning blocks.

~~~sh
dir=Benchmarks/ServiceLoad
python3 -B "$dir/Slot24/slot24.py" | cmp - "$dir/Slot24/Slot24.md"
python3 -B "$dir/evidence.py" "$dir/Slot24/load.jsonl.gz" {RAW} {PIN} > slot24.json
~~~""")


if __name__ == "__main__":
    main()
