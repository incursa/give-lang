# Cooperative rolling checks

From the repository root with the .NET 10 SDK and a POSIX shell, run

```sh
sh Benchmarks/CooperativeChecks/run.sh --check
sh Benchmarks/CooperativeChecks/run.sh > tmp/cooperative.json
```

The first command runs correctness checks. Omitting `--check` also measures generated workloads. The wrapper builds against the local runtime with two build jobs, an empty package feed and outputs under `tmp/cooperative-checks`. On other platforms use `dotnet run -c Release --project Benchmarks/CooperativeChecks -- --check`.

## Scheduling rule

Set `StreamOptions.Rolling` and `StreamOptions.Cooperative` to true. With two available lanes the caller owns input, decisions, commits and receipts. One helper consumes queued pure work. When the caller would otherwise sleep, it can take **one** queued projection or transform, then check the ordered head again. No additional worker credit is claimed. Existing adaptive eligibility still applies when Adaptive is enabled.

Both consumers remove jobs under the same queue lock. The caller performs the kernel outside the lock, retaining the same slot, byte reservation and stop checks. The worker publishes its completed slot before signaling. Multiple completions can share one pending wake-up because the caller clears the notification flag before rescanning slot states. Faults and cancellation signal directly. All admitted callbacks must return before teardown can finish.

On successful runs, InlineKernels counts work performed on the caller, including work recovered from the queue. DispatchedKernels counts work performed by helpers. Their sum is the number of projections plus selected transforms. Queued counts helper tasks. PeakWorkers measures active kernels. It does not count time spent in the ordered callbacks.

## Checks

- A two-item ring holds projection 0 on the only helper. The coordinator must perform projection 1 while item 0 is still held. Separate cases return successfully, throw a caller fault and request cancellation. The test checks ordered drain, original exception or token, last receipt and permit reuse.
- Forty-eight runs of 251 generated items vary worker limits from 2 through 4, ring widths from 1 through 8, byte credit and four skip patterns. The sink verifies each ordinal, tag and payload. The aggregate counters and bounds must match.
- The watchdog detects stalls. No speed threshold is asserted. Forced rendezvous is a test device. Real kernels should terminate independently. A long kernel taken by the caller can delay the next ordered action. Fairness, prompt preemption and overlap on every input are outside this policy.

## Reading the measurements

Each row covers one in-memory stream of 96 four-byte items with a 12-item ring. Every item is projected, every third item skips the transform, and the other 64 run either zero or 120,000 unsigned xorshift rounds. Results and order are checked against a direct calculation. Two warmups precede seven samples with fixed variant order. The JSON includes stopwatch frequency, elapsed ticks, caller kernel counts, wait ticks and peak active kernels per sample. Median time is in microseconds per stream.

This is synthetic C# runtime work. Timings include the ring, callback checks, pool dispatch and drain. They exclude data generation, reference computation, compilation and process startup. The workload contains no source-language compiler, file processing, hashes or compression. Tiny callbacks can cost more to coordinate than to execute on one lane. Use application measurements before choosing the policy for a production workload.
