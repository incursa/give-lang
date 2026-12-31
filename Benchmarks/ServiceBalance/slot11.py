"""Verify Slot 11 and regenerate the report. No build or timing."""
import gzip
import json
import re
from statistics import median

from campaign import ARMS, BUILDS, HERE, PAIR, PLAN, SEQ, replay, require, run

FILE = HERE / "slot11.json.gz"
SHA = "77d81dd8a4ba2fcf1cf6230af2d01d54d4bf09e8261172b2a2eb97038b8602d5"
PINS = "63663707f225c8624d4b0332b2f114a36b356c592e641c312864b89ecf256dbb"


def label(row):
    return row["mode"].split("-")[1].title() + " | " + row["runtime"].upper()


def pct(r):
    return f"{(r - 1) * 100:+.2f}%"


def interval(x, fmt=pct):
    return f'{fmt(x["median"])} [{fmt(x["low"])}, {fmt(x["high"])}]'


def ratio(x):
    return f"{x:.3f}"


def values(row, arm, metric="ns", digits=2):
    return " → ".join(f'{row["arms"][b + "-" + arm][metric]["median"]:.{digits}f}' for b in BUILDS)


def main():
    rows = replay(FILE, SHA)
    raw = json.loads(gzip.decompress(FILE.read_bytes()))
    require(run.sha(run.encode({k: raw[k] for k in ("pins", "checks")}) + b"\n") == PINS, "manifest pin")
    idle = [float(re.search(r"([0-9.]+)% idle", sample[point][-1]).group(1))
            for sample in raw["cpu"] for point in ("before", "after")]
    require(all(row["builds"]["give"]["ratio"]["maximum"] < 1 and row["builds"]["give"]["ratio"]["flag"]
                for row in rows), "review direction")
    print("""# Slot 11 · Balance with independent reads

**The pairFive candidate reduced cached time by 61–64% and held time by 17–18%.** Every Give process pair moved in the same direction, in both launch orders. All four cells met the 5% screening criterion. The large remaining cost is the held join. Give allocated 512 more bytes per suspended request than the five-scope C# implementation and took 1.55× its JIT time and 2.22× its Native AOT time.

[Predeclared protocol](Protocol.md) · [What the controls cover](README.md) · [Raw observations](slot11.json.gz) · [Offline replay](slot11.py)

## Paired service time

The providers received the same account. Cached means both tasks were complete. Held means the caller observed the first read and the export pending, with the second read already admitted and completed, before releasing the first exactly once. The control gate also exercised two pending providers in either release order. This establishes concurrent admission. The workload has one top-level request in flight with local providers.

Times are ns per request, the median of 12 fresh process medians of batch means. The changes are medians of 12 within-block ratios. Brackets give sorted positions 3 and 10. The paired changes can differ from ratios of displayed medians. Direct C# uses the original MatchedMore method. Matched C# uses five asynchronous scopes and the tested CLR callback protections. Neither arm calls the generated service.

| Providers | Mode | Give before → after | Give change [interval] | Direct C# | Matched C# |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["builds"]["give"]
        print(f'| {label(row)} | {values(row,"give")} | {interval(c["ratio"])} | '
              f'{values(row,"direct")} | {values(row,"matched")} |')
    print("""
## Control drift, order and CPU

Both cached AOT controls moved upward, by 2.38% direct and 2.62% matched. Direct held AOT also rose 1.58%. No C# median changed by 5%. Some control changes reverse direction with order. The original general frame and candidate differed in compiler and runtime code. These comparisons do not isolate the cost of any single operation.

| Providers | Mode | Direct change | Matched change | Give odd / even | Give CPU ns before → after | CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["builds"]
        t = c["give"]["ratio"]
        print(f'| {label(row)} | {interval(c["direct"]["ratio"])} | {interval(c["matched"]["ratio"])} | '
              f'{pct(t["odd"])} / {pct(t["even"])} | {values(row,"give","cpu_ns")} | {interval(c["give"]["cpuRatio"])} |')
    print("""
Within the candidate, direct C# remains a lower-work reference. It has no per-provider isolation or trace handling and skips the second provider after a synchronous first throw. Matched C# keeps the five application-specific async scopes and the tested error and context behavior. It uses a fixed addition and an ordinary conditional join. Give also supports general slot failure handling. The remaining time differences include all of these implementation choices.

| Providers | Mode | Give / direct [interval] | Give / matched [interval] | Give − matched ns before → after | Give range after, ns |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        d, m = (row["residuals"]["give-" + name] for name in ("direct", "matched"))
        ns = row["arms"]["candidate-give"]["ns"]
        print(f'| {label(row)} | {interval(d["candidate"]["ratio"], ratio)} | '
              f'{interval(m["candidate"]["ratio"], ratio)} | {m["baseline"]["ns"]["median"]:.2f} → '
              f'{m["candidate"]["ns"]["median"]:.2f} | {ns["minimum"]:.2f}–{ns["maximum"]:.2f} |')
    print("""
## Managed allocation

Process-wide managed bytes per request include all measured work and small harness fractions. Changes are paired candidate minus baseline. All 12 blocks had identical Give byte differences per cell. No background subtraction, object layout probe or instrumentation was added to the timed path.

| Providers | Mode | Give before → after | Paired change | Direct C# | Matched C# | Candidate Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for row in rows:
        b = row["builds"]["give"]["bytes"]
        require(b["minimum"] == b["maximum"], "review allocation variation")
        print(f'| {label(row)} | {values(row,"give","managed_bytes",4)} | {b["median"]:+.6f} | '
              f'{values(row,"direct","managed_bytes",4)} | {values(row,"matched","managed_bytes",4)} | '
              f'{row["residuals"]["give-matched"]["candidate"]["bytes"]["median"]:+.4f} |')
    print(f"""
The candidate's approximate totals were 432 bytes cached and 1,544 bytes held. Those are about 360 and 1,232 bytes above direct C# respectively. Matched C# allocated the same as Give in the cached cases. The 512-byte held excess warrants separate investigation. These counters alone cannot identify the allocated types.

## Route, conditions and replay

The same verified plan {PLAN} ran before and after. The baseline selected async-frame for independent-admissions. The candidate selected async-independent for independent-int-pair. Both inspections show two callback sites and one join. The reported object-array, slot-array and lazy-cell counts changed from 3, 5 and 4 to zero. Those structural counts are distinct from measured bytes.

The host was an Apple M4 Pro arm64 with .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. The coordinator reported Finder and mediaanalysisd using roughly one core each at grant. They were left running. Second host snapshots before and after each block ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with a median of {median(idle):.2f}%. These results are exploratory. Shared background activity, order and dependence across neighboring processes may affect intervals. No correction for multiple comparisons or extrapolation to tail latency or parallel CPU scaling.

All 480 adversarial checks and 24 complete traces passed. There were 288 fresh serial launches, 4,608 measured batches and 37,748,736 measured requests. The same lock covered the host snapshots and all launches. No retries or omitted launches. The raw archive retains the separate first traversal, every batch, CPU and allocation counters, and individual durations with empty timestamp pairs. Individual durations are quantized. No individual latency ratios are inferred.

The signed archive is b100aebbecf4087dd3efb3c330590678d808e6d5. Both builds include seq.patch {SEQ}. The candidate adds pairFive.patch {PAIR}. Both are unsigned overlays. Manifest SHA-256 {PINS}. Bundle SHA-256 {SHA}.

| Build | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |""")
    for build in BUILDS:
        files = raw["pins"]["builds"][build]["files"]
        print(f'| {build} | {files["jit/MatchedFlows.dll"]} | {files["jit/Monad.Runtime.dll"]} |')
    print(f"""
~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/slot11.py"
python3 -B "$dir/campaign.py" --replay "$dir/slot11.json.gz" --sha256 {SHA}
~~~

The second command exposes all paired ratios, individual block estimates, order groups, CPU observations, allocation deltas and controls.""")


if __name__ == "__main__":
    main()
