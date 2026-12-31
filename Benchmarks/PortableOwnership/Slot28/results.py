"""Verify the recorded Slot 28 arms and regenerate Results.md offline."""
import gzip
import json
from math import sqrt

from driver import HERE, digest, guard, old, pin, require, summary
from report import change, table  # Slot 27 formatting, via the same parent as audit

RAW = "df5bc99121a305258ae31121e5d8854683de56cae4be40dda64abbbe83332f8a"
PIN = "4b334c65762a2492c58da2cfd5729981a77f9eef872049497b19bbb62795046c"
SUMMARY = "a6431260a130a5578d56240cabbc5a7d750d4c21849d843249c625edbfd367e9"
ARMS = [
    "6e8071af0ac82b17b097a3a7e40528c270bdde491cd0ab06133b72a7a6df9143",
    "6db0a66eb700c09d358de93209db176d85ad971a840da5a45f10322c123e08d9",
    "ce8adf8c022ab11ca0f3bc461e6c8095694d5598b3c45033ad971a8770164513",
    "d0ce0c4c04dd8bdbd79ca214f382ef83dd681df9a7a2e9dc38aeecbdd2717f98",
]


def verify():
    archive, expected = HERE / "slot28.json.gz", HERE / "slot28-summary.json"
    require(digest(archive) == RAW and digest(expected) == SUMMARY, "archive pins")
    data = json.loads(gzip.decompress(archive.read_bytes()))
    manifest, arms = data["manifest"], data["samples"]
    require(pin(manifest) == PIN and list(map(pin, arms)) == ARMS, "manifest or process hashes")
    result = summary(manifest, arms)
    require(old.encode(result) == expected.read_bytes(), "replay")
    # Derive the decision again directly from integer batch totals, before rounding.
    for i, arm in enumerate(arms):
        require(len(arm) == 18 and sum(x["work"]["calls"] for x in arm) == 1242, "work")
        for item, row in zip(arm, result["rows"][i], strict=True):
            batches = sorted(item["batches"][3:])
            count = item["work"]["count"]
            avg = sum(batches) / 9
            cv = sqrt(sum((x - avg)**2 for x in batches) / 8) / avg
            require(cv <= .1 and 4 * (batches[-1] - batches[0]) <= batches[4], "variation")
            require([batches[j] for j in (0, 4, 8)] ==
                    [row[k] * count for k in ("low", "median", "high")], "range")
    for i, cell in enumerate(result["cells"]):
        for order, left, right in (("AB", 0, 1), ("BA", 3, 2)):
            a, b = arms[left][i], arms[right][i]
            x, y = (sorted(r["batches"][3:])[4] for r in (a, b))
            count = a["work"]["count"]
            require(b["work"]["count"] == count and 10*y <= 11*x, "10% bound")
            delta = {k: b[k] - a[k] for k in ("read", "bind", "first")}
            require(cell[order]["delta"] == dict(delta, median=(y-x)/count), "paired counters")
            require(cell[order]["percent"] == 100*(y-x)/x and cell["verdict"] == "within", "decision")
    return result


def span(row):
    mid = f"{row['median']:,.0f}"
    if row["low"] == row["high"]:
        return mid
    return mid + f" [{row['low']:,.0f}–{row['high']:,.0f}]"


def paired(x, y):
    return x if x == y else x + " / " + y


def main():
    guard()
    results = verify()
    warm, setup = [], []
    for cell, (a, b, c, d) in zip(results["cells"], zip(*results["rows"], strict=True), strict=True):
        label = [cell["route"] + (" prepared" if cell["prepared"] else " checked"),
                 "U+1F686" if cell["n"] == 128646 else str(cell["n"])]
        def difference(x, y, order):
            return change(x["median"], y["median"]) + f" ({cell[order]['percent']:+.2f}%)"
        warm.append(label + [paired(span(a), span(d)), paired(span(b), span(c)),
                             difference(a, b, "AB"), difference(d, c, "BA"), cell["verdict"]])
        def stage(x, y, key):
            return f"{x[key]:,} → {y[key]:,} ({change(x[key], y[key])})"
        setup.append(label + [paired(stage(a, b, k), stage(d, c, k)) for k in ("read", "bind", "first")])

    print("""# Slot 28 · Managed allocations with deferred continuation stacks

**All 18 cells cleared the warm allocation limit in both process orders.** Twelve medians decreased and six were unchanged. Checked EchoChar and EchoBit fell from 296 to 256 B per call (−13.51%). Prepared calls fell from 664 to 272 B (−59.04%). Both scalar snapshots remained enabled. The already detached EchoInt control also decreased, by 88 B checked and 440 B prepared.

[Protocol](Protocol.md) · [Raw evidence](slot28.json.gz) · [Summary](slot28-summary.json) · [Earlier Slot 27 evidence](../Results.md)

## Warm invocation

A is stage35b and B is runtime31AB. Each pair compares fresh processes. Both orders use candidate minus baseline, with baseline as the percentage denominator. The bound allows at most a 10% increase in each pair. The table reports median managed bytes allocated on the caller thread per invocation over nine retained batches. Brackets give the minimum and maximum where they differ. Both repetitions had identical medians and ranges. No arm crossed the variability thresholds. All warm-up batches remain in the archive.

Direct.Run allocated fewer bytes per prepared call at both sizes. Its checked path and the guarded Reuse.Run fallback were unchanged. The Marks.Latest private producer includes the cost of publishing a char. For size-dependent cases the input counts visits.
""")
    table(["Entry and engine", "Input", "stage35b B/call", "runtime31AB B/call", "Δ AB", "Δ BA", "10% bound"], warm)
    print("""## Setup and first invocation

Each cell shows baseline → candidate bytes (change). Where the two comparisons differ, AB appears first and BA second, separated by a slash. These are single observations per process in fixed workload order, excluded from the warm decision.

- Prepared Marks.Latest at 17 visits reversed on first use. AB saved 27,384 B and BA added 21,816 B. Package read changed by −128 B and +384 B respectively. All Marks bindings increased by 256 B.
- Prepared Direct.Run at 512 visits added 496 B during package read in both comparisons.
- Both prepared Reuse.Run sizes added 24 B on first use in each comparison. Their warm costs were unchanged.
""")
    table(["Entry and engine", "Input", "Package read", "Binding", "First invocation"], setup)
    print(f"""## Coverage and limits

Four processes ran 1,242 invocations each, including the initial call, three warm-up batches and nine steady batches per cell. All 4,968 invocations and all 72 rows are retained. The preflight matched 59 checks per arm, eight package wires and the frozen Slot 27 caller. Only Monad.MapExecution.dll changed among 201 deployment files. The candidate selector runtime31A is the original caller's assertion switch. Assembly digests and source trees identify the actual revision.

These results cover synchronous managed allocations on an Apple M4 Pro with self-contained arm64 .NET 10.0.16 JIT, tiering disabled and one logical processor exposed. They do not measure latency, retained memory or Native AOT. This candidate combines multiple runtime changes. This pairing cannot isolate stack costs or separate the two identity crossings. Slot 27 samples are excluded from all Slot 28 deltas.

## Offline replay

Use Python 3.10 or later from the repository root. Set OUT to an empty private directory and GIVE_LAB_HOLD to the designated reservation path. The replay uses the parent Slot 27 archive and source files. No deployment or SDK is needed.

```sh
set -eu
S=Benchmarks/PortableOwnership/Slot28
guard() {{ test -d "$(dirname "${{GIVE_LAB_HOLD:?}}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }}
guard
python3 -B "$S/driver.py" replay "$S/slot28.json.gz" {RAW} {PIN} > "${{OUT:?}}/summary.json"
guard
cmp "$OUT/summary.json" "$S/slot28-summary.json"
guard
python3 -B "$S/results.py" > "$OUT/Results.md"
guard
cmp "$OUT/Results.md" "$S/Results.md"
```

Summary SHA-256 is `{SUMMARY}`.""")


if __name__ == "__main__":
    main()
