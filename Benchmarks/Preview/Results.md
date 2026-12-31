# Give Developer Preview · measured results

The native Period CLI returned its first CSV answer in **13.59 / 17.46 ms at p95** on this Mac. A private change in the 100-entry price book took **23.77 / 24.20 ms at p95** in the compiler and caused **zero unrelated entry rebinds**. These paths have their first baselines here. On workloads already available at the start, the largest consistent gains came from reducing worker interference in parallel search and avoiding per-record scratch allocations. The two original comparisons showed no repeated increase above 10% on the 118 elapsed clocks or in 80 peak memory series. There are still substantial costs in interpretation, launch and some generated programs.

[Rebuild the interactive report](README.md) for all 405 rows, both repetitions, individual observations, distributions, differences in work and underlying [evidence](evidence/). [The predeclared matrix](../../Experiments/DeveloperPreview/Matrix.md) and [protocol](Protocol.md) define what counts.

The [integrated results](Integrated.md) use four later captures through `82371e0` and a separate Period study through `a31816c`. This page retains the original study and its diagnostic probes.

## What the measurements cover

- The starting point was `8c23050fee40cbcdc9744336b7badf5eb8dc5639`. The measured preview was `de28bc609f3a346872147353d97a59aa8643a417`. The driver is in `967042c5b298dd64b119e3baf3441e5b754a1c51`. Later editor, console and code generation changes have separate evidence. None is included in those timings.
- Each pair of values below gives **A / B**. A ran baseline then preview. B ran preview then baseline. The serial campaigns used exact source archives on one Apple M4 Pro with 14 logical CPUs, macOS 27.2.1, SDK 10.0.302 and deployed .NET 10.0.16. StageProbe retained its own .NET 10.0.10 policy. Environment, compiler and input identities accompany the observations. A second run on one machine cannot establish a population effect.
- Times are medians unless a percentile is specified. Each original campaign preserves 860 launches including discarded blocks. The separate resource replay kept nine checked launches per configuration. The report highlights series with sample CV above 10% or range above 25% of the median. A small difference near a cutoff can change classification under ordinary noise. The two runs are shown separately.
- Matching required equal checksums, reference results or typed errors and the same declared work. The dispatch and service checks include reads, ordered publication and the cancellation mix. New applications account for 162 rows. Their absent starting points stay blank. A 10% change in a derived quantity such as utilization has a different meaning from a 10% change in elapsed time.

## Progress toward the [engineering targets](../../NORTH_STAR.md#5-what-good-performance-means)

Each number is the median of eligible case ratios within one family. A ratio above one means Give took more time or used more memory. The report's **Targets** view discloses every member and both ratios. There are only one to three independent families per category. **No 80% portfolio claim is possible** until at least five qualify in that category.

| Family and comparison | Cases | A / B | Limit | Observation |
| --- | ---: | ---: | ---: | --- |
| CPU pair, CIL JIT / C# JIT | 3 | 0.999 / 1.000 | 1.10 | Within in both |
| Period, CIL JIT / C# JIT | 2 | 1.107 / 1.116 | 1.10 | Missed in both |
| Period, Native AOT / C# Native AOT | 2 | 1.103 / 1.102 | 1.10 | Just above in both |
| Period, Native AOT / native C | 2 | 1.248 / 1.242 | 1.25 | Within, valid-only case above 1.25 |
| Period, Wasm / C Wasm on Node | 2 | 1.263 / 1.285 | 1.20 | Missed in both |
| Calendar, guided / C# equal-load p95 | 3 | 1.022 / 1.121 | 1.20 | Within, eight workers above in B |
| Calendar, saturated guided / C# peak RSS | 3 | 1.010 / 1.010 | 1.25 | Within in both |
| PARSEC, cooperative CIL JIT / C# JIT peak RSS | 4 | 1.000 / 1.000 | 1.25 | Within in both |
| Period, deployment / corresponding control peak RSS | 6 | 1.000 / 1.000 | 1.25 | Within in both |

All eleven absolute timing checks passed in both runs. These cover four- and eight-worker speedups for JIT and AOT, first native answer and six editing checks. The two additional language server checks apply the 250 ms diagnostics budget to a valid edit and to recovery. The allocation, CPU, memory and provider observations remain separate from ratios of elapsed time.

### Domain and launch

Each steady case has 2,048 queries. The valid case cost 1.954 / 1.998 ns per generated JIT call versus 1.758 / 1.783 ns in C#. AOT cost 1.964 / 1.971 ns versus 1.767 / 1.783 ns. Mixed failures cost 1.964 / 1.999 ns on JIT and 1.959 / 1.990 ns on AOT. Both generated methods allocated zero managed bytes per call. The cases check empty, touching, invalid and out-of-range intervals.

The numeric lowering still checks each instant's bounds plus the two ordering relations. The handwritten implementation exploits ordering to reduce bounds tests. The next compiler question is whether it can prove the same implication while preserving failure order and the cases that must still be checked. On Wasm the valid case cost 27.76 / 28.44 ns versus 21.67 / 21.39 ns. Both modules use one host crossing per query with four i64 values in, status i32 and payload i64 out, 44 logical bytes total. These results include the Node call boundary. The remaining code and check differences belong to numeric lowering and the Wasm emitter.

The checked and proof-guided scalar interpreters cost 2,046 / 2,070 and 2,606 / 2,621 ns per valid query and allocated 3,839 bytes each. They own field maps, boxed slots, checks and failure handling. The guided variant pays for proof lookups even on this tiny rule. [Scalar execution](../../Experiments/MapExecution/ScalarRunner.cs) is the place to investigate allocation and dispatch. These are interpreter diagnostics, outside the generated-call comparison.

A hundred fresh launches per arm measured first result on a warm filesystem. The native CLI median was 4.94 / 5.04 ms and peak RSS was 6.75 MiB. For 2,048 CSV rows, whole-process times were 6.46 / 6.57 ms native, 27.46 / 25.67 ms JIT, 58.61 / 57.70 ms Wasm and 140.4 / 136.3 ms checked. The managed and Node boots dominate these short jobs. The report separates installed bytes, working memory and the first-response clock.

### Shared calendar

Each paced arm included three fresh processes of 2,048 requests at 1,000/s. Timing starts at the intended send time. At four workers the guided p95 was 396 / 635 µs against C# at 394 / 566 µs. The p99 was 740 / 2,620 µs against 819 / 2,552 µs. Sender delay alone at p95 was 222 / 406 µs versus 222 / 405 µs. Both implementations saw a much slower tail in B. Treat these as end-to-end observations. Do not subtract percentiles to infer service time.

| Four workers | C# host | Checked | Guided |
| --- | ---: | ---: | ---: |
| Paced CPU per process including warm-up, ms | 451 / 527 | 611 / 629 | 558 / 598 |
| Paced peak RSS, MiB | 71.17 / 71.09 | 72.11 / 72.03 | 72.34 / 72.55 |
| Saturated requests/s, thousands | 394 / 466 | 193 / 210 | 267 / 284 |

The nine measured saturated batches per arm each completed 8,192 requests, including 512 cancellations, 1,536 contract failures, 3,584 ordered publications and zero optional header reads. Increasing worker count to eight did not guarantee higher throughput. A single calendar resource serializes its writers. At eight workers the guided p95 ratio reached 1.243 in B. In a separate direct approved booking the guided interpreter cost 4.96 / 4.84 µs and 8,128 bytes, compared with 0.353 / 0.358 µs and 736 bytes in the handwritten control. The checked entry path used 8.42 / 8.49 µs. The retained entry evaluator owns call state and allocation. Admission, framing and resource arbitration add cost to all three deployments. No generated service is claimed.

### Search, demand and editing

In N12 at depth three, JIT search accelerated 3.54 / 3.50× at four workers and 6.29 / 6.26× at eight. Native AOT reached 3.89 / 3.88× and 7.56 / 7.53×. At eight workers the JIT search region took 0.612 / 0.610× the starting time, AOT 0.500 / 0.517×. [Worker-local buffers](../../Experiments/Runtime/) keep mutable prefix state separate. The estimated serial fraction comes from region speedup. Process utilization includes startup and all other work.

| Eight workers | Process CPU, ms | Effective cores | Utilization | Peak RSS, MiB | Estimated serial fraction |
| --- | ---: | ---: | ---: | ---: | ---: |
| JIT | 245.1 / 243.5 | 3.72 / 3.70 | 46.5 / 46.2% | 47.33 / 47.33 | 3.89 / 3.97% |
| AOT | 213.2 / 213.0 | 6.10 / 6.16 | 76.3 / 77.0% | 10.17 / 10.09 | 0.83 / 0.89% |

At both worker limits and all three input lengths, the first ten survivors required **11 decoded records, 77 logical bytes and one 16 KiB stream read**. A malformed record at byte 77 was dormant for that prefix and failed the full scan. With 4,194,304 records the full scan's peak bytes awaiting decode were bounded by 1 MiB at one worker and 4 MiB at four, with a separate shared scratch block. Full one-worker peak RSS was 63.17 / 63.16 MiB and cumulative allocation 30.29 MiB. The 262,144-row 90% full integer stage in the interpreter took 0.725 / 0.698× the starting time after [bounded scratch reuse](../../Experiments/MapExecution/). These counts cover bytes returned to the process. OS caching is outside the observation.

The [100,000-line tariff project](Project/) spans 50 files, 800 retained bodies, 74,850 slots and 100 independent entries. The largest body has 120 slots. A private edit reused 799 plans and refreshed four entry summaries. A clean rebuild agreed byte for byte. The following p95 figures each use 100 observations. The portable package has no native linking phase.

| Operation | A / B, ms | Target, ms |
| --- | ---: | ---: |
| Cold source reads through verified model | 864.65 / 331.59 | 10,000 |
| Cold serialization alone | 1,333 / 510 | Separate |
| Private incremental compiler edit | 23.77 / 24.20 | 1,000 |
| Live valid edit | 32.73 / 28.60 | 250 |
| Diagnostics after invalid edit | 18.19 / 23.23 | 250 |
| Repair | 16.76 / 15.26 | 250 |
| Cross-file completion | 0.246 / 0.173 | 100 |

## Regression review and remaining gaps

The 243 rows with a starting point yield 559 deployment comparisons, including controls and derived metrics. In A, none of the original 118 elapsed comparisons exceeded the starting median by 10%. In B, ten did. None repeated. One short stage timer outside those clocks rose in both comparisons. The full empty integer stage went from 145.5 to 166 ns and 146 to 167 ns on 12 observations per campaign, with CV between 96% and 135%. [Batched replay](empty_stage.py) linked the same plan and original binaries across 36 fresh processes. Each measured nine batches of 65,536 calls after four discarded batches. Generated images were byte-identical and allocated 464 bytes per call. The medians of per-process medians were 122.061 → 121.716 ns and 120.745 → 121.931 ns. The slowdown did not reproduce.

### External gaps above 2×

These are comparisons with other implementations. They include different startup, providers, partitioning or input handling. Even where work matches, an external gap alone cannot show a regression since the starting revision.

| Workload | What the controls show | Owner and next investigation |
| --- | --- | --- |
| PARSEC | JIT launch through exit reached 2.7–4.5× native on simdev and about 2.9× on eight-worker mixed. The same cooperative C# host took 74.14 / 73.06 ms vs CIL 73.45 / 74.53 ms on eight-worker simdev. AOT took 16.98 / 16.43 ms vs native 16.90 / 16.63 ms. | The deployment and first-use path accounts for much of this difference. Investigate worker startup and the provider queues before changing the tag rule. |
| N-Queens | The N10 JIT region took 2.1–4.2× BOTS and its process took 4.8–6.1×. Two-worker N10 search fell from 9.66 / 8.64 ms JIT to 2.99 / 2.88 ms AOT. N12 scales much better with more work per worker. | Separate JIT initialization and small-search scheduling overhead. BOTS and Give split the tree differently. |
| jq | Generated Take(10) took 2.37 / 2.22× on AOT and 9.25 / 9.53× on JIT. This harness loads the file before reducing it. The interpreter took about 12–25× on short, empty and prefix jobs. Even an empty input pays the interpreter setup cost. The full generated scan was faster than jq with a different parser. | Stream host and launch. Prefer the bounded reader for early stop. Use the stage-only clocks to investigate execution cost separately from parsing. |
| ripgrep and fclones | Marker search JIT took 3.7–5.0× ripgrep. Its direct C# control already used 33–36 ms of the 39–41 ms process. AOT was 10–12 ms. Small grouping JIT took 2.07 / 2.03× fclones while AOT took 10–11 ms vs 37 ms. Larger inputs did not repeat the gap. | Deployment and file providers. Keep block reads, digest calls and traversal policies visible. Neither external tool uses the same host. |
| UTS | JIT and AOT both took about 2.3× the native traversal. [Replacing only the emitted branch with C#](diagnose.py) changed T1 and T3 process medians by at most 5.2% with identical trees and checksums. | The managed traversal, explicit stack, hashing, draws and tag checks remain. This experiment cannot assign the gap to one of them. Investigate these with the same tree oracle. |
| Dense | For 65,536 pairs, JIT took 12.52 / 12.29× C++ and AOT 5.90 / 5.68×. On one pair AOT took 5.15 / 5.54 ms versus 3.56 / 3.27 ms. At 4,194,304 pairs on the same executables, AOT took 1,008 / 998 ms, JIT 947 / 930 ms and C++ 53.78 / 54.06 ms. | Startup cannot account for the large-input cost. The older wrapping integer backend emitted a lazy frame with per-slot getters for a 130-step expression. This led to a separate compiler experiment below. |

**Memory.** Small standalone processes carry very different runtime footprints. For example, the single-worker N12 control used about 1.9 MiB versus 9.9 MiB AOT and 47 MiB JIT. UTS T1 used 1.77, 7.28 and 44 MiB respectively. The JIT to native peak RSS ratio also exceeded two for the PARSEC, gray-frame, jq, Dense, grouping and marker processes. AOT still exceeded two for some small PARSEC, jq, Dense and search cases. The [process replay](resources.py) measures framework, host, provider and live workload memory together. Compare like hosts for the RSS target. Measure retained state separately before attributing any excess to the graph.

**Other exclusions.** FFmpeg reads raw gray frames with its own demux and metadata work. DuckDB executes its own aggregation plan. Ninja histories check actions, order and partial or grouped publication against each tool's rules. Their clocks cannot represent equivalent Give operations. C# fused loops and Rust/Rayon runs vary dispatch and fusion. They remain controls. Only the numeric application has matching compiled Wasm calls and process comparisons. The independent JS evaluator supplies semantic checks beyond that subset. No arbitrary host effects, controller, full-service AOT, Wasm service or native editor are inferred from numeric results. A blank cell identifies an absent or inapplicable deployment.

## Dense and the CIL cutoff

The first [Dense export](../Native/Rules.msf) is a shared expression with 130 slots. Its 16 polynomial rounds have 48 constants, 32 multiplications, 32 additions, 16 subtractions and two parameters. Counting every use recursively as a new expression would give 917,491 occurrences. This is a code expansion estimate. The old executable never materialized that tree.

The [verified computation model](../../Experiments/Computation/Plan.cs) allows 256 slots. In `de28bc6` the [integer CIL emitter](../../Experiments/Library/Cil.Integer.cs) used one 32-bit set to remember previously generated locals and capped the expanded expression cost at 64. Either cutoff selected the [general emitter](../../Experiments/Library/Cil.cs). It generated 130 getters and a per-call value-type frame with 130 integer fields and 128 completion flags. Each non-argument getter checked its flag and saved its answer. This avoids repeated work and permits lazy failures and effects. It also puts bookkeeping around very cheap instructions. It requires neither graph interpretation nor a heap object for the frame.

The new case emits one method for verified straight-line, total wrapping integer expressions. A shared operation is stored in a local on its first demand. Unused calculations produce no IL. The 256-slot limit, both conditional expansion limits and the independent checked Give numeric profile stay in force. No change to the computation model or to the arithmetic contract was needed.

**Separate retest.** [The follow-up](retest_dense.py) changes the emitted DLL in the JIT deployment and relinks the same AOT project. The plan, API, runtime library and input bytes matched. The later revision is `9a1694fb9fb52355dc7dfbd3e2010707e934e498`. All 300 launches, including warm-ups, produced the expected row count and digest. The table reports whole-process medians in milliseconds, nine timed observations per cell per run.

| Pairs | Native C++ | JIT, original | JIT, later | AOT, original | AOT, later |
| ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 2.96 / 2.83 | 28.22 / 28.59 | 22.22 / 22.49 | 4.46 / 4.35 | 4.68 / 4.82 |
| 65,536 | 3.58 / 3.27 | 42.35 / 42.98 | 23.16 / 23.36 | 19.41 / 20.05 | 5.51 / 5.08 |
| 4,194,304 | 50.20 / 50.17 | 904.53 / 905.47 | 73.14 / 73.20 | 975.64 / 980.89 | 52.78 / 53.43 |

The largest batch ran **12.4× faster on JIT and 18.4× faster on AOT**. Elapsed CV was 0.3–3.2% across the large-input arms. JIT CPU dropped from 901 / 902 to 70 / 71 ms, AOT from 973 / 978 to 51 / 51 ms. Peak RSS stayed close to 71 MiB JIT and 39 MiB AOT. The whole five-export DLL fell from 15,872 to 4,608 bytes. The later large-input AOT process cost 1.05 / 1.06× the C++ control. These are observations about one polynomial, deployment and file size. The 65,536-input JIT launch still took more than six times the C++ process. The one-pair AOT median **increased** by 4.9% / 10.9% with high variation in A. Neither elapsed time, CPU nor RSS exceeded the prior result by 10% twice at any size.

See **Dense follow-up** in the [offline report](README.md) for samples, equivalent work and deployment identities. [Regression checks](../../Experiments/Library/CilTests.cs) isolate the 32-to-33-slot boundary with expanded costs 61 and 63 and exercise the full 256-slot limit. The later revision is excluded from the original target calculations.

**One-pair retest.** With four pairs excluded and 100 alternating pairs per run on the same Native AOT executables, launch-to-exit medians were **3.669 → 3.671 ms** in A and **3.586 → 3.559 ms** in B. The p95 values were 4.461 → 4.086 and 3.996 → 4.014 ms. CPU medians changed by less than 1% and peak RSS medians by less than 0.05 MiB. All 416 launched processes, including warm-ups, returned the expected row count and digest. The small-input slowdown did not repeat. The [protocol](Protocol.md#one-pair-native-aot-retest) and **1 pair** selection keep this follow-up separate from the shorter observations above.

## Historical survey

In the [public subset of the older survey](Protocol.md#broader-historical-survey), **no median time or memory increase exceeded 10% in both orders**. Four clean copies at `8c23050` and `de28bc6` each ran 9,000 compiler edits. An earlier preview run overlapped another experiment during its compiler phase. We repeated that entire run under the timing lock and excluded the original.

The [public copies](evidence/survey/) exclude Task Bench. Each retains 52 command records, three summary-only text reports and 585 series across 26 families. Of those, 426 qualify for same-deployment comparison. The remaining 159 have descriptive clocks or incompatible work boundaries and receive no percentage verdict.

| Historical classification | A | B |
| --- | ---: | ---: |
| Within 10% | 326 | 374 |
| Possible improvement | 49 | 20 |
| Possible regression | 1 | 0 |
| Rerun needed because of dispersion or overlap | 50 | 32 |
| Descriptive | 159 | 159 |

Fourteen series qualified as possible improvements in both runs, thirteen from the interpreted record stage. The ten-percent increase screen also examines the eligible series marked for rerun. A screen is a reason to investigate. These independent short runs contribute no new votes to the engineering targets.

**Warm frame scan.** Six iterations in one process went from 1.370 → 1.598 ms in A and 1.372 → 1.373 ms in B. Across captures the input bytes, emitted pipeline bytes and 42 output pairs matched. The deployed hosts were independently built. We [repeated the scan and copies](Protocol.md#scan-and-copy-retest) in 17 fresh processes per arm for each operation. The table gives medians of the process medians with the starting revision on the left in both columns.

| Same operation | A | B |
| --- | ---: | ---: |
| Frame scan, ms | 1.360 → 1.371 | 1.366 → 1.361 |
| Private copy, 4 KiB, ns | 116.41 → 117.82 | 116.68 → 116.09 |
| Private copy, 96 KiB, µs | 8.146 → 8.418 | 8.074 → 8.194 |
| Private copy, 1 MiB, µs | 68.490 → 67.063 | 76.682 → 77.880 |

The slower scan times occurred with both revisions. Seven of 34 baseline processes and eight of 34 preview processes had a median above 1.5 ms. Each measured iteration allocated exactly 3,760 bytes. This test cannot attribute the process variation to a specific cause.

**Private copy.** The initial 1 MiB clock timed one copy per observation. Its median rose from 26.5 to 91.2 µs in A and fell from 49.0 to 19.9 µs in B. The 4 KiB copy was 12.4% slower in A and 6.2% faster in B. Each longer retest block made 16 times as many calls, using one host binary with each arm's original runtime. Each full snapshot had the expected digest and distinct array identity. Single-call and median allocations were the array length plus 24 bytes in all arms. Of 1,836 measured blocks, 130 recorded up to 8,144 additional thread-allocation bytes. All 130 also recorded at least two generation 2 collections. No extra bytes were subtracted. The largest median time increase across the longer blocks was 3.35%.

Open **Historical survey** in the [offline report](README.md) to filter by study, inspect the four original sample series, display the fresh-process retests or export the selected comparisons.
