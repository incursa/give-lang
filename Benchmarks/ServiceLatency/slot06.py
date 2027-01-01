"""Render the fixed decision comparison from the raw, exclusively captured launches."""
import gzip
import json
import re
from statistics import median

from decision import HERE, BUILDS, replay, require, run

BUNDLE = HERE / "slot06.json.gz"
SHA = "cd92217ee240482b6234c0a182a2c03559a10ece7f12b63b9fec2f63f74f3d9c"
PINS = "dfb1c658a6efc1fc46da536548d0fb2684a04a7365627199473bd1159a41b02d"


def pct(value):
    return f"{(value - 1) * 100:+.2f}%"


def bounds(change):
    return f'{pct(change["median"])} [{pct(change["lower"])}, {pct(change["upper"])}]'


def label(row):
    return row["mode"] + " | " + row["runtime"].upper()


def values(row, arm, metric="ns", digits=2):
    def point(build):
        obs = row["observations"][build + "-" + arm]
        return median(p[metric] for p in obs)
    return " → ".join(f"{point(build):.{digits}f}" for build in BUILDS)


def main():
    rows = replay(BUNDLE, SHA)
    raw = json.loads(gzip.decompress(BUNDLE.read_bytes()))
    require(run.sha(run.encode(raw["pins"]) + b"\n") == PINS, "manifest")
    idle = [float(re.search(r"([0-9.]+)% idle", group[s][-1]).group(1))
            for group in raw["cpu"] for s in ("before", "after")]
    print("""# Slot 06 · Smaller async boundaries for untraced calls

**The change saves about 40 managed bytes per held Quote request. Completed three-provider JIT got slower.** None of the six Give cells crossed the predeclared 5% median-change flag. The completed JIT interval reached +5.33%, so the experiment cannot exclude a material slowdown. Both launch orders show a slowdown, with a +3.70% paired CPU change. Treat the candidate as an allocation tradeoff. These results do not establish a general speedup.

[Decision protocol](Decision.md) · [Parent experiment](README.md) · [Full evidence](slot06.json.gz) · [Offline replay](slot06.py)

## Paired batch times

Each time in ns per request is the median across 12 fresh process medians of 16 batch means. The change compares within-block ratios, with sorted positions 3 and 10 in brackets. Medians of ratios need not equal ratios of medians. Skip denied after one call. Ready and held approved all three calls. A held lookup had to suspend the export and defer publication until release.

| Case | Mode | Give before → after | Paired change [interval] | C# before → after | Control change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["comparisons"]
        require(not c["give"]["flag"], "review 5% flag")
        print(f'| {label(row)} | {values(row, "give")} | {bounds(c["give"]["ns"])} | '
              f'{values(row, "cs")} | {bounds(c["cs"]["ns"])} |')
    print("""
Completed AOT showed a small improvement while its C# control moved in the opposite direction. Avoid attributing the entire ratio shift to the provider change. Both held intervals span no change. The opposite order directions on skip AOT and held JIT also suggest caution. No C# median drift reached 5%.

| Case | Mode | Give odd / even | C# odd / even | Give CPU change | C# CPU change | Give / C# before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["comparisons"]
        order = [" / ".join(pct(c[k]["ns"][i]) for i in ("odd", "even")) for k in run.ARMS]
        print(f'| {label(row)} | {order[0]} | {order[1]} | {pct(c["give"]["cpu_ns"]["median"])} | '
              f'{pct(c["cs"]["cpu_ns"]["median"])} | {c["baseline"]["ns"]["median"]:.3f} → '
              f'{c["candidate"]["ns"]["median"]:.3f} |')
    print("""
## Allocation, separate from timing

Process-wide managed bytes per request include the harness. Each row's paired change was identical in all 12 blocks at the recorded precision. The extra AOT fraction is 24 bytes across 131,072 requests in each measured process, also observed on the control. No overhead was subtracted. On the held path, the within-build Give excess over C# went from 216 to 176 bytes on both deployments. The completed paths have no comparable saving. No layout probe ran for this candidate, so these counters cannot establish an individual object's size.

| Case | Mode | Give B before → after | Give change | C# B before → after | C# change |
| --- | --- | ---: | ---: | ---: | ---: |""")
    for row in rows:
        c = row["comparisons"]
        for k in run.ARMS:
            require(c[k]["bytes"]["minimum"] == c[k]["bytes"]["maximum"], "allocation variation")
        print(f'| {label(row)} | {values(row, "give", "managed_bytes", 6)} | {c["give"]["bytes"]["median"]:+.6f} | '
              f'{values(row, "cs", "managed_bytes", 6)} | {c["cs"]["bytes"]["median"]:+.6f} |')
    print(f"""
## Controls and limits

All 56 full untimed controls passed. The two builds had identical generated Quoting.dll and MatchedFlows.dll, route inspections, C# references and inputs. SequenceChecks and QuoteChecks passed separately against the candidate DLLs, including binary-provider checks. The measured Quote calls were unary and untraced. No timing result applies to binary providers, active tracing or other service mixes.

All 288 fresh serial launches and 4,608 measured batches were retained. Second pre- and post-block host samples ranged from {min(idle):.2f}% to {max(idle):.2f}% idle, median {median(idle):.2f}%. The experiment used Apple M4 Pro arm64, SDK 10.0.302, .NET 10.0.16, a logical processor count of one and JIT tiering off. Individual timestamps remain quantized. The paired intervals are exploratory with no multiple-comparison adjustment and possible host dependence. No retries, pooling, tail claims or preference for a favorable order.

The prior candidate is exactly the Slot 04 after build. The new candidate changes the runtime SHA-256 from f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 to d3c8caf9094c982e79fdf6f113d24dcb15ab227b3a01634f324a93266d36e119. The [decision protocol](Decision.md) records the base and both ordered overlay pins. Manifest SHA-256 {PINS}. Archive SHA-256 {SHA}.

~~~sh
python3 -B Benchmarks/ServiceLatency/slot06.py
python3 -B Benchmarks/ServiceLatency/decision.py --replay Benchmarks/ServiceLatency/slot06.json.gz --sha256 {SHA}
~~~

The second command reports every change, individual paired ratios, first traversal, CPU, allocation and process observations. For independent preflight with the exact Slot 04 candidate directory, use decision.py --baseline "$SEQ_WORK" --candidate "$SPLIT_WORK" --common "$SEQ_PATCH" --edit "$SPLIT_PATCH" --pins "$NEW_PINS". Use the [parent build instructions](README.md) in an isolated copy of each overlay. Rebuilding on another machine can change artifact hashes. The frozen comparison intentionally refuses changes to the earlier baseline. Capturing requires a separate exclusive reservation and fresh destination.""")


if __name__ == "__main__":
    main()
