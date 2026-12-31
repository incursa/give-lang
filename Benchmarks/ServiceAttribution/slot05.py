"""Render Slot05.md from the frozen dry checks and all four paired service cases."""
import gzip
import json
import re
from statistics import median

from collect import HERE, replay, require, run
from contrast import ARMS, PAIRS, ORDERS

BUNDLE = HERE / "slot05.json.gz"
SHA = "f8bff0ef90f6fea06e4b3ea76680541208b6cca8973b7ecec8c11c6c9320e7d6"
PINS = "9c00394e0db4b4be05d988dc0fb199c350a3fc7e6e1cf7eba31738ea855048b8"


def interval(v, digits=2):
    return f'{v["median"]:.{digits}f} [{v["low"]:.{digits}f}, {v["high"]:.{digits}f}]'


def short(row):
    return ("One" if row["mode"] == "quote-skip" else "Three") + " | " + row["runtime"].upper()


def main():
    result = replay(BUNDLE, SHA)
    raw = json.loads(gzip.decompress(BUNDLE.read_bytes()))
    frozen = {k: raw[k] for k in ("pins", "traces", "controls")}
    require(run.sha(run.encode(frozen) + b"\n") == PINS, "preflight pin")
    idle = [float(re.search(r"([0-9.]+)% idle", group[side][-1]).group(1))
            for group in raw["cpu"] for side in ("before", "after")]
    rows = result["cells"]
    print("""# Slot 05 · Comparing Quote with isolated C# providers

Adding the per-provider async boundary and callback checks to C# accounted for most of the measured gap to direct C#. Against this closer control, Give took another 13.59 ns for one provider and 14.41 ns for three on JIT. Native AOT differences were 5.15 and 3.88 ns. These are paired differences. The controls vary in more than one respect, so no specific instruction or individual safety check can be assigned the gap.

[Design](Protocol.md) · [Implementation and checks](README.md) · [Raw launches and checks](slot05.json.gz) · [Replay](slot05.py)

## Completed provider times

Direct calls the original C# reference. Matched uses ordinary sequential C# and a separate compiler-generated async boundary for each provider, along with trace, cancellation and invalid-task checks. Give is the emitted Quote using the sequence runtime. Each uses the same caller and providers. One means deny after authorization. Three means authorize, look up and publish. No timing includes a pending provider or active tracing.

The three arm columns report medians of 12 process medians in ns per request with observed ranges. The CPU column gives process CPU ns per request in direct, matched, Give order. All three arms had equal median process-wide allocation to the displayed precision within a cell.

| Providers | Mode | Direct [range] | Matched [range] | Give [range] | CPU ns | Managed B per request |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        arms = [r["arms"][arm] for arm in ARMS]
        times = " | ".join(f'{t["median"]:.2f} [{t["minimum"]:.2f}, {t["maximum"]:.2f}]'
                          for t in (a["ns"] for a in arms))
        cpu = " / ".join(f'{a["cpu_ns"]["median"]:.2f}' for a in arms)
        alloc, = {round(a["managed_bytes"]["median"], 3) for a in arms}
        print(f"| {short(r)} | {times} | {cpu} | {alloc:.3f} |")
    print("""
## Within-block differences

Each cell gives the median and sorted positions 3 and 10 of 12 within-block comparisons. Differences are ns per request. The ratios divide the first arm by the second within block. Medians of differences need not add exactly.

| Providers | Mode | Matched − direct | Give − matched | Give − direct |
| --- | --- | ---: | ---: | ---: |""")
    for r in rows:
        print(f"| {short(r)} | " + " | ".join(interval(r["contrasts"][a + "-" + b]["ns"]) for a, b in PAIRS) + " |")
    print("""
| Providers | Mode | Matched / direct | Give / matched | Give / direct |
| --- | --- | ---: | ---: | ---: |""")
    for r in rows:
        print(f"| {short(r)} | " + " | ".join(interval(r["contrasts"][a + "-" + b]["ratio"], 3)
                                                for a, b in PAIRS) + " |")
    print("""
## Two extra admissions

Subtract the one-provider time from the three-provider time within block and divide by two. Each row shows ns per additional admission. These include provider calls, arithmetic, changed branch and result handling and extra managed allocation. The Give-minus-matched JIT interval spans zero. The AOT residual is slightly smaller with three providers. This comparison does not show a growing residual per extra callback.

| Arm or difference | JIT | AOT |
| --- | ---: | ---: |""")
    for k in (*ARMS, *(a + "-" + b for a, b in PAIRS)):
        print("| " + k.replace("-", " − ") + " | " +
              " | ".join(interval(result["marginal"][rt][k]) for rt in run.RUNTIMES) + " |")
    order = " | ".join("".join(a[0].upper() for a in arms) for arms in ORDERS[:6])
    print(f"""
## Order sensitivity

Give minus matched, ns per request. Each launch order appeared twice. D, M and G mean direct, matched and Give. A two-block median per order is descriptive. All six orders gave positive median differences in each cell.

| Providers | Mode | {order} |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        v = r["contrasts"]["give-matched"]["ns"]["orderMedians"]
        require(min(v) > 0, "review order sensitivity")
        print(f"| {short(r)} | " + " | ".join(f"{d:.2f}" for d in v) + " |")
    print(f"""
## Scope and replay

The host was an Apple M4 Pro, arm64, macOS 27.2.1, .NET 10.0.16 and SDK 10.0.302. The runs used one logical processor and disabled JIT tiering. Second CPU snapshots before and after each block showed {min(idle):.2f}–{max(idle):.2f}% idle, median {median(idle):.2f}%. All 144 serial fresh launches and 2,304 measured batches are present. This is an exploratory service study with shared host noise, possible dependence across blocks and no adjustment for multiple intervals. Request-level clocks are quantized. All raw individual observations are retained and no individual latency ratios are reported.

The 174 adversarial checks and 12 full traces passed before timing. Direct C# permits synchronous provider context changes to reach the next provider and lacks runtime trace and foreign-cancellation handling. Both matched C# and Give passed the isolation checks at each tested frontier. Equivalent results here do not prove general interchangeability. No code changes are proposed by this experiment.

The implementation was the b100aeb archive with only seq.patch 4386eb4c. The [protocol](Protocol.md) pins both libraries. Preflight SHA-256 {PINS}. Archive SHA-256 {SHA}.

~~~sh
python3 -B Benchmarks/ServiceAttribution/slot05.py
python3 -B Benchmarks/ServiceAttribution/collect.py --replay Benchmarks/ServiceAttribution/slot05.json.gz --sha256 {SHA}
~~~

The second command includes every block difference, ratio, order group, CPU and allocation contrast, and the process observations behind each estimate.""")


if __name__ == "__main__":
    main()
