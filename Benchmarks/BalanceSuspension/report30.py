"""Render the frozen Balance report from the service records, offline."""
from replay30 import PIN, RECEIPT, ARCHIVE, read, summarize, guard, encode, sha, require

SUMMARY = "dee010b4c3fbc1daed8e973d5ae4d24cd50f847fe1d33e3bbaebe3150fe6416b"
LABEL = {"asset-held/jit": "Asset · JIT", "asset-held/aot": "Asset · AOT",
         "both-held/jit": "Both · JIT", "both-held/aot": "Both · AOT"}
ARMS = ("give", "matched", "direct")
BUILDS = ("base36", "async03")


def table(head, rows):
    print("| " + " | ".join(head) + " |")
    print("|" + "---|" * len(head))
    for row in rows:
        print("| " + " | ".join(row) + " |")
    print()


def pct(r):
    return f"{100*(r-1):+.2f}%"


def render(report):
    cells = report["cells"]
    print("""# Balance · two kinds of suspension

**The async03 candidate allocated about 56 fewer managed bytes per request when only Asset suspended and 112 fewer when both reads suspended.** Its median elapsed time fell 2.6–3.3% across the four comparisons with .36. None reached the predeclared 5% change screen. Treat this as an allocation improvement. The remaining gap to policy-matched C# is largest on Native AOT.

[Protocol](Protocol.md) · [Deployment and cold controls](Admission.md) · [Raw capture](slot30.json.gz) · [Replay](replay30.py)

Asset means a pending Asset and a previously cached successful Offset. Both means two distinct pending tasks. Both reads started before release. In the second scenario the service stayed pending after Asset settled and until Offset was released. The caller settled tasks inline, one request at a time. The scenario changes the number of suspended providers and the join path.

## Give relative to .36

Each change uses 12 within-block ratios of median batch means. Absolute times are medians of 12 process estimates in ns/request. Each byte difference is the median of 12 paired differences in process-wide managed bytes per request. The last columns show the measured gap to policy-matched C# on each build.

""")
    top, comparisons, detail, absolute, diagnostics = [], [], [], [], []
    for key, label in LABEL.items():
        c = cells[key]
        g = c["builds"]["give"]
        top.append([label, *(f"{c['absolute'][s+'/give']['ns']['median']:.2f}" for s in BUILDS),
                    pct(g["ratio"]["median"]), f"{g['bytes']['median']:+.4f}",
                    *(f"{c['give_over'][s+'/matched']['ratio']['median']:.4f}×" for s in BUILDS)])
        for arm in ARMS:
            diff = c["builds"][arm]
            t = diff["ratio"]
            flags = [name for metric, name in (("flag", "change"), ("possibleSlowdown", "slowdown"),
                     ("unresolved", "spans parity"), ("orderSplit", "order split")) if t[metric]]
            comparisons.append([label, arm, *(pct(t[k]) for k in ("median", "low", "high", "minimum",
                "maximum", "odd", "even")), "/".join(map(str, t["signs"])),
                pct(diff["cpuRatio"]["median"]) if "cpuRatio" in diff else "limited",
                f"{diff['bytes']['median']:+.4f}", ", ".join(flags) or "—"])
            detail.append([label, arm, *(f"{v:.5f}" for v in t["raw"])])
        for side in BUILDS:
            for arm in ARMS:
                row = c["absolute"][side+"/"+arm]
                def val(metric):
                    return row[metric]["median"]
                time = "—" if arm == "give" else f"{c['give_over'][side+'/'+arm]['ratio']['median']:.4f}×"
                absolute.append([label, side, arm, f"{val('ns'):.2f}", f"{val('cpu_ns'):.2f}",
                                 f"{val('throughput'):,.0f}", f"{val('managed_bytes'):.4f}", time])
                if arm == "give":
                    diagnostics.append([label, side, f"{val('first_ns'):.2f}", f"{val('elapsed_ns'):.1f}",
                                        f"{val('pending_ns'):.1f}", f"{val('empty_ns'):.1f}"])
    table(["Pending · runtime", ".36", "async03", "Time", "Δ B", ".36 / matched", "async03 / matched"], top)
    print("""All 24 JIT Give pairs were faster. The AOT candidate was slower on Asset in blocks 6 and 8, and on Both in block 8. Allocation differences were constant within each case and runtime. The small +0.000183 B/request AOT difference in both C# controls also appears in the rounded Give differences. No control cost was subtracted. These counters cannot identify allocating types.

## Changes by caller

Each row compares async03 with .36 for the same caller. Sorted positions 3 and 10 form a descriptive interval. The change screen needs a median at least 5% away from parity and an interval excluding parity. The possible-slowdown screen requires position 10 at least 5% above parity. Signs count faster/equal/slower blocks. CPU changes use total process user plus system time. All 288 launches cleared the 100 μs CPU floor.

Neither C# control met the drift screen. There were three order splits. For Asset on matched AOT the even median was just above parity (1.000038×). Direct C# on Both had individual increases above 5% in JIT block 10 and AOT blocks 1 and 2. No build-to-build comparison met the possible-slowdown screen. Small shifts in the unchanged controls limit attribution of small time changes.
""")
    table(["Pending · runtime", "Caller", "Time", "3rd", "10th", "Min", "Max", "Odd", "Even",
           "Signs", "CPU", "Δ B", "Flags"], comparisons)
    print("""## Absolute results and C# comparisons

The matched caller preserves admission, cancellation, isolation, fault and drain policies. Direct C# has weaker exceptional and ambient-context behavior. Treat it as a diagnostic. All 16 Give/control comparisons exceeded the 5% slower screen, including both matched and direct on both builds. No order split occurred in these comparisons. The last column divides Give time by the indicated control within each block before taking the median.

Wall and CPU are ns/request. Throughput is serial requests per second. Bytes are managed allocations per request. The archive retains all 16 batches per process, each containing 8,192 requests. The first pass and four checked warm passes are excluded.
""")
    table(["Pending · runtime", "Build", "Caller", "Wall", "CPU", "Requests/s", "Bytes", "Give / control"], absolute)
    print("""## All paired time ratios

Each cell below is async03 / .36 for one block. Values above one are slower. Every even block reversed the order of its predecessor. No observation was removed or replaced.
""")
    table(["Pending · runtime", "Caller", *map(str, range(1, 13))], detail)
    print("""## First pass and clock diagnostics

The first column of numbers covers the initial 2,048-request pass in ns/request, excluding process startup. Individual elapsed and pending readings come from separate diagnostic passes, shown in ns. Pending begins after the incomplete service task returns and includes controlled release, settlement and result retrieval. Every process reported a zero empty-clock median. All individual series are resolution-limited. No individual-time ratios, timing subtraction, offered-load inference or percentile claim follows.
""")
    table(["Pending · runtime", "Build", "First pass", "Individual elapsed", "Pending", "Empty"], diagnostics)
    h = report["host"]
    print(f"""## Evidence and replay

The four deployments used .NET 10.0.16 on an Apple M4 Pro with one visible processor and JIT tiering off. The same managed caller and service IL were verified. The 24 host snapshots bracket 12 blocks. One-minute load ranged from {h['load1'][0]:.2f} to {h['load1'][1]:.2f} and observed idle CPU from {h['idle'][0]:.1f}% to {h['idle'][1]:.1f}%. These snapshots cannot exclude shorter interruptions. The host recorded first and last process starts as `{h['first']}` and `{h['last']}`. UTC records order only.

The frozen deployment manifest and separate formal receipt are embedded with the 314 capture files. The receipt binds independent checks to the same callers, runtime and service binaries. Replay validates the receipt and the original cold records. It cannot reproduce formal execution from hashes alone. The results describe the two fixed CLR scenarios. They do not estimate arbitrary application behavior.

From an integrated checkout with Python 3.10+ and an empty private OUT, run these offline commands. The reservation path must be absent. No deployment directories, .36 runtime checkout, .NET SDK or timer are required.

```sh
set -eu
H=Benchmarks/BalanceSuspension
guard() {{ test -d "$(dirname "${{GIVE_LAB_HOLD:?}}")" && test ! -e "$GIVE_LAB_HOLD" || exit 96; }}
guard
python3 -B "$H/replay30.py" > "${{OUT:?}}/summary30.json"
guard
python3 -B "$H/report30.py" > "$OUT/Slot30.md"
guard
cmp "$OUT/Slot30.md" "$H/Slot30.md"
guard
python3 -B "$H/test_replay30.py"
```

The replay JSON includes all individual launch estimates, raw paired ratios, byte differences, sign counts, dispersion, orders and flags for both builds and both control comparisons.

| SHA-256 | Digest |
|---|---|
| Deployment | `{PIN}` |
| Formal receipt | `{RECEIPT}` |
| Raw archive | `{ARCHIVE}` |
| Replay JSON | `{SUMMARY}` |""")


if __name__ == "__main__":
    guard()
    result = summarize(read())
    require(sha(encode(result)) == SUMMARY, "summary pin")
    render(result)
