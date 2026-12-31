"""Independent counter and pairing checks on Slot 27. No .NET process or allocation collection."""
import gzip
import json
from math import sqrt
from pathlib import Path

from audit import digest, encode, guard, require, summary

HERE = Path(__file__).resolve().parent
RAW = "36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21"
PIN = "bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98"
SUMMARY = "67d5ab094b288158c77d41d5705c70307776f2fcb649fc05896c99121aa0c13f"
ARMS = [
    "d06a26183505ea0e5d720c05ff0bf3a121bc567e8d2b879be8ed61e3e6245a50",
    "1fc8f13875f883f75710551530963bb114e618518b2bda0a30a957a005c0e8dc",
    "f6627303c435e41f1d3e481d25bd0dbb91824cb5fc8371dc6934bd3fe2bbf3af",
    "af2eb11d3508540bbae825f034024bda2c2e6fad37fc1abf1388e811ae04bed3",
]


def verify():
    import hashlib
    p, q = HERE / "slot27.json.gz", HERE / "slot27-summary.json"
    require(digest(p) == RAW and digest(q) == SUMMARY, "file hash")
    evidence = json.loads(gzip.decompress(p.read_bytes()))
    manifest, arms = evidence["manifest"], evidence["samples"]
    require(hashlib.sha256(encode(manifest)).hexdigest() == PIN, "manifest")
    require([hashlib.sha256(encode(a)).hexdigest() for a in arms] == ARMS, "original arms")
    result = summary(manifest, arms)
    require(encode(result) == q.read_bytes(), "summary")
    for samples, stats in zip(arms, result["rows"], strict=True):
        require(len(samples) == 18 and sum(x["work"]["calls"] for x in samples) == 1242, "process work")
        for x, cell in zip(samples, stats, strict=True):
            count = 1 if x["work"]["n"] == 512 else 8
            vals = sorted(v/count for v in x["batches"][3:])
            avg = sum(vals) / 9
            cv = sqrt(sum((v-avg)**2 for v in vals)/8) / avg
            require(len(vals) == 9 and [vals[i] for i in (0, 4, 8)] ==
                    [cell[k] for k in ("low", "median", "high")], "batch stats")
            require(cv <= .10 and vals[8]-vals[0] <= vals[4]*.25 and not cell["noisy"], "variation")
    for (a, b, c, d), paired in zip(zip(*result["rows"], strict=True), result["deltas"], strict=True):
        require(a["median"] == d["median"] and b["median"] == c["median"], "pair medians")
        diff = b["median"] - a["median"]
        require(paired == [diff, diff], "paired direction")
        if a["route"] == "Direct.Run" and a["prepared"]:
            require(diff == -56 * (a["n"]-1), "carrier delta")
        if a["route"].startswith("Boundary."):
            require(diff == (0 if a["route"].endswith("Int") else 48), "identity delta")
    return result


def table(header, rows):
    print("| " + " | ".join(header) + " |")
    print("|" + "---|" * len(header))
    for row in rows:
        print("| " + " | ".join(row) + " |")
    print()


def change(a, b):
    return f"{b-a:+,.0f}" if a != b else "0"


def main():
    guard()
    results = verify()
    steady, setup = [], []
    for a, b, c, d in zip(*results["rows"], strict=True):
        name = a["route"] + (" prepared" if a["prepared"] else " checked")
        label = [name, "U+1F686" if a["n"] == 128646 else str(a["n"])]
        def span(row):
            mid = f"{row['median']:,.0f}"
            return mid if row["low"] == row["high"] else mid + f" [{row['low']:,.0f}–{row['high']:,.0f}]"
        require((a["low"], a["high"], b["low"], b["high"]) ==
                (d["low"], d["high"], c["low"], c["high"]), "ranges")
        steady.append(label + [span(a), span(b), change(a["median"], b["median"]),
                               change(d["median"], c["median"]), f"{100*(b['median']/a['median']-1):+.2f}%"])
        setup.append(label + [change(x[k], y[k]) for k in ("read", "bind", "first") for x, y in ((a, b), (d, c))])

    print("""# Slot 27 · Managed allocation and value ownership

**The runtime reduced allocation for the supplementary-character producer and the direct Fold.** At 512 visits, prepared Marks.Latest went from 2,612,160 to 719,536 managed bytes per invocation. Prepared Direct.Run fell from 67,096 to 38,480. The guarded Reuse.Run fallback and checked Fold controls were unchanged after warm-up.

**Detached public char and bit values cost 48 additional bytes per identity call.** This occurred in both engines and both pairs. The int control was unchanged. Admission and publication share one measurement window. The data cannot partition the 48 bytes between the two crossings. The producer result also crosses the char boundary. Its reported change includes that cost.

[Protocol and commands](Protocol.md) · [All counters, plans and checks](slot27.json.gz) · [Exact summary](slot27-summary.json)

## Warm invocation

B means managed bytes allocated on the synchronous caller thread per invocation. Both process pairs had identical medians and ranges for all 18 cases. Brackets show the range when it varied. A single value means every retained batch in both repetitions agreed. Each delta is runtime31A minus stage35b. Negative means fewer bytes. No arm exceeded the predeclared variability thresholds.

For size-dependent cases the input is the visit count. Identity cases use the specified scalar. Marks.Latest uses the ordinary imported Series helper with alternating U+1F686 and U+10437. Direct.Run returns both previous-field-dependent results in a single final Record. Its prepared reduction equals 56 × (visits − 1) B at the two observed sizes. That arithmetic alone cannot identify an allocating type.
""")
    table(["Entry and engine", "Input", "stage35b B", "runtime31A B", "Δ AB", "Δ BA", "Change"], steady)
    print("""## Setup and first-call effects

Each preparation and first call was counted once per cell per process. The first prepared Marks.Latest(17) call went from 87,360 to 59,976 B in AB but from 87,360 to 109,176 B in BA. The increase in BA and the package-read variation make first-use attribution uncertain. Marks binding rose 256 B on all four rows. The guarded prepared Fold added 24 B on first use in both pairs. The first prepared Direct.Run(512) package read added 496 B.

All entries below are signed deltas in bytes. Read covers package deserialization and validation. Bind includes linking and runner construction. First includes lazy initialization. Source compilation, file reading, preboxing, diagnostics and rendering are outside these counters.
""")
    table(["Entry and engine", "Input", "Read AB", "Read BA", "Bind AB", "Bind BA", "First AB", "First BA"], setup)
    print(f"""## Correctness and scope

All eight serialized packages and 200 of 201 deployment files match byte for byte. Only Monad.MapExecution.dll differs. The prior Reuse.Run package retains its Slot 26 pin. Each revision passed 59 correctness cases and 94 short resource refusals, including comparison of debits at refusal. Candidate transfer and carrier eligibility changed only on the expected paths. Public char and bit identity outputs previously shared the input box. On the candidate the input and successive returned boxes were distinct while retaining equal values. Int was already detached.

Both revisions produced U+1F686 after 17 appends and U+10437 after 512. The corresponding logical data charges stayed 3,032 and 1,099,952 B. Direct.Run returned 79,794 and 66,193,641. A divide-by-zero in a second, unselected field still failed on visit four. Work, cursor and application-log digests matched. At 512 visits the logs for Marks.Latest and Reuse.Run cover a capped 4,096-event prefix. The direct Fold log was complete at 3,081 events.

One Apple M4 Pro, macOS 27.2.1, .NET 10.0.16 arm64 JIT, SDK 10.0.302, one advertised processor, tiering off. Four fresh processes ran stage35b, runtime31A, runtime31A, stage35b in order. All 4,968 invocations were checked. The 72 first calls, 216 warm-up batches and 648 retained batches are preserved in order. Only invocation samples after three warm-ups contribute to the steady medians. No elapsed measurements, native target, live heap or peak memory observations. The three changes were evaluated together, so the results describe their combined effect on each case.

## Offline verification

- Admission manifest SHA256 `{PIN}`
- Raw archive SHA256 `{RAW}`
- Summary SHA256 `{SUMMARY}`

Use the original files with the approved external GIVE_LAB_HOLD path set and absent. Set OUT to a fresh private directory. These commands read only the checked-in evidence and sources and require no .NET process.

```sh
set -eu
H=Benchmarks/PortableOwnership
test ! -e "${{GIVE_LAB_HOLD:?}}" || exit 77
python3 -B "$H/audit.py" replay "$H/slot27.json.gz" {RAW} {PIN} > "$OUT/summary.json"
cmp "$OUT/summary.json" "$H/slot27-summary.json"
test ! -e "$GIVE_LAB_HOLD" || exit 77
python3 -B "$H/report.py" > "$OUT/Results.md"
cmp "$OUT/Results.md" "$H/Results.md"
```""")


if __name__ == "__main__":
    main()
