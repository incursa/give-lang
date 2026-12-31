"""Replay both Slot 23 bundles, then render the report. No launches or build."""
import gzip
import json
import re
from statistics import median

from integrate import replay
from protocol import HERE, require

PIN = "bfa4182641572bacaf9af96daa0ca5998be96d9e28b83eba92e3ad8d058baebb"
HASHES = dict(ordinary="c140cac6be89371280186f0cd851206046df67a268e42d7e9559bf002a99b712",
              closed="5f7e3cce63fec8b698c0941bbe883e48a64639a2b5c41e786a31cac8076630a7")


def pct(x):
    return f"{(x-1)*100:+.2f}%"


def interval(v):
    return f'{pct(v["median"])} [{pct(v["low"])}, {pct(v["high"])}]'


def label(r):
    return r["mode"].replace("-", " ").capitalize() + " " + r["runtime"].upper()


def compare(r, key):
    v = r["pairs"][key]
    t = v["ratio"]
    flag = ("slower" if t["median"] > 1 else "faster") if t["flag"] else "—"
    print(f'| {label(r)} | {key} | {interval(t)} | {sum(x < 1 for x in t["raw"])}/12 | '
          f'{pct(t["odd"])} / {pct(t["even"])} | {pct(v["byOrder"][0])} / {pct(v["byOrder"][1])} | '
          f'{interval(v["cpuRatio"]) if "cpuRatio" in v else "limited"} | {v["bytes"]["median"]:+.2f} | {flag} |')


def table():
    print("""
| Work | Pair | Paired time change | Faster | Odd / even | Left first / right first | Process CPU change | Δ B | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |""")


def main():
    results, snapshots = {}, {}
    for group, digest in HASHES.items():
        file = HERE / f"slot23-{group}.json.gz"
        results[group] = replay(file, digest, PIN, group)
        with gzip.open(file) as f:
            raw = json.load(f)
        idle = [float(re.search(r"([0-9.]+)% idle", b[p][-1])[1])
                for b in raw["cpu"] for p in ("before", "after")]
        snapshots[group] = (raw["rows"][0]["utc"], raw["rows"][-1]["utc"], idle)
        del raw
    ordinary = results["ordinary"]
    require(all(r["pairs"]["final-give/signed-give"]["ratio"]["median"] < 1 for r in ordinary), "primary")
    require(sum(r["pairs"]["final-give/signed-give"]["ratio"]["flag"] for r in ordinary) == 13, "flags")
    print("""# Slot 23 · Integrated service calls

[Protocol](Protocol.md) · [Ordinary evidence](slot23-ordinary.json.gz) · [Closed evidence](slot23-closed.json.gz)

**All 14 ordinary cases took less median time than signed b100aeb.** Thirteen cleared the 5% screen. The smallest improvement, 0.92%, was Directory with the first read held on JIT. Completed Directory improved 40.43% JIT and 22.97% Native AOT against signed. The discarded single-continuation implementation was outside this run.

**Held Directory on JIT regressed against seq.** Time rose 8.46% [7.70%, 9.46%] despite saving 72 B per request. The slowdown appeared with either build first. Held Quote on JIT also rose 0.86% [0.26%, 2.58%] against seq and saved 80 B. These are different revision comparisons. Neither is a repeatable above-10% regression finding.

**Held Balance remains the largest gap to matched C#.** The integrated implementation took 1.57× JIT and 2.22× Native AOT time and allocated about 1,432 B versus 1,032 B matched and 312 B direct. Investigate the suspension and join costs separately. No individual compiler step can be credited from this combined stack.

## Ordinary workloads

The signed build uses b100aeb. The seq comparison adds the initial sequence change only. Final means the unsigned stage27 integration used here. All three builds were freshly launched under one schedule. Direct C# has weaker failure and isolation behavior. Matched C# preserves the tested provider boundaries. Provider isolation here concerns CLR interoperation.

Values below are medians of 12 process medians of batch means in ns per request. The two C# columns refer to the final caller. Ratios are medians of within-block ratios, which can differ from ratios of medians.

| Work | Signed | Seq | Final | Matched | Direct | Final / matched | Final / direct | Final B / matched B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |""")
    for r in ordinary:
        names = ("signed-give", "seq-give", "final-give", "final-matched", "final-direct")
        times = " | ".join(f'{r["arms"][a]["ns"]["median"]:.2f}' for a in names)
        ratios = " | ".join(f'{r["pairs"]["final-give/"+a]["ratio"]["median"]:.3f}×' for a in names[3:])
        sizes = " / ".join(f'{r["arms"][a]["managed_bytes"]["median"]:.2f}' for a in names[2:4])
        print(f"| {label(r)} | {times} | {ratios} | {sizes} |")

    print("""
## Comparison with both references

Negative changes favor the numerator on time or bytes. Brackets give positions 3 and 10 among 12 sorted paired estimates. A flag requires at least a 5% median change with an interval excluding parity. First and second order groups here mean the left or right arm launched first in the block. Odd/even alone cannot tell which was first.""")
    table()
    for key in ("final-give/signed-give", "final-give/seq-give"):
        for r in ordinary:
            compare(r, key)

    print("""
## Closed arithmetic read

This schedule changes Rate to the pure expression 3 × account + 1. It holds authorization instead of Lookup and uses its own control processes. Compare bound and open in the same DLL. Both ready and held favor bound in every pair. Ready saves about 72 B and held saves about 80 B per request. AOT denial is close to parity and reverses by launch order. Held JIT still costs 15.13% more than isolated closed C# and 1.51% more than the dynamic seq service. No earlier timing is pooled here.""")
    table()
    for key in ("bound/open", "bound/seq", "bound/matched"):
        for r in results["closed"]:
            compare(r, key)

    print("""
## Controls, variation and limits

No ordinary C# control drift between builds crossed the screen. The largest absolute median change was +4.79% for direct cached Balance AOT, final vs signed. The detailed tables below retain adverse results, differences by order, ranges, all C# controls and the secondary contrasts. The closed C# controls compare different read boundaries. Direct is a lower-work reference throughout.

Apple M4 Pro arm64, macOS 27.2.1, SDK 10.0.302, self-contained .NET 10.0.16. One advertised processor, tiering off. Background desktop activity was reported. Second host readings at block boundaries show aggregate CPU availability and cannot identify interference with a specific row.

| Schedule | First / last process launch, UTC | Idle min / median / max | First / second half medians |
| --- | --- | ---: | ---: |""")
    for g, (first, last, idle) in snapshots.items():
        print(f"| {g} | {first} / {last} | {min(idle):.2f}% / {median(idle):.2f}% / {max(idle):.2f}% | "
              f"{median(idle[:12]):.2f}% / {median(idle[12:]):.2f}% |")
    print("""
Admission verified 2,736 controls and 162 exact 2,048-ID traversals. Each of 1,944 fresh processes checked the first traversal, four warmups, 16 measured batches of 8,192 requests and a separate duration probe. All 31,104 batches were retained. Batch time excludes process startup and first traversal. Managed bytes cover process allocations during the batch. Individual durations and empty clocks are quantized. UTC labels describe launch order only. No tail estimates, fixed-load claims or portfolio inference follow. Intervals are exploratory without multiplicity adjustment.

<details><summary>Absolute time, process CPU, managed bytes and first traversals for every arm</summary>

| Work | Arm | Median ns | Min–max ns | CPU ns | Managed B | First traversal ns/request |
| --- | --- | ---: | ---: | ---: | ---: | ---: |""")
    for group, cases in results.items():
        for r in cases:
            for a, v in r["arms"].items():
                t = v["ns"]
                print(f'| {group} {label(r)} | {a} | {t["median"]:.2f} | {t["minimum"]:.2f}–{t["maximum"]:.2f} | '
                      f'{v["cpu_ns"]["median"]:.2f} | {v["managed_bytes"]["median"]:.2f} | {v["first_ns"]["median"]:.2f} |')
    print("\n</details>")
    for group, cases in results.items():
        print(f"\n<details><summary>All {group} contrasts including control drift</summary>")
        table()
        for r in cases:
            for name in r["pairs"]:
                compare(r, name)
        print("\n</details>")
    print(f"""
## Verified inputs and replay

Unsigned stage27 patch 3787b7274c7ee8a4654014379bd312134cde1cb1fd20b3ba9f82e531386ee9ba, tree efd2d4c7bc074b4700d2cf93c9f60330e0572745. The accepted runtime SHA-256 was 7677e31f2b6b37cd587aae32662f6036e223e2ae1b7c5796b0abc8e09f462f61 across all final callers. The ordinary Quote, shared Directory and Balance, and separate bound Quote DLL hashes begin f4fce8bf, 490c5db9 and ed092034. Each archive embeds the same compiler, application, check, host and proof pins. The external sign-off recorded 80 service observations, 184 dual outcomes, 384 transfers, lifetime, context, trace selection and fallback. The evidence archive pins those reports by digest. Replay verifies its own admission records and does not repeat external checks.

Use the harness tree and pinned anchor archives with Python 3.10+ from the repository root. The following commands do not launch services. The JSON outputs contain every paired estimate, range and order group.

~~~sh
dir=Benchmarks/ServiceIntegrated
python3 -B "$dir/slot23.py" | cmp - "$dir/Slot23.md"
pin={PIN}""")
    for g, digest in HASHES.items():
        print(f'python3 -B "$dir/integrate.py" --group {g} --replay "$dir/slot23-{g}.json.gz" '
              f'--manifest-sha256 "$pin" --sha256 {digest} > slot23-{g}.json')
    print("~~~")


if __name__ == "__main__":
    main()
