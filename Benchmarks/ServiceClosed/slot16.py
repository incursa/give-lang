"""Check the complete Slot 16 archive and render the predeclared contrasts offline."""
import gzip
import json
import re
from statistics import median

from campaign import HERE, replay, require, run
from closed import ARMS, PAIRS

SHA = "7b11d56dfcc5ff501236761dafe45dcf4b163d71fbd5d5263ed6b895c632290e"
MANIFEST = "541da3d4a303c91c2d218d8308175e6d6934c50812f2932e38ba674acc20ad5d"


def pct(v):
    return f"{(v - 1) * 100:+.2f}%"


def interval(v):
    return f'{pct(v["median"])} [{pct(v["low"])}, {pct(v["high"])}]'


def label(row):
    return row["mode"].title() + " | " + row["runtime"].upper()


def main():
    path = HERE / "slot16.json.gz"
    rows = replay(path, SHA)
    archive = json.loads(gzip.decompress(path.read_bytes()))
    require(run.sha(run.encode({k: archive[k] for k in ("pins", "checks")}) + b"\n") == MANIFEST, "pins")
    idle = [float(re.search(r"([0-9.]+)% idle", group[point][-1]).group(1))
            for group in archive["cpu"] for point in ("before", "after")]
    print("""# Slot 16 · Quote with a closed arithmetic read

[Protocol](Protocol.md) · [Methods and controls](README.md) · [Archive](slot16.json.gz)

**The bound export helped ready requests and hurt denied requests on both targets.** Holding authorization gave a smaller split result. JIT was 1.65% slower, below the screening threshold, while Native AOT was 6.63% faster. Bound still took more time than closed matched C# in all six cells.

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

Open was faster than seq in every cell. In particular, comparing bound with seq alone would obscure the small adverse held JIT result against open. The held allocation difference also depends on this choice, with approximately 592 B for seq, 520 B for open and 440 B for bound. These estimates include ABI and task differences. They do not assign costs to individual checks.

The two closed C# arms have two dynamic providers. Matched preserves isolation and observer fallback. Direct omits those protections. Dynamic C# has three isolated callbacks. Odd and even time contrasts agreed on direction throughout.

| Case | Target | Contrast | Time change | Odd / even | 5% flag |
| --- | --- | --- | ---: | ---: | --- |""")
    for row in rows:
        for name in PAIRS[1:]:
            t = row["pairs"][name]["ratio"]
            flag = ("slower" if t["median"] > 1 else "faster") if t["flag"] else "—"
            print(f'| {label(row)} | {name} | {interval(t)} | {pct(t["odd"])} / {pct(t["even"])} | {flag} |')
    print(f"""
## Scope and replay

All 486 controls, 36 traversals and 432 serial launches passed. The 6,912 measured batches include 56,623,104 requests. Each traversal verifies the observable work and result digest. The oracle counts 2,048 potential Rate evaluations when granted and none on denial. Only the extra untimed open probes count actual delegate invocations.

Apple M4 Pro, .NET 10.0.16, SDK 10.0.302, one logical processor and tiering disabled. Second CPU readings around the blocks ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with median {median(idle):.2f}%. No filtering or retries. Intervals are exploratory without correction for multiple comparisons. Empty clocks and individual durations are quantized. No tail or customer workload inference.

Manifest SHA-256 {MANIFEST}. Bundle SHA-256 {SHA}. Replay retains all per-block estimates, ranges, order groups, first traversals, CPU and allocation contrasts.

~~~sh
dir=Benchmarks/ServiceClosed
python3 -B "$dir/slot16.py"
python3 -B "$dir/campaign.py" --replay "$dir/slot16.json.gz" --sha256 {SHA}
~~~""")


if __name__ == "__main__":
    main()
