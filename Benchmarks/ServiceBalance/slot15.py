"""Check the paired ValueTask evidence and render the comparison without launches."""
from statistics import median
import gzip
import json
import re

from campaign import BUILDS, HERE, PAIR, SEQ, require, run
from slot11 import interval, label, pct, ratio, values
from value_task import VT, replay

FILE = HERE / "slot15.json.gz"
SHA = "abf5e62748293e90a639d80e2ddd3cae08afc692fc74bc19f0b812687b5a3367"
PINS = "57801dee2be5d5be05f5b9af49e94115963e6b4945b21549aa22715b4c423541"


def main():
    rows = replay(FILE, SHA)
    raw = json.loads(gzip.decompress(FILE.read_bytes()))
    require(run.sha(run.encode({k: raw[k] for k in ("pins", "checks")}) + b"\n") == PINS, "manifest pin")
    idle = [float(re.search(r"([0-9.]+)% idle", sample[point][-1]).group(1))
            for sample in raw["cpu"] for point in ("before", "after")]
    require(all(row["builds"]["give"]["ratio"]["maximum"] < 1 and row["builds"]["give"]["ratio"]["flag"]
                for row in rows), "review direction")
    print("""# Slot 15 · Balance with private ValueTask results

[Protocol](ValueTask.md) · [Arms](Protocol.md) · [Historical pairFive](Slot11.md) · [Evidence](slot15.json.gz)

All 48 paired Give observations improved against seq. All four cells cleared the 5% threshold. Cached JIT is still 2.49× the time of matched C#. This candidate used only 72 managed bytes on cached reads but took 196 ns on JIT and 120 ns on Native AOT. In the separate Slot 11 capture pairFive used 432 bytes and took 91 ns and 99 ns. Held totals also changed from 1,544 to 1,496 bytes across captures, while median time was higher here. These are descriptive observations across slots. Neither experiment directly paired the two implementations.

## Paired results vs seq

Times are medians of 12 process medians of batch means in ns per request. Brackets show positions 3 and 10 in each sorted set of paired estimates. Each held request had both providers admitted and the first provider and export pending before release.

| Case | Mode | Give before → after | Paired change | Direct C# | Matched C# | Give / matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        matched = r["residuals"]["give-matched"]["candidate"]
        print(f'| {label(r)} | {values(r,"give")} | {interval(r["builds"]["give"]["ratio"])} | '
              f'{values(r,"direct")} | {values(r,"matched")} | {interval(matched["ratio"],ratio)} |')
    print("""
## Order and control drift

Matched cached controls rose 1.60% JIT and 2.00% AOT. Direct JIT and both held AOT controls changed direction between order groups. Neither C# control changed by 5% in any cell. All Give order groups agreed.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU ns before → after | CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        c = r["builds"]
        v = c["give"]["ratio"]
        print(f'| {label(r)} | {interval(c["direct"]["ratio"])} | {interval(c["matched"]["ratio"])} | '
              f'{pct(v["odd"])} / {pct(v["even"])} | {values(r,"give","cpu_ns")} | {interval(c["give"]["cpuRatio"])} |')
    print("""
## Managed bytes per request

All 12 blocks had identical paired Give byte changes per cell. Held remains about 464 B above matched and 1,184 B above direct. The process counters include the harness.

| Case | Mode | Give before → after | Change | Direct C# | Matched C# | Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for r in rows:
        v = r["builds"]["give"]["bytes"]
        require(v["minimum"] == v["maximum"], "review allocation variation")
        print(f'| {label(r)} | {values(r,"give","managed_bytes",4)} | {v["median"]:+.6f} | '
              f'{values(r,"direct","managed_bytes",4)} | {values(r,"matched","managed_bytes",4)} | '
              f'{r["residuals"]["give-matched"]["candidate"]["bytes"]["median"]:+.4f} |')
    print(f"""
## Conditions and replay

All 288 serial processes, 4,608 measured batches, first traversals, individual clock observations and block load snapshots were retained. The 480 controls and 24 complete traces matched Slot 11. Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor, tiering disabled. Second readings around the blocks ranged from {min(idle):.2f}% to {max(idle):.2f}% idle with a median of {median(idle):.2f}%. Individual timestamps remain quantized. Intervals are exploratory without adjustment for multiple comparisons.

Base b100aebbecf4087dd3efb3c330590678d808e6d5 plus seq {SEQ}. Candidate adds pairFive {PAIR} then pair-vt-prod {VT}. Manifest {PINS}. Raw archive {SHA}.

| Image | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |""")
    for build in BUILDS:
        files = raw["pins"]["builds"][build]["files"]
        print(f'| {build} | {files["jit/MatchedFlows.dll"]} | {files["jit/Monad.Runtime.dll"]} |')
    print(f"""
~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/slot15.py"
python3 -B "$dir/value_task.py" --replay "$dir/slot15.json.gz" --sha256 {SHA}
~~~""")


if __name__ == "__main__":
    main()
