# Slot 26 · Prepared portable state

## Question and bounds

For the same serialized Give entry and owned integer argument, how many managed bytes does a warmed invocation allocate on stage27 and phase29? Compare each runner only against its earlier revision. These are .NET portable EntryRunner calls on JIT. No generated code target, other language, unrelated service, startup or process score is involved. The two source trees include other changes too. The experiment tests release assemblies with disjoint controls, without attributing every byte to one source edit.

The [scorecard](../Scorecard/README.md) has no matched Growth or record Fold series. The nearest published method is [Preview service attribution](../Preview/Protocol.md), item 7 and [its host](../Preview/Service/Profile.cs). The [integer-column controls](../../Experiments/LinearColumnChecks/README.md) describe deterministic column capacities and logical work. Those quantities exclude other per-entry managed storage.

## Workloads fixed before allocation sampling

For each entry run sizes 17 and 512 separately. At each size the source loop or Fold visits exactly n elements. Separately check zero, one, two, repeated and descending invocations. The two main rows are the first two below. Controls do not contribute a vote to either one.

| Entry | Work and independent expected answer | Expected prepared path |
| --- | --- | --- |
| Growth.Newest | Original Series and Growth sources, multiply each zero-based position by three, read the last value or −1 | Single-use imported update changes from ordinary to eligible |
| Reuse.Run | Strict two-field Fold adapted from FoldReuseChecks. Keep prior on even visits. On odd visits increment first and set prior to old first plus ten. Return 100 × first + prior | No column loop. Only prepared Fold may reuse step cells and two alternating record buffers |
| Growth.Size | Original direct integer append. Return n | Eligible on both |
| Shared.Newest | Append three times the old count using the same imported Push. Same answer as Growth.Newest | Second read of state blocks transfer on both |

Require exact entry wire identity across builds and round trips. Reject any mismatch in the same case's value, logical work, peak reservation, output bytes, short quota refusals, cursor observations or application recording digest. Verify direct call limits for Fold separately from ordinary loop limits. Only count a column eligibility match in a cold reflection diagnostic. A debugger is forbidden. Application logs have a 4,096-event cap and preserve only their prefix when truncated. An iteration observer forces ordinary loop behavior. A strict Fold uses its own source and call limits and has no ordinary cursor events.

## Untimed allocation method

Use the pinned offline feed, .NET 10.0.16 self-contained osx-arm64, one advertised execution processor and tiering off. Run two fresh pairs, stage27 then phase29 and the reverse. Prepare and check each build independently, then use the same prechecked stage27 bytes for both allocation processes. The host executable and managed driver must match. For each mode use a new retained runner and a preboxed argument outside the invocation counters. Count package read, link plus runner construction, and first invocation including any lazy preparation separately. They are single diagnostics sensitive to process initialization. Source compilation, file read, diagnostics and rendering are excluded.

Use the Preview current-thread allocation counter and three warm-up batches plus nine reported batches. Bound the workload to eight calls per batch at 17 and one at 512 to keep the quadratic ordinary path small. All answers are checked. Retain all twelve raw counter deltas, summarize the last nine in bytes per invocation for each process, and report the two within-pair deltas independently. Include unmetered RunChecked as a separate engine control. Do not subtract it, pool sizes or count a checked meter as physical storage. No clock is sampled.

## Proposed later elapsed experiment

Requires a new explicit timing grant and reviewed timed driver. Keep all eight cells, unmetered prepared and checked separate. Use twelve fresh paired blocks, sixteen cells per block, 384 serial launches. Shuffle cells with Python Random(3126) on odd blocks, control first, then reverse the entire preceding block on even blocks. Use the same fixed invocation counts, first call separate, three warm-up and nine elapsed batches per launch. Each block compares per-process median batch means within one size and engine. Report paired median, range, sorted positions 3 and 10, odd/even direction, and all results including possible slowdowns and noisy controls. Investigate an increase above 10% repeated in both order strata per NORTH_STAR. Require repeated matched evidence before a regression claim. No tail or portfolio inference. Keep allocation probes out of those clocks. Estimate 2–5 reserved minutes, subject to host load. This preflight offers no measurement command for time.

## Local reproduction

Use private trees only. Set GIVE_LAB_HOLD to the approved absolute external reservation path. Stop if it exists. Use SDK 10.0.302 and Python 3.14.2. Under a new absolute W put base.tar from git archive of b100aebbecf4087dd3efb3c330590678d808e6d5, stage27.patch, phase28.patch, phase29.patch and a feed directory matching Benchmarks/ScoreCapture/packages.json. The admission tool pins those inputs. Use git apply --check --whitespace=error and git apply --whitespace=error for each patch.

* Extract base.tar into W/src and apply stage27.patch. Verify tree efd2d4c7bc074b4700d2cf93c9f60330e0572745.
* Copy that tree to W/phase29 and apply phase28.patch followed by phase29.patch there. Verify tree ed7e8ad253809e8c25b1a46a7f75de4237abe8e3.
* Apply the isolated benchmark patch in W/phase29 only. With a fresh output location, run the following outside any reservation. The shared driver references the two source trees in separate managed builds. The script uses the offline feed and no Native AOT build.

```sh
cd "$W/phase29"
test ! -e "${GIVE_LAB_HOLD:?}" || exit 77
sh Benchmarks/PortableTransfer/run.sh "$W" > "$W/allocation.json"
```

The resulting W/allocation.json.gz contains exact plan bytes, input and dependency hashes, per-case checks, allocation samples, setup counters and host identifiers. It is a new observation. Archive digests can differ with output paths, binary metadata and allocation variation. For the original observations use the replay command in Results.md. Run the replay before editing any original source in this directory.
