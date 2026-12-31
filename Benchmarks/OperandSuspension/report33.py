"""Print the sealed Slot 33 report. Only the archived observations are read."""
import gzip
import json
import sys

from replay33 import BASE, NEW, digest, encode, guard, p, report, require, sha

HERE = p.HERE
PIN = "3d386d5ac885b27ea60d02b0ba0ada6edec9a40358f9cc16cddcda821493c697"
RESERVATION = "f6bc2889bf14ac2ecbb10998f493570f4681de30fd6ba6ee11835adfedf20590"
RECEIPT = "c58f3b1c6dc8353b237a31ab228d77b85ebe901d92e1f8f8fea9eb516883ba1b"
ARCHIVE = "674f238145f73cd7622fd31ffab73bfa601cdc23d0c085421c6c8c217061548e"
COLD = "4bb9c2383c24ba9b513bc48e316e543301ce06600cd65d98d7b9ded379ea6441"
SUMMARY = "b2a451c8297caad249e8476d671c92ade206b9f4ca981968e61ef8574bff0235"
LABELS = {"asset-held/jit": "Asset · JIT", "asset-held/aot": "Asset · AOT",
          "both-held/jit": "Both · JIT", "both-held/aot": "Both · AOT"}
ARMS = ("give", "matched", "direct")


def capture():
    guard()
    raw = (HERE / "archive33.json.gz").read_bytes()
    require(sha(raw) == ARCHIVE and digest(HERE / "cold33.json.gz") == COLD, "observation pins")
    return json.loads(gzip.decompress(raw))


def replay(data):
    guard()
    result = report(data, PIN, RESERVATION, RECEIPT, HERE / "cold33.json.gz")
    result["archive"] = ARCHIVE
    require(sha(encode(result)) == SUMMARY, "summary pin")
    return result


def table(head, rows):
    print("| " + " | ".join(head) + " |")
    print("|" + "---|" * len(head))
    for row in rows:
        print("| " + " | ".join(row) + " |")
    print()


def change(ratio):
    return f"{100 * (ratio - 1):+.2f}%"


def render(data):
    print("""# Balance with one or two suspended providers

**Each suspended request allocated about 56 fewer managed bytes.** All 48 Give pairs agree on the direction and size within 0.001 byte. Elapsed time remains unresolved. In all four cases the third through tenth sorted time ratios include parity. The largest median increase for Give was 0.83%.

[Protocol](Protocol.md) · [Managed builds](Managed.md) · [Cold archive](cold33.json.gz) · [Measurements](archive33.json.gz) · [Replay](report33.py)

The candidate keeps both operand admissions on the stack. When the join has to wait, the continuation retains the two tasks, the awaiter and its builder. Callers still observe the same admission order, cancellation checks, context restoration and draining of both providers in the tested cases.

Each time below is the median of 12 launch estimates in ns/request. Changes use paired observations within blocks. Asset means that only Asset suspended. Both means that Asset and Offset suspended and the driver released Asset first.
""")
    summary, changes, costs, diagnostics, ratios, differences = [], [], [], [], [], []
    for name, label in LABELS.items():
        cell = data["cells"][name]
        levels = cell["absolute"]
        give = cell["builds"]["give"]
        summary.append([label, *(f"{levels[b+'/give']['ns']['median']:.2f}" for b in (BASE, NEW)),
                        change(give["ratio"]["median"]), f"{give['bytes']['median']:+.4f}",
                        *(f"{cell['give_over'][b+'/matched']['ratio']['median']:.4f}×" for b in (BASE, NEW))])
        for arm in ARMS:
            pair = cell["builds"][arm]
            r = pair["ratio"]
            flags = [flag for key, flag in (("flag", "change"), ("possibleSlowdown", "slowdown"),
                     ("unresolved", "spans parity"), ("orderSplit", "order split")) if r[key]]
            changes.append([label, arm, *(change(r[k]) for k in ("median", "low", "high", "minimum",
                            "maximum", "odd", "even")), "/".join(map(str, r["signs"])),
                            change(pair["cpuRatio"]["median"]) if "cpuRatio" in pair else "limited",
                            f"{pair['bytes']['median']:+.4f}", ", ".join(flags) or "—"])
            ratios.append([label, arm, *(f"{v:.5f}" for v in r["raw"])])
            differences.append([label, arm, *(f"{v:+.4f}" for v in pair["bytes"]["raw"])])
        for side in (BASE, NEW):
            for arm in ARMS:
                row = levels[side+"/"+arm]
                control = "—" if arm == "give" else f"{cell['give_over'][side+'/'+arm]['ratio']['median']:.4f}×"
                costs.append([label, side, arm, *(f"{row[k]['median']:.2f}" for k in ("ns", "cpu_ns")),
                              f"{row['throughput']['median']:,.0f}", f"{row['managed_bytes']['median']:.4f}", control])
                if arm == "give":
                    diagnostics.append([label, side, *(f"{row[k]['median']:.2f}" for k in
                                        ("first_ns", "elapsed_ns", "pending_ns", "empty_ns"))])
    table(["Held · engine", "Base", "Candidate", "Time", "Δ B", "Base / matched", "Candidate / matched"], summary)
    print("""## Paired changes and possible interference

Base is `base38b`. The candidate is `balance39c`. The screen requires a median change of at least 5% and sorted positions 3–10 wholly on one side of parity. Position 10 at or above +5% also flags a possible slowdown. No comparison between builds met either condition. The positions describe these 12 blocks.

Both-held AOT Give changed direction with order. The odd median increased 0.76% and the even median fell 1.64%. Three JIT control comparisons also changed direction. The largest C# control drift was +3.35% for matched AOT with both providers held. The table retains this drift in full. The signs count lower, equal and higher times in that order.
""")
    table(["Held · engine", "Caller", "Time", "3rd", "10th", "Min", "Max", "Odd", "Even",
           "Signs", "CPU", "Δ B", "Flags"], changes)
    print("""## Absolute levels and comparisons within each build

The matched C# caller implements the same admission, cancellation, fault, context and drain policies. Direct C# has weaker exceptional and context behavior. The remaining managed allocation gap to the matched caller is about 216 bytes with one suspended provider and 352 with two. Time ratios use the median of 12 paired Give/control ratios.

Elapsed and CPU are ns/request. CPU includes user and system time. Each launch measured 131,072 requests. Throughput uses their total elapsed time. A launch time estimate uses the median of 16 batch means. Each batch contains 8,192 requests.
""")
    table(["Held · engine", "Build", "Caller", "Elapsed", "CPU", "Requests/s", "Bytes", "Give / control"], costs)
    header = ["Held · engine", "Caller", *map(str, range(1, 13))]
    print("## Candidate time divided by base time\n")
    table(header, ratios)
    print("## Candidate bytes minus base bytes per request\n")
    table(header, differences)
    print("""## First pass and timer resolution

The first pass covers 2,048 requests and excludes process startup. The individual timer for pending work starts after the service returns its task and includes release and completion. Every launch had a zero median empty clock reading. Treat both individual clocks as resolution-limited diagnostics. Only the aggregate batches support comparisons.
""")
    table(["Held · engine", "Build", "First pass", "Individual elapsed", "Pending", "Empty"], diagnostics)
    host = data["host"]
    print(f"""## Reproduce the result offline

The 288 observations ran on one Apple silicon host with .NET 10.0.16 and one visible processor. Each even block reversed the order in its preceding block. The first observation was at {host['first']} and the last at {host['last']}. Sampled CPU idle ranged from {host['idle'][0]}% to {host['idle'][1]}%, with one-minute load from {host['load1'][0]} to {host['load1'][1]}. Concurrent system activity remains a possible influence.

The stored approval covers the pinned runtime pair and 148 cold launches. A separate free-running stress test observed both orders of caller cancellation outside the five restoration scopes in both builds. The deterministic controls force both orders. This finite evidence leaves other interleavings open.

Run from the repository root with Python 3.10 or later. Set `GIVE_LAB_HOLD` to the reservation path in an existing directory. These commands validate the archives and rebuild the tables without launching any workload.

```sh
python3 -B Benchmarks/OperandSuspension/report33.py --json > summary33.json
python3 -B Benchmarks/OperandSuspension/report33.py > report33.md
cmp report33.md Benchmarks/OperandSuspension/Slot33.md
python3 -B Benchmarks/OperandSuspension/test_replay33.py
```

The JSON preserves every launch estimate, the paired ratios within and between builds, byte differences, clock flags, sign counts, ranges and odd/even results.

| Evidence | SHA-256 |
|---|---|
| Manifest | `{PIN}` |
| Formal receipt | `{RECEIPT}` |
| Reservation | `{RESERVATION}` |
| Cold archive | `{COLD}` |
| Measurement archive | `{ARCHIVE}` |
| Replay JSON | `{SUMMARY}` |""")


if __name__ == "__main__":
    require(sys.argv[1:] in ([], ["--json"]), "expected no arguments or --json")
    result = replay(capture())
    if sys.argv[1:]:
        sys.stdout.buffer.write(encode(result))
    else:
        render(result)
