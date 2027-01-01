"""Verify and render the three-build Balance capture offline."""
import gzip
import json
import re
from statistics import median

from join import ARMS, BUILDS, COMPARISONS, HERE, PAIRS, replay, require, run

SHA = "b6eb19fde5deeff958009a9b1ecdc1c7893bfea517529b7470939847c098cc60"
MANIFEST = "b65efb167cc84ea441d0e0d7208c655948408ac1e43dcc363225a64bee45204c"
LABEL = dict(baseline="seq", descriptor="desc18", candidate="join22")


def pct(x):
    return f"{100 * (x - 1):+.2f}%"


def interval(x):
    return f'{pct(x["median"])} [{pct(x["low"])}, {pct(x["high"])}]'


def label(row):
    return row["mode"].split("-")[1].title() + " " + row["runtime"].upper()


def main():
    path = HERE / "slot22.json.gz"
    rows = replay(path, SHA)
    archive = json.loads(gzip.decompress(path.read_bytes()))
    require(run.sha(run.encode({k: archive[k] for k in ("pins", "checks")}) + b"\n") == MANIFEST, "pins")
    idle = [float(re.search(r"([0-9.]+)% idle", group[point][-1]).group(1))
            for group in archive["cpu"] for point in ("before", "after")]
    for row in rows:
        v = row["builds"]["candidate/descriptor/give"]
        require(v["bytes"]["raw"] == [-32 if row["mode"] == "balance-held" else 0] * 12, "allocation")
        require(all(x < 1 for x in row["builds"]["candidate/baseline/give"]["ratio"]["raw"]), "primary")
    print("""# Slot 22 · Two independent Balance reads

[Protocol](Protocol.md) · [Inspection](retained.txt) · [Controls](../ServiceBalance/README.md) · [Raw evidence](slot22.json.gz)

**The revised join saved 32 managed bytes per held request in all 24 same-slot pairs with desc18.** Allocation fell from about 1,464 to 1,432 B on both deployments. Completed calls skip Join and remained at 432 B. The measured allocation change is net of all state and task costs.

**No incremental time change passed the 5% screen.** Held JIT changed −0.30% and held Native AOT +1.13%, both with intervals spanning parity. Held AOT reversed between odd and even blocks. Both actual build-first groups were slower on AOT. Cached JIT flipped with order. Cached AOT was 1.35% slower with an interval above parity even though that case skips Join. The controls also moved, so these observations cannot assign the small differences to the changed call.

**Against seq the complete candidate was faster in all 48 pairs.** Cached time fell 65.96% on JIT and 61.39% on AOT. Held time fell 18.37% and 16.99% respectively. Those differences include pairFive and desc18. The held service still took 1.535× and 2.237× the isolated C# time and allocated 400 B more than matched and 1,120 B more than direct.

## Paired comparisons across builds

Each row compares the left build with the right within 12 blocks. Negative values favor the left. Time uses paired ratios of process medians of batch means. Brackets give positions 3 and 10 sorted. The odd and even groups differ from actual build order on the secondary contrasts. Left first and right first each contain six pairs. Flags require an absolute median change of at least 5% with the interval excluding parity. Only the Give rows comparing either optimized build with seq met this screen. The largest absolute C# change was +4.57% for cached direct AOT on desc18 vs seq.

| Work | Builds | Arm | Time change | Odd / even | Left first / right first | CPU change | Δ B | Faster pairs | Flag |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |""")
    for left, right in COMPARISONS:
        for arm in ("give", "matched", "direct"):
            for row in rows:
                v = row["builds"][f"{left}/{right}/{arm}"]
                t = v["ratio"]
                groups = [median(x for x, who in zip(t["raw"], v["first"], strict=True) if who == build)
                          for build in (left, right)]
                flag = ("faster" if t["median"] < 1 else "slower") if t["flag"] else "—"
                print(f'| {label(row)} | {LABEL[left]} / {LABEL[right]} | {arm} | {interval(t)} | '
                      f'{pct(t["odd"])} / {pct(t["even"])} | {pct(groups[0])} / {pct(groups[1])} | '
                      f'{interval(v["cpuRatio"])} | {v["bytes"]["median"]:+.2f} | '
                      f'{sum(x < 1 for x in t["raw"])}/12 | {flag} |')
    print("""
## Absolute work and same-build controls

Values are medians per request in direct C#, matched C#, Give order. CPU is process CPU. Ratios use paired blocks. Direct C# lacks matched isolation and full error handling. Individual timestamp readings stay separate because the clock is quantized.

| Work | Build | Time ns | CPU ns | Managed B | Matched / direct | Give / matched | Give / direct |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for row in rows:
        for build in BUILDS:
            values = [" / ".join(f'{row["arms"][build+"-"+a][key]["median"]:.2f}' for a in ARMS)
                      for key in ("ns", "cpu_ns", "managed_bytes")]
            ratios = [f'{row["residuals"][a+"-"+b][build]["ratio"]["median"]:.3f}×' for a, b in PAIRS]
            print(f'| {label(row)} | {LABEL[build]} | ' + ' | '.join(values + ratios) + ' |')
    print(f"""
## Capture and scope

All 720 controls, 36 ordered traversals and 432 fresh launches passed. The 6,912 measured batches covered 56,623,104 requests. With Asset held, the caller observed both providers admitted, Offset settled and the exported result pending before one release. Cached reads completed without suspension. Both cases used 2,048 distinct accounts per traversal. No claim about parallel CPU work, a forced thread switch or network waits follows.

Apple M4 Pro, SDK 10.0.302, .NET 10.0.16 arm64, one logical processor and tiering disabled. Finder and mediaanalysisd were reported near one core each before launch. Aggregate second readings at block boundaries ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with median {median(idle):.2f}%. No filtering or retries. Snapshots cannot identify process-level interference. Intervals are exploratory without multiplicity adjustment. No historical measurements were pooled.

Manifest SHA-256 {MANIFEST}. Bundle SHA-256 {SHA}. Offline replay returns all observations, ranges, within-build differences, first traversals and order groups.

~~~sh
dir=Benchmarks/ServiceJoin
python3 -B "$dir/slot22.py"
python3 -B "$dir/join.py" --replay "$dir/slot22.json.gz" --sha256 {SHA}
~~~""")


if __name__ == "__main__":
    main()
