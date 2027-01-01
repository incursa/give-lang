"""Check the complete Slot 21 archive and render the predeclared contrasts offline."""
import gzip
import json
import re
from statistics import median

from core import HERE, replay, require, run
from closed import ARMS, PAIRS

SHA = "1bd91749538f04699cc9b1d58fd83b8d05ccc1f7c86ab4f7fc333e7ea8300b2d"
MANIFEST = "65087ccbe6d371c11f4e8082e3c752820460009eacc96167768c953a6111d422"


def pct(v):
    return f"{(v - 1) * 100:+.2f}%"


def interval(v):
    return f'{pct(v["median"])} [{pct(v["low"])}, {pct(v["high"])}]'


def label(row):
    return row["mode"].title() + " | " + row["runtime"].upper()


def main():
    path = HERE / "slot21.json.gz"
    rows = replay(path, SHA)
    archive = json.loads(gzip.decompress(path.read_bytes()))
    require(run.sha(run.encode({k: archive[k] for k in ("pins", "checks")}) + b"\n") == MANIFEST, "pins")
    idle = [float(re.search(r"([0-9.]+)% idle", group[point][-1]).group(1))
            for group in archive["cpu"] for point in ("before", "after")]
    print("""# Slot 21 · Integrated Quote with a closed arithmetic read

[Protocol](Protocol.md) · [Methods and controls](../ServiceClosed/README.md) · [Retained CIL](retained.txt) · [Archive](slot21.json.gz)

**Closing Rate reduced time on all 24 completed pairs.** The median change was −22.65% on JIT and −19.01% on Native AOT. Holding authorization reduced that advantage to 3.35% and 8.50% respectively. Denial favored bound on JIT. On AOT, denial split six pairs each way and the order groups disagreed.

## Primary comparison

Both exports reside in the same DLL. The open arm passes the same pure Rate as a delegate returning a completed task. The bound entry takes only authorization and publication providers. Denied requests execute neither Rate nor publication. Held waits for authorization, unlike earlier Quote runs that held Lookup. Do not pool the two experiments.

Each estimate pairs the two process medians of batch means in each of 12 blocks. Brackets show positions 3 and 10 of the sorted paired estimates. Negative means less time or allocation for bound.

| Case | Target | Bound vs open | Odd / even | CPU change | Managed B delta | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |""")
    for row in rows:
        v = row["pairs"]["bound/open"]
        t = v["ratio"]
        flag = ("slower" if t["median"] > 1 else "faster") if t["flag"] else "—"
        print(f'| {label(row)} | {interval(t)} | {pct(t["odd"])} / {pct(t["even"])} | '
              f'{interval(v["cpuRatio"])} | {v["bytes"]["median"]:+.3f} | {flag} |')
    for metric, title in (("ns", "Batch time in ns per request"), ("managed_bytes", "Managed bytes per request"),
                          ("cpu_ns", "Process CPU ns per request")):
        print(f'\n## {title}\n\n| Case | Target | ' + " | ".join(ARMS) + ' |')
        print("| --- | --- |" + " ---: |"*len(ARMS))
        for row in rows:
            print(f'| {label(row)} | ' + ' | '.join(f'{row["arms"][a][metric]["median"]:.2f}' for a in ARMS) + ' |')
    print("""
## Additional paired time contrasts

**Held JIT remains the weak case.** The open arm was slower than seq in every block, by 6.13% at the median. Binding improved on open in every block but still took 1.57% more time than seq at the median, below the 5% screen. Bound took 14.52% more time than isolated closed C# on JIT. Held AOT took 4.39% more than isolated C# with an interval spanning zero. For both targets held allocation was about 592 B for seq, 512 B open, 432 B bound, 448 B isolated closed C# and 296 B direct C#. In ready both closed paths saved about 72 B against their dynamic counterparts.

C# matched preserves isolation and observer fallback. Dynamic C# has three isolated callbacks. Direct C# omits provider isolation and was faster than bound in every pair. The open and bound Give contrast includes different signatures, task creation and call paths. It cannot isolate the effect of a particular compiler change. Only the counters, artifacts and oracle from the earlier schedule serve as controls. No earlier timings enter this analysis.

| Case | Target | Contrast | Time change | Odd / even | 5% flag |
| --- | --- | --- | ---: | ---: | --- |""")
    for row in rows:
        for name in PAIRS[1:]:
            t = row["pairs"][name]["ratio"]
            flag = ("slower" if t["median"] > 1 else "faster") if t["flag"] else "—"
            print(f'| {label(row)} | {name} | {interval(t)} | {pct(t["odd"])} / {pct(t["even"])} | {flag} |')
    print("""
## Host variation

Finder and a brief period of mediaanalysisd activity were reported before launch. Snapshots record aggregate host CPU only. No row can be attributed to either process. The second reading immediately before block 2 was the least idle. For descriptive drift checks only, compare the median of blocks 7–12 against 1–6 per arm. The widest spread was in the direct ready C# control. Treat small differences cautiously, especially the denied AOT reversal. This additional check leaves every predeclared flag unchanged.

| Case | Target | Arm | Second half vs first | Min to max ns | Max / min |
| --- | --- | --- | ---: | ---: | ---: |""")
    for row in rows:
        for name in ARMS:
            v = row["arms"][name]["ns"]["raw"]
            drift = median(v[6:]) / median(v[:6])
            print(f'| {label(row)} | {name} | {pct(drift)} | {min(v):.2f} to {max(v):.2f} | {max(v)/min(v):.3f} |')
    print(f"""
## Scope and replay

All 486 controls, 36 traversals and 432 serial launches passed. The 6,912 measured batches include 56,623,104 requests. Each traversal verifies the observable work and result digest. The oracle counts 2,048 potential Rate evaluations when granted and none on denial. Only the extra untimed open probes count actual delegate invocations.

Apple M4 Pro, .NET 10.0.16, SDK 10.0.302, one logical processor and tiering disabled. Second CPU readings around the blocks ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with median {median(idle):.2f}%. No filtering or retries. Intervals are exploratory without correction for multiple comparisons. Empty clocks and individual durations are quantized. No tail or customer workload inference.

Manifest SHA-256 {MANIFEST}. Bundle SHA-256 {SHA}. Replay retains all per-block estimates, ranges, order groups, first traversals, CPU and allocation contrasts.

~~~sh
dir=Benchmarks/ServiceCore
python3 -B "$dir/slot21.py"
python3 -B "$dir/core.py" --replay "$dir/slot21.json.gz" --sha256 {SHA}
~~~""")


if __name__ == "__main__":
    main()
