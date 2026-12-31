"""Read-only audit and report for the sealed Slot 25 observations."""
from collections import Counter
from fractions import Fraction
import gzip
from itertools import product
import json
from math import isclose
import os
import re
from statistics import median

from series import HERE, digest, encode, guard, replay, require, sha

ARCHIVE = "573f783bf3a5116c7567e50c6228974f53924d24d8b61e0f24e04d13864022ec"
PIN = "6e27503651661abb75dbe5f16e9a6c3d64f3df505db61ddec485970818eb6d04"
SUMMARY = "aee46870b0fe12d46a7229fb1b8554890f473595c349ede2981f9a362a5d422a"
MODES = ["asset-held", "asset-held-fresh", "offset-held", "both-held", "cached", "fresh"]
CELLS = [m + "/" + rt for rt in ("jit", "aot") for m in MODES]
ARMS = ["give", "matched", "direct"]
BUILDS = ["stage27", "join03"]


def audit(raw, report):
    # Recompute from integer batch counters, independent of the original observer.
    keys = [tuple(r["key"]) for r in raw["rows"]]
    require(Counter(keys) == Counter(product(range(1, 13), MODES, ["jit", "aot"], BUILDS, ARMS)), "coverage")
    for i in range(0, 864, 144):
        require([k[1:] for k in keys[i:i+72]] == [k[1:] for k in reversed(keys[i+72:i+144])], "order")
    for row, (block, mode, rt, build, arm) in zip(raw["rows"], keys, strict=True):
        data = row["output"].splitlines()
        require(data[2].startswith("1000000000|1000000|"), "clock units")
        ticks, user, system, allocated = zip(*(map(int, s.split("|")) for s in data[3:19]))
        cpu = (sum(user) + sum(system)) * 1000
        n = 16 * 8192
        computed = dict(ns=Fraction(sum(sorted(ticks)[7:9]), 16384),
                        managed_bytes=Fraction(sum(allocated), n), cpu_ns=Fraction(cpu, n),
                        throughput=Fraction(n * 10**9, sum(ticks)), user_system_s_per_s=Fraction(cpu, sum(ticks)),
                        first_ns=Fraction(int(data[2].split("|")[-1]), 2048))
        for label, line in zip(("elapsed", "empty", "pending"), data[19:22], strict=True):
            if line != "none":
                computed[label + "_ns"] = median(map(int, line.split(",")))
        rec = report[mode + "/" + rt]["absolute"][build + "/" + arm]
        for field, value in computed.items():
            require(isclose(float(value), rec[field]["raw"][block-1], rel_tol=1e-12), (field, block))
        require(computed["empty_ns"] == 0 and block in rec["elapsed_limited"], "elapsed resolution")
        if "held" in mode:
            require(block in rec["pending_limited"], "pending resolution")

    for cell in CELLS:
        summary = report[cell]
        def compare(record, lhs, rhs):
            x, y = [summary["absolute"][name] for name in (lhs, rhs)]
            for field, metric in (("ns", "ns"), ("managed_bytes", "bytes"),
                                  ("ns", "ratio"), ("cpu_ns", "cpuRatio")):
                seq = [a / b if metric in ("ratio", "cpuRatio") else a - b
                       for a, b in zip(x[field]["raw"], y[field]["raw"], strict=True)]
                s = sorted(seq)
                actual = record[metric]
                require(seq == actual["raw"] and median(seq) == actual["median"] and
                        (s[2], s[9]) == (actual["low"], actual["high"]), metric)
            ratio = record["ratio"]
            lo, hi = ratio["low"], ratio["high"]
            flag = (ratio["median"] <= .95 or ratio["median"] >= 1.05) and (hi < 1 or lo > 1)
            split = (median(ratio["raw"][::2]) - 1) * (median(ratio["raw"][1::2]) - 1) < 0
            require((ratio["flag"], ratio["orderSplit"], ratio["possibleSlowdown"]) ==
                    (flag, split, hi >= 1.05), "screens")
        for arm in ARMS:
            compare(summary["builds"][arm], "join03/" + arm, "stage27/" + arm)
        for build, arm in product(BUILDS, ("matched", "direct")):
            compare(summary["give_over"][build + "/" + arm], build + "/give", build + "/" + arm)
        require(not summary["control_drift"] and not any(v["ratio"]["flag"] for v in
                summary["builds"].values()), "unexpected screen")


def pct(x):
    return f"{100 * (x - 1):+.2f}%"


def table(header, rows):
    print("| " + " | ".join(header) + " |")
    print("|" + "---|" * len(header))
    for row in rows:
        print("| " + " | ".join(map(str, row)) + " |")
    print()


def build_table(report, arm):
    rows = []
    for cell in CELLS:
        result = report[cell]["builds"][arm]
        x = result["ratio"]
        tags = [text for key, text in (("flag", "5%"), ("orderSplit", "split"),
                ("unresolved", "crosses 1"), ("possibleSlowdown", "possible slowdown")) if x[key]]
        rows.append([cell, pct(x["median"]), pct(x["low"]), pct(x["high"]),
                     pct(x["minimum"]), pct(x["maximum"]), pct(x["odd"]), pct(x["even"]),
                     pct(result["cpuRatio"]["median"]), f"{result['bytes']['median']:+.3f}",
                     ", ".join(tags) or "—"])
    table(["Case", "Time", "3rd", "10th", "Min", "Max", "Odd", "Even", "CPU", "Δ B", "Screens"], rows)


def main():
    if "GIVE_LAB_HOLD" in os.environ:
        guard()
    path = HERE / "slot25.json.gz"
    require(digest(path) == ARCHIVE, "archive")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    report = replay(raw, PIN)
    require(sha(encode(report)) == SUMMARY, "summary drift")
    audit(raw, report)
    print("""# Slot 25 · Balance with one pending provider

**With Asset held and Offset cached, join03 saved about 72 managed bytes per request.** The median paired time fell 4.46% on JIT and 2.76% on Native AOT. All 12 JIT blocks and 11 of 12 AOT blocks favored join03. Neither result met the predeclared 5% screen. In this primary case join03 still took 1.48× and 2.13× the time of policy-matched C# respectively, with about 328 additional managed bytes per request.

**The gain was narrow.** Each of the six single-held cells saved about 72 B. With both providers held, time rose 0.19% on JIT and 0.75% on AOT. Both-held AOT was slower at both interval endpoints. Completed tasks showed mixed small changes. Both-held and completed allocations were effectively unchanged. No Give cell reached the possible-slowdown threshold. This is evidence for an allocation reduction under single suspension. It leaves the main held-service gap open.

**Control noise matters.** No C# control met the drift screen. The matched cached JIT control reached the possible-slowdown screen with a 10th position of +29.12%, despite a median of −0.17%. Its odd/even medians moved in opposite directions. Matched fresh JIT ranged from −21.57% to +28.37%. Preserve the observed spread when assessing small changes. There was no outlier removal.

[Locked protocol](Protocol.md) · [Cold inputs](../ServiceJoinCases/Protocol.md) · [Raw archive](slot25.json.gz)

## Within-block comparisons

Each change compares join03 to stage27 in the same block, case and runtime. Negative values mean less time or allocation. Positions 3 and 10 are the sorted endpoints among 12 paired ratios. The screen requires at least 5% change and endpoints excluding parity. A split means odd and even medians fall on opposite sides of parity. Possible slowdown means the 10th position reaches +5%. Values are rounded after classification. Asset-held-fresh AOT has a high endpoint just above parity. B means process-wide managed bytes per request. AOT byte differences below 0.001 B round to signed zero.

### Generated Give
""")
    build_table(report, "give")
    print("### Policy-matched C# control\n")
    build_table(report, "matched")
    print("### Direct C# control\n")
    build_table(report, "direct")
    print("""## Absolute values and remaining gaps

Time is the median of 12 per-launch median batch means, in ns/request. CPU uses total user and system time across batches in each launch. Throughput is serial requests/s. The two ratios use paired block observations. The direct caller has weaker exceptional and ambient-context semantics. Matched C# is the policy comparator. The C# methods stayed unchanged across deployments.
""")
    for build in BUILDS:
        print("### " + build + "\n")
        rows = []
        for cell in CELLS:
            result = report[cell]
            values = [result["absolute"][build + "/" + arm] for arm in ARMS]
            metrics = [f"{v['ns']['median']:.1f} / {v['managed_bytes']['median']:.1f}" for v in values]
            ratios = [f"{result['give_over'][build + '/' + a]['ratio']['median']:.3f}×"
                      for a in ("matched", "direct")]
            give = values[0]
            rows.append([cell, *metrics, *ratios, f"{give['cpu_ns']['median']:.1f}",
                         f"{give['throughput']['median']:,.0f}"])
        table(["Case", "Give ns / B", "Matched ns / B", "Direct ns / B", "Give / matched",
               "Give / direct", "Give CPU ns", "Give req/s"], rows)
    print("""## Pending duration and clock limits

The elapsed diagnostic spans the invocation through the returned result. The pending diagnostic begins after the incomplete task returns and includes release, continuation and retrieval. They use different passes. All 864 elapsed and all 576 pending samples at launch level were flagged for resolution because median empty reads were zero. These rounded diagnostics cannot resolve the small changes above. No ratios or tail claims use them. Completed calls have no pending interval. The primary batch clock covers 8,192 requests per batch.
""")
    rows = []
    for cell in CELLS:
        if "held" not in cell:
            continue
        a = report[cell]["absolute"]
        values = [a[k] for k in ("stage27/give", "join03/give", "join03/matched", "join03/direct")]
        rows.append([cell, *[f"{v['elapsed_ns']['median']:.1f} / {v['pending_ns']['median']:.1f}" for v in values]])
    table(["Case", "stage27 ns / pending ns", "join03 ns / pending ns", "Matched ns / pending ns",
           "Direct ns / pending ns"], rows)
    idle = [float(re.search(r"([0-9.]+)% idle", block[side][-1])[1])
            for block in raw["load"] for side in ("before", "after")]
    print(f"""## Scope and replay

Apple M4 Pro, macOS 27.2.1 arm64, SDK 10.0.302, .NET 10.0.16, one advertised processor and JIT tiering disabled. The raw host UTC labels span {raw['rows'][0]['utc']} through {raw['rows'][-1]['utc']}. Use only monotonic counters for elapsed time. Across the 24 block boundaries the second CPU snapshots ranged from {min(idle):.2f}% to {max(idle):.2f}% idle. These snapshots do not establish core isolation.

The ordinary Balance plan and compiled service bytes stayed fixed. Both providers were admitted in order before controlled inline release, with no network or offered load. All 864 launch records passed. The archive contains all host snapshots, work hashes, raw timing and allocation records, admission checks, artifact hashes and proof pins. Recompute the full machine summary with the replay command in the protocol. It retains every paired block and first-pass diagnostic. The report additionally rechecks all raw batch metrics and paired screens independently.

- Archive SHA256 `{ARCHIVE}`
- Manifest SHA256 `{PIN}`
- Summary SHA256 `{SUMMARY}`

Reproduce this page offline from the repository root with `python3 -B Benchmarks/ServiceJoinRun/report.py`. No deployment or new service invocation is needed.""")


if __name__ == "__main__":
    main()
