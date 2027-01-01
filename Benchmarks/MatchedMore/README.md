# Matched provider dependencies and canonical labels

[Authoring findings](Authoring.md) · [Baseline observations](Baseline.md) · [Predeclared protocol](Protocol.md) · [Give exports](Flows.msf) · [C# driver and references](Driver.cs) · [Independent oracle](model.py)

This campaign extends [MatchedNext](../MatchedNext/README.md). It tests a provably sequential chain and two independent reads with the same input population. Canonical labels exercise a synchronous byte snapshot with shared runtime operations. These are local diagnostics with no network, parallel scaling or portfolio claims. The existing authorized quote benchmark remains separate.

## What each case requires

| Export | Required work | Controls |
| --- | --- | --- |
| Directory | Resolve account, fetch shard entry, derive badge. Each step consumes the preceding result. | While the first read is pending only that read may start. A failure in any provider suppresses subsequent work. |
| Balance | Read asset and offset independently, then add. | Both reads must start before releasing the held one, even when the other has already failed. Wait for both and preserve both failures in dependency order. |
| Labels | Snapshot bytes, decode strict UTF-8, split, trim, drop empties, deduplicate, sort ordinally, join and encode into a new snapshot. | Validate exact output on 4,096 repeated or unique multilingual lines, mixed whitespace and empty input. Reject invalid UTF-8 and oversized bytes. |

The two async exports use the same delegates in both implementations. Cached and fresh return the same integer values above the small-task cache range. Fresh calls Task.FromResult on every provider result. Cached and held reuse prebuilt tasks, except the first provider in held, which creates an incomplete TaskCompletionSource for each request. The caller checks admission and releases it immediately. Continuations may resume inline. This measures a controlled suspension boundary and includes the caller's release and validation costs. No deliberate sleep, remote provider or overlap across requests is involved.

Preflight compares every event and result to the Python oracle. In the two-fault Balance tests the physical failure order differs, yet both return first+second after exactly two preceding replies. The right-held probe requires the first provider's immediate fault followed by a second read, then release and a second fault. Pre-cancellation requires zero provider calls. Each timed query checks the same event digest, outcome and work counts without trace formatting. Labels compare all output bytes before timing and digest the result during timing. The driver hashes the still-resident input after all work.

## Reproducing the experiment

Use Python 3.11 or newer for offline replay. The two launch helpers in `../MatchedNext/{run.py,fixtures.py}` are required. Use an empty destination to preserve previous results.

```sh
python3 -B Benchmarks/MatchedMore/results.py --output tmp/matched/more-replay
python3 -B Benchmarks/MatchedMore/test_results.py
```

For new measurements use an osx-arm64 host, SDK 10.0.302 and a local NUGET_PACKAGES cache populated with the .NET 10.0.16 Native AOT and self-contained runtime packs. The build uses only an empty local feed and that cache. Run in a clean checkout, with `before` and `after` pointing to the two source tar archives containing full revision IDs in their global PAX comments. Use a separate scratch checkout for any repeat. The first seven revision digits must be distinct.

```sh
lab=Benchmarks/MatchedMore
for archive in "$before" "$after"; do
    for action in build check measure verify; do
        python3 -B "$lab/capture.py" "$action" "$archive" || exit 1
    done
done
python3 -B "$lab/seal.py" tmp/matched/more-new "$before" "$after"
python3 -B "$lab/results.py" --output tmp/matched/more-summary --archive tmp/matched/more-new
```

Sealing checks all source, harness, deployment and fixture pins, re-emits the library, compares both DLLs and the API manifest byte for byte and archives the compiler inspection. Archived replay checks the evidence digests. Custom bundles require independent provenance. Raw files stay under `tmp/matched/more/<revision>/`, including each process command, start timestamp, stderr, exit code, first query, warmups and measurements. A failed check or incomplete capture blocks publication.

## Reading the JSON

Each `give.matched.more.v1` summary contains checks and deployment rows. Unit is one async request or one complete label traversal. Both fresh-process repeats retain first-query ns separately, nine-batch time and managed allocation ranges and medians, plus flags. The ratio divides Give time by C# time within each repeat, then takes the median of the two ratios. Managed bytes are process-wide differences from GC.GetTotalAllocatedBytes(true), including caller and any concurrent runtime allocations. These are allocation volumes, separate from live memory or peak RSS.

The paired `give.matched.more.delta.v1` comparison preserves both arm medians, each arm's fractional time change and absolute allocation change, the ratio change, deployment file differences and variation flags. The controls flag if C# time moves by more than 10%. First-call time, input creation and startup are excluded. Two sequential revision captures cannot isolate host drift.

The companion `diagnostics.json` checks public graph equivalence, lists the selected CIL strategy and reason for each export and reports matched allocation differences relative to cached tasks. The raw `--bundles` mode omits this companion and accepts custom evidence whose origin must be verified by the caller.
