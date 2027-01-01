"""Audit the archived samples independently and render Results.md. Offline only."""
from collections import Counter
import gzip
from itertools import product
import json
from math import sqrt
from pathlib import Path
import re
from statistics import median

from series import digest, encode, guard, replay, require

HERE = Path(__file__).resolve().parent
ARCHIVE = "852ab9faa68d76e6f144cf355a4aa90ef135ded5c7645650a40c89993bebd925"
PIN = "99a2d7dff917c17f714ae26d0eff478d7ca7674a0f25c31f37da9fbcf29037be"
SUMMARY = "c7b3635863d920d60ff9585867ad70b653876b4254675b735387197086eca7e8"
ROUTES = ("Growth.Newest", "Reuse.Run", "Growth.Size", "Shared.Newest")
BUILDS = ("stage27", "phase29")
CELLS = [(r, n, m) for m in ("prepared", "checked") for r in ROUTES for n in (17, 512)]


def noisy(v):
    avg = sum(v) / len(v)
    sd = sqrt(sum((x - avg) ** 2 for x in v) / (len(v) - 1))
    return sd / avg > .10 or max(v) - min(v) > .25 * median(v)


def audit(raw, report):
    keys = [tuple(row["key"]) for row in raw["rows"]]
    require(Counter(keys) == Counter((b, *c, rev) for b, c, rev in
                                    product(range(1, 13), CELLS, BUILDS)), "coverage")
    for start in range(0, 384, 64):
        require([k[1:] for k in keys[start:start+32]] ==
                [k[1:] for k in reversed(keys[start+32:start+64])], "balance")
    seen = {}
    for row, order in zip(raw["rows"], keys, strict=True):
        b, route, n, mode, rev = order
        times, work = map(json.loads, row["output"].splitlines())
        count = 8 if n == 17 else 1
        result = {"Growth.Newest": 3*n - 3, "Shared.Newest": 3*n - 3, "Growth.Size": n,
                  "Reuse.Run": 817 if n == 17 else 25865}[route]
        require((work["expected"], work["calls"], work["count"]) == (result, 12*count+1, count), "work")
        require(times["Frequency"] == 10**9 and min(t for t in times["deltas"] if t) == 41, "timer")
        require(len(times["warm"]) == 3 and len(times["steady"]) == 9, "samples")
        record = report[f"{route}/{n}/{mode}"]["series"][rev]
        obs = record["launches"][b-1]
        require(obs["first_ns"] == times["first"] and obs["warm_ns"] == [t/count for t in times["warm"]]
                and obs["samples"]["raw"] == [t/count for t in times["steady"]], "units")
        require((b in record["batch_noise"]) == noisy(times["steady"]), "batch screen")
        seen[order] = sorted(times["steady"])[4] / count

    for cell in CELLS:
        entry = report["/".join(map(str, cell))]
        a, b = [[seen[i, *cell, rev] for i in range(1, 13)] for rev in BUILDS]
        p = [y/x for x, y in zip(a, b, strict=True)]
        ratio = entry["ratio"]
        require(not (noisy(a) or noisy(b) or noisy(p)), "process spread")
        require(ratio["raw"] == p and ratio["median"] == median(p) and ratio["low"] == sorted(p)[2]
                and ratio["high"] == sorted(p)[9] and ratio["odd"] == median(p[::2])
                and ratio["even"] == median(p[1::2]) and max(p) <= 1.10, "pair summary")
        expected = [rev + " batch_noise" for rev in BUILDS if entry["series"][rev]["batch_noise"]]
        require(entry["reasons"] == expected and entry["status"] == ("rerun" if expected else "descriptive"),
                "eligibility")


def pct(x):
    return f"{(x-1)*100:+.2f}%"


def table(header, rows):
    print("| " + " | ".join(header) + " |")
    print("|" + "---|" * len(header))
    for row in rows:
        print("| " + " | ".join(map(str, row)) + " |")
    print()


def main():
    guard()
    path = HERE / "slot26.json.gz"
    summary = HERE / "slot26-summary.json"
    require(digest(path) == ARCHIVE and digest(summary) == SUMMARY, "file pin")
    raw = json.loads(gzip.decompress(path.read_bytes()))
    report = replay(raw, PIN)
    require(encode(report) == summary.read_bytes(), "official summary")
    audit(raw, report)
    elapsed, first, noise = [], [], []
    same_peak = affected = 0
    for cell in CELLS:
        k = "/".join(map(str, cell))
        rec = report[k]
        r = rec["ratio"]
        a, b = [rec["series"][x] for x in BUILDS]
        elapsed.append([k, f"{a['median']/1000:.3f}", f"{b['median']/1000:.3f}",
                        *[pct(r[x]) for x in ("median", "low", "high", "minimum", "maximum", "odd", "even")],
                        "split" if r["order_split"] else "same", rec["status"]])
        old, new = [[v["first_ns"] for v in side["launches"]] for side in (a, b)]
        q = [y/x for x, y in zip(old, new, strict=True)]
        first.append([k, f"{median(old)/1e6:.2f}", f"{median(new)/1e6:.2f}", pct(median(q)),
                      pct(min(q)), pct(max(q)), pct(median(q[::2])), pct(median(q[1::2]))])
        row = [k]
        for side in (a, b):
            ids = side["batch_noise"]
            affected += len(ids)
            peaks = [v["samples"]["raw"].index(v["samples"]["maximum"])+1 for v in side["launches"]]
            same_peak += int(len(set(peaks)) == 1)
            row.extend(["all" if len(ids) == 12 else ", ".join(map(str, ids)) or "none",
                        str(peaks[0]) if len(set(peaks)) == 1 else "varies"])
        noise.append(row)
    require(affected == 227 and same_peak == 16 and
            [k for k, v in report.items() if v["status"] != "rerun"] == ["Reuse.Run/512/prepared"],
            "headline counts")
    print("""# Slot 26 · Portable elapsed results

**The elapsed study cannot establish a speedup or regression.** Fifteen of 16 comparisons failed the predeclared batch-variation screen. The only unflagged comparison, prepared record Fold at 512 visits, went from 370.333 to 344.562 µs per invocation. Its median paired change was −6.70%. Sorted positions 3 and 10 spanned −9.41% to +0.22%, including parity. No steady pair was more than 10% slower. That observation does not clear noisy cells for a regression verdict.

Prepared Growth.Newest had lower steady medians in both order strata. The paired changes were −38.96% at 17 visits and −38.09% at 512. Both comparisons were noisy. Their first invocations moved the other way (+5.64% and +2.12%). Do not convert the [separately verified allocation reductions](../PortableTransfer/Results.md) into elapsed-time claims.

[Protocol](Protocol.md) · [Raw archive](slot26.json.gz) · [Exact summary](slot26-summary.json)

## Steady time

Every row compares phase29 with stage27 on the same entry bytes and engine. The first two time columns are medians of 12 per-process median batch means in µs per invocation. Percentage columns summarize the 12 paired phase29/stage27 ratios. Negative means less elapsed time. Odd blocks ran stage27 first. Even blocks reversed the whole preceding order. A split means the strata moved in opposite directions. The rerun label withholds a verdict. No launches were dropped or repeated.

Growth.Newest tests newly eligible single-use state. Reuse.Run is a strict two-field Fold. Growth.Size remains eligible throughout and Shared.Newest remains ineligible. The checked engine shares column handling with prepared execution and keeps its own Fold path.
""")
    table(["Case / visits / engine", "Stage27 µs", "Phase29 µs", "Change", "3rd", "10th", "Min", "Max",
           "Odd", "Even", "Direction", "Status"], elapsed)
    print("""## First invocation

Each launch used a fresh process. The first invocation includes lazy execution setup and can include JIT work. It excludes process start, package loading, linking and runner construction. First-call comparisons are diagnostic, separate from the steady screen. Times are medians in milliseconds and percentages use matched block pairs.
""")
    table(["Case / visits / engine", "Stage27 ms", "Phase29 ms", "Change", "Min", "Max", "Odd", "Even"], first)
    print("""## Why the screen rejected 15 comparisons

Of 384 processes, 227 had a sample CV above 10% or a range above 25% of the median across their nine steady batches. The twelve process medians on each side and their paired ratios passed those spread checks. The protocol also screens within each process, so the affected comparisons remain excluded. No other rejection reason was triggered.

The slowest batch often recurred at the same position. In 16 of 32 revision/case combinations the maximum was at one position for all twelve launches. For example, in checked Growth.Newest(17) the maximum occurred at steady batch 4 on stage27 and 5 on phase29. Prepared Shared.Newest(17) peaked at batch 9 on both sides. The samples do not identify the cause. Keep the original windows intact. A future diagnostic would need to distinguish runtime initialization and garbage collection from host activity before attributing the peaks.

The block columns list every affected process by block. Peak is the one-based steady batch position when identical across all twelve processes.
""")
    table(["Case / visits / engine", "Stage27 noisy blocks", "Peak", "Phase29 noisy blocks", "Peak"], noise)
    idle = [float(re.search(r"([0-9.]+)% idle", v[t][-1])[1])
            for v in raw["load"] for t in ("before", "after")]
    print(f"""## Coverage and replay

Apple M4 Pro, macOS 27.2.1, SDK 10.0.302, .NET 10.0.16 arm64 JIT. One advertised processor, tiering disabled. All 384 serial processes passed. The archive includes 384 first calls, 1,152 warm-up batches, 3,456 steady batches and 512 clock differences per launch. Each batch used eight invocations at 17 visits or one at 512. Frequency was 1 GHz and the smallest positive sampled clock difference was 41 ns in every process. No clock-limited comparison was detected.

The host recorded UTC labels from {raw['rows'][0]['utc']} through {raw['rows'][-1]['utc']}. Elapsed values use monotonic counters only. Across 24 block boundaries the second aggregate CPU observations ranged from {min(idle):.2f}% to {max(idle):.2f}% idle. These snapshots cannot establish core isolation or rule out interference.

The archive preserves the host snapshots, work checks, all process outputs, order, source and deployment hashes, and clock diagnostics. The machine summary retains per-launch raw batch means and flags. The report rechecks work, counts, units, balance, ratios and variation from raw counters after verifying the official replay.

- Manifest SHA256 `{PIN}`
- Archive SHA256 `{ARCHIVE}`
- Summary SHA256 `{SUMMARY}`

Use the pinned PortableTransfer and PortableElapsed sources with the approved external GIVE_LAB_HOLD set and absent. From the repository root, set OUT to a fresh private directory. Replay uses only Python and the local archives.

```sh
set -eu
J=Benchmarks/PortableElapsed
test ! -e "${{GIVE_LAB_HOLD:?}}" || exit 77
python3 -B "$J/series.py" replay --archive "$J/slot26.json.gz" --pin {PIN} --sha256 {ARCHIVE} > "$OUT/summary.json"
cmp "$OUT/summary.json" "$J/slot26-summary.json"
test ! -e "$GIVE_LAB_HOLD" || exit 77
python3 -B "$J/report.py" > "$OUT/Results.md"
cmp "$OUT/Results.md" "$J/Results.md"
```""")


if __name__ == "__main__":
    main()
