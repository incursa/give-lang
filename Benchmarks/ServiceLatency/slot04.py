"""Generate Slot04.md from the independently checked compressed launches. No service execution."""
from collections import Counter
import gzip
import json
import re
from statistics import median

from lab import HERE, replay, run, require

BUNDLE = HERE / "slot04.json.gz"
SHA = "51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e"
PINS = "e12d4e11388ed475572dbacaa8e2ee8673ba06ae049916fac64ddbae1ff445b7"
SEQ = "4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3"


def pct(ratio):
    return f"{(ratio - 1) * 100:+.2f}%"


def main():
    cells = replay(BUNDLE, SHA)
    bundle = json.loads(gzip.decompress(BUNDLE.read_bytes()))
    pins = bundle["pins"]
    require(run.sha(run.encode(pins) + b"\n") == PINS, "wrong build pins")
    require(pins["builds"]["baseline"]["overlays"] == [] and
            pins["builds"]["candidate"]["overlays"] == [SEQ], "wrong paired builds")
    count = len(bundle["rows"])
    idle = [float(re.search(r"([0-9.]+)% idle", group[side][-1]).group(1))
            for group in bundle["cpu"] for side in ("before", "after")]
    empty = Counter(int(t) for r in bundle["rows"] for t in r["output"].splitlines()[-2].split(","))
    require(all(not arm["cpu_limited"] and arm["empty_ns"][1] == 0
                for cell in cells for arm in cell["arms"].values()), "review clock limits")
    print(f"""# Slot 04 · Sequential and independent reads

The sequence change cut median paired batch time on all ten sequential cells. Completed calls fell 11.9–27.4% and held calls fell 6.5–8.8%. The four independent Balance cells used the frame route. All four intervals included no change, with candidate point estimates from −0.17% to +1.34%. Every C# control interval included no change. No cell showed a resolved slowdown. Small changes remain possible.

[Protocol and boundaries](README.md) · [Launch archive](slot04.json.gz) · [Offline replay](slot04.py)

## Batch time

Give and C# columns show ns per request, the median across 12 fresh processes of each process's median batch mean. The changes are medians of within-block ratios, so they can differ from ratios of the displayed times. Brackets give sorted paired ratios 3 and 10 expressed as changes. The final column pairs candidate Give with candidate C#.

| Case | Mode | Give before → after | Give change [interval] | C# before → after | C# change | Give / C# |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for cell in cells:
        arms, ratios = cell["arms"], cell["ratios"]
        g = ratios["give-candidate-over-baseline"]["ns"]
        c = ratios["cs-candidate-over-baseline"]["ns"]
        require(c["lower"] <= 1 <= c["upper"], "review control")
        require((g["lower"] <= 1 <= g["upper"]) if cell["mode"].startswith("balance")
                else g["upper"] < 1, "review changes")
        print(f'| {cell["mode"]} | {cell["runtime"].upper()} | '
              f'{arms["baseline-give"]["ns"][1]:.2f} → {arms["candidate-give"]["ns"][1]:.2f} | '
              f'{pct(g["median"])} [{pct(g["lower"])}, {pct(g["upper"])}] | '
              f'{arms["baseline-cs"]["ns"][1]:.2f} → {arms["candidate-cs"]["ns"][1]:.2f} | '
              f'{pct(c["median"])} | {ratios["candidate-give-over-cs"]["ns"]["median"]:.2f}× |')
    print("""
## Suspension and allocation

Quote skip suppressed all downstream work. Quote held checked the pending lookup before publication. Directory held admitted only the first read. Balance held admitted both independent reads and completed the second before release. The driver checked a pending export and a pending provider, released it once and consumed the result before the next request. These are genuine suspensions with inline release, without a required thread switch. Balance measures independent admissions, with no claim of parallel CPU speedup.

Process-wide managed bytes per request stayed effectively constant across revisions. Small fractions include harness and runtime allocations. On the candidate, held Quote allocated about 216 bytes more than C# and held Directory about 208 more. Balance allocated roughly 1,400–2,184 extra bytes even with the same providers. Its remaining 6.37–9.52× time gap warrants a separate investigation of independent admissions. The data cannot isolate the cost of an individual allocation or dispatch.

The next table shows candidate medians, with both builds' allocation for comparison. CPU change uses the 12 paired Give CPU ratios. Throughput is millions of completed requests per second in this serial loop. The last two columns show how the paired time estimate changes with block order.

| Case | Mode | Give B before → after | C# B before → after | CPU ns Give / C# | Give CPU change | M/s Give / C# | Give time change odd / even |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for cell in cells:
        a, ratios = cell["arms"], cell["ratios"]["give-candidate-over-baseline"]
        g, c = a["candidate-give"], a["candidate-cs"]
        print(f'| {cell["mode"]} | {cell["runtime"].upper()} | '
              f'{a["baseline-give"]["managed_bytes"][1]:.2f} → {g["managed_bytes"][1]:.2f} | '
              f'{a["baseline-cs"]["managed_bytes"][1]:.2f} → {c["managed_bytes"][1]:.2f} | '
              f'{g["cpu_ns"][1]:.2f} / {c["cpu_ns"][1]:.2f} | {pct(ratios["cpu_ns"]["median"])} | '
              f'{g["throughput"][1]/1e6:.2f} / {c["throughput"][1]/1e6:.2f} | '
              f'{pct(ratios["ns"]["odd"])} / {pct(ratios["ns"]["even"])} |')
    print(f"""
## Clocks and replay

There were {count} fresh launches, {count*16:,} measured batches and {count*16*8192:,} measured requests, with no discarded launches. The second CPU snapshots before and after each block ranged from {min(idle):.2f}% to {max(idle):.2f}% idle, median {median(idle):.2f}%. All CPU totals cleared the 100-microsecond reporting threshold. The paired intervals are exploratory per cell, without adjustment for multiple comparisons. Shared host activity and adjacent blocks can introduce dependence.

**Short individual timings are resolution-limited.** Of {sum(empty.values()):,} empty timestamp pairs, {empty[0]:,} returned zero and {empty[41]+empty[42]:,} returned 41 or 42 ns. The median empty pair was zero in every arm summary. This makes the planned ten-times-median check insensitive. A zero reading does not imply zero work. Retain the complete observations and use batch time for comparisons. No subtraction, request-level speedup ratios or tail estimates.

The following is an additional diagnostic after reviewing the timestamps. The original clock flag is unchanged. Flag any arm whose median empty pair is zero and whose median individual request duration falls below ten observed 42 ns steps. This deliberately conservative flag has no effect on inclusion or on the primary statistic. Values are medians of process medians in ns. An asterisk marks coarse resolution. In particular, the reported zero for C# denial in both deployments is a quantized reading.

| Case | Mode | Previous Give | Candidate Give | Previous C# | Candidate C# |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for cell in cells:
        readings = []
        for arm in ("baseline-give", "candidate-give", "baseline-cs", "candidate-cs"):
            obs = cell["arms"][arm]
            latency = obs["latency_ns"][1]
            coarse = obs["empty_ns"][1] == 0 and latency < 10 * 42
            readings.append(f"{latency:g}" + ("&#42;" if coarse else ""))
        print(f'| {cell["mode"]} | {cell["runtime"].upper()} | ' + " | ".join(readings) + " |")
    print(f"""
Both builds used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. The baseline archive is b100aebbecf4087dd3efb3c330590678d808e6d5. The second adds only the unsigned overlay {SEQ}. The build manifest SHA-256 is {PINS}. The original compressed archive SHA-256 is {SHA}.

~~~sh
python3 -B Benchmarks/ServiceLatency/slot04.py
python3 -B Benchmarks/ServiceLatency/lab.py --replay Benchmarks/ServiceLatency/slot04.json.gz --sha256 {SHA}
~~~

The second command includes raw paired ratios, process ranges, order groups, first traversals, CPU seconds per wall second, closed-loop request medians and empty timestamp observations. All per-request samples, raw CPU and batch counters are in the compressed launch archive.""")


if __name__ == "__main__":
    main()
