# Give Preview · integrated measurements

The later compiler answered the same 2,048 Period queries in **12–16% less time per call** on JIT and Native AOT. The native CLI returned its first answer at p95 in **5.10 / 5.34 ms**. The earlier full release comparison also passed all 11 absolute targets twice. Its service latency results split across runs. These are observations on one Apple M4 Pro. A faster kernel does not guarantee a faster service.

[Rebuild the reports](README.md#rebuild-the-report-offline) from the [four full runs and two follow-ups](release-evidence/). Ratios divide elapsed time or memory by the reference value. Lower is better. Each pair gives A / B. A ran the older version first. B ran the newer version first. Medians use the unrounded observations. A tilde in the scorecard flags sample CV above 10% or range above 25% of the median.

## Which revision answers which question?

| Question | Revisions and evidence |
| --- | --- |
| What changed since the start? | `8c23050fee40cbcdc9744336b7badf5eb8dc5639` to `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d` in `integrated.html`. This includes the straight-line CIL change, language lessons and console work. It predates the conditional and checked emitter changes. The [original comparison](Results.md) through `de28bc6` stays in `give.html`. |
| How much did the checked compiler change Period? | Fresh `82371e0` to `a31816c69d1979dd9f97f5bef69b7f4a972c8f0a` with the [unchanged domain driver](Domain/measure.py). **Period & retests** has its own measurements. Its newer kernel and manifest matched `b43f9c77455ed04cdb80e77116e45f7b960ef5ac` byte for byte. |
| Do other calculations behave similarly? | The [independent comparison](../MatchedDelta/) keeps the same five problems through `b43f9c7`. Its identical-code, proof-only and combined campaigns have fresh controls. The [original experiments](../Matched/) include the native caller analysis. |
| Does this remove every CIL or service bottleneck? | [Conditional CIL](../CilLimits/Results.md), [streams and early exit](../MatchedNext/) and [completed-task service](../MatchedNext/Service/) compare `82371e0` with `324ab827b2affbd22e13cbdd081b362c1d2faa2a`. These are distinct contracts and measurement boundaries. |

## After checked lowering

The [four new Period captures](release-evidence/period.json.gz) used the same `Incursa.Time` package and 77-slot plan (`4b609935…`), the same four signed inputs, two input sets and the same controls. Each set contains 2,048 rows. The mixed set includes 128 contract failures. The hosts verified each status and tick answer before timing and checked totals in every batch. We retained nine measured batches after three warmups per engine. Both checked and proof-guided execution use owned records. Generated .NET code and C# receive arrays. The C implementation uses its own native calling convention. Node crosses the Wasm boundary once per query with 32 argument and 12 result bytes.

| Later build, divided by its contemporary reference | A / B | Limit | Outcome |
| --- | ---: | ---: | --- |
| CIL JIT / C# JIT | 0.955 / 0.965 | 1.10 | Met twice |
| Native AOT / C# AOT | 0.960 / 0.954 | 1.10 | Met twice |
| Native AOT / C | 1.088 / 1.085 | 1.25 | Met twice |
| Wasm / C Wasm | 1.2024 / 1.1684 | 1.20 | Split |
| Peak RSS / matched process | 1.000 / 1.000 | 1.25 | Met twice |

On valid inputs the JIT median fell from 1.934 to 1.673 ns in A and from 1.926 to 1.672 ns in B. On mixed inputs AOT fell from 1.933 to 1.699 ns in A and 1.931 to 1.688 ns in B. Mixed Wasm fell from 27.07 to 25.03 ns in A and 26.90 to 25.61 ns in B. No recorded metric increased by over 10% in either order. The compiler reports four input cells, 11 scratch cells, zero readiness flags, nine branches and eight interval tests. Six explicit contract-failure exits remain. Instruction counts alone cannot explain an elapsed time.

The production CSV trials used 100 measured single-row launches per deployment and nine 2,048-row launches. First result p95 includes launch and a warm filesystem. AOT peak RSS for one row was 6.75 MiB in both later runs. Its self-contained deployment used about 1,142 KiB. The Wasm distribution shrank from 2.51 to 2.17 KiB and depends on the host's Node installation. The [replay](period_pair.py) retains deployment identities, raw samples, allocation boundaries and status totals.

## Full campaign through 82371e0

All four runs used the original [acquisition and verification procedures](Protocol.md) on macOS 27.2.1 arm64, 14 logical processors, .NET SDK 10.0.302 and deployed .NET 10.0.16. StageProbe used .NET 10.0.10. The 3,440 archived lab launches include excluded warmups. The report keeps 405 rows, 243 with starting measurements and 162 first baselines. Of 559 comparable metric and implementation combinations, 35 improved by over 10% twice and four worsened by over 10% twice. These are overlapping clocks and derived metrics. No recurring increase crossed that threshold among the original 118 time comparisons or 80 process peak RSS series.

- **Application cost.** Dense on 65,536 pairs fell from 19.86 to 5.57 ms on AOT in A and from 20.25 to 5.72 ms in B. JIT went from 42.15 to 24.78 ms and from 43.76 to 25.42 ms. Across the 30 comparable launch cases, the median family ratios against the external references were 1.106 / 1.102 for AOT and 2.653 / 2.678 for JIT. This includes runtime launch, I/O and differing host implementations. See the [layer analysis](Results.md#regression-review-and-remaining-gaps) for the parser, scheduling, search and deployment differences.
- **Editing.** On the 100,000-line application the cold frontend through verification took 327.52 / 328.34 ms at p95. A private edit took 22.50 / 20.18 ms, retained 799 bodies and refreshed four summaries with zero unrelated rebinds. Completion p95 was 0.19 / 0.16 ms and diagnostics 16.51 / 15.87 ms.
- **Scaling.** N12 search speedups on four and eight workers were 3.59 / 3.54 and 6.30 / 6.27 for JIT, 3.96 / 3.87 and 7.62 / 7.49 for AOT. Eight-worker AOT process utilization was 74.8% / 77.4%. The estimated serial fraction of the search region was 0.71% / 0.97%. The Scaling view reports process CPU, RSS and the one-worker denominator.
- **Demand.** At 4,194,304 rows the full scan decoded all 29,569,843 bytes. The prefix decoded 11 rows, consuming 77 logical bytes inside a single 16 KiB read. The trailing malformed row stayed dormant in the prefix. Every saturated calendar trial checked 3,584 receipts, 512 cancellations, 1,536 contract failures and zero optional header reads.
- **Deployment.** Native launch to first answer was 5.33 / 4.83 ms at p95. All 11 absolute targets, including edit, launch and scaling, passed twice.

| Full campaign family | A / B | Limit |
| --- | ---: | ---: |
| CPU pair JIT / C# | 1.002 / 1.004 | 1.10 |
| Period JIT / C# | 1.101 / 1.106 | 1.10 |
| Period AOT / C# | 1.097 / 1.098 | 1.10 |
| Period AOT / C | 1.252 / 1.246 | 1.25 |
| Period Wasm / C Wasm | 1.265 / 1.301 | 1.20 |
| Calendar guided latency p95 / C# | 1.257 / 0.973 | 1.20 |
| Calendar peak RSS / C# | 1.010 / 1.008 | 1.25 |
| PARSEC peak RSS / C# | 1.000 / 1.000 | 1.25 |
| Period peak RSS / matched host | 1.000 / 1.001 | 1.25 |

The full campaign has fewer than five qualifying families in each category. **No general portfolio conclusion follows.** The [five-problem campaign](../MatchedDelta/) reached four repeat passes on JIT and AOT against C#, one on AOT against C and five on Wasm against C Wasm. Its separate calendar-minutes program still takes about twice the native C time on mixed input. The generated control flow and the calling convention remain areas to investigate.

### Calendar service

All three worker counts split around the latency limit. At four workers and 1,000 requests/s the guided service took 474 / 479 µs at p95 versus 377 / 492 µs in C#. Guided p99 was 1.48 / 1.37 ms and C# p99 was 0.75 / 2.34 ms. Process CPU including warmup was 537 / 548 ms versus 403 / 502 ms. Saturated throughput was 272k / 261k requests/s versus 444k / 464k. Latency includes sender delay. Scheduling variation can mask the cost of the retained entry interpreter. With framing and queuing removed, one approved call allocated 8,128 B on the guided path against 736 B for the handwritten control.

An independent [sequential quote test](../MatchedNext/Service/) found a different gap. With every provider returning a completed task, the generated async export used **20.30–30.92×** the C# time and 1,859–3,346 B per request. The reference used 13.5–202.5 B. The generated library was identical in both revisions. The wrapper boxes an argument and creates an array. The runtime creates invocation state, slot storage and demand cells. The next diagnostic should separate those costs from actual suspension while checking fault identity, cancellation and publication order. The [stream tests](../MatchedNext/) stayed within 6.2% of C# on the 16 later medians. Those workloads use different execution paths.

### Four supplementary increases

[Longer retests](release-evidence/repeat.json.gz) kept every original observation and used the exact retained inputs and binaries under the shared timing lock. Ratios below compare the newer arm to the older arm of the **same** clock. The external jq program runs no Give code.

| Clock | Initial A / B | Retest A / B |
| --- | ---: | ---: |
| Empty full sum, generated CIL | 1.148 / 1.137 | 0.990 / 0.995 |
| Empty Take(10), interpreted | 1.106 / 1.246 | 1.000 / 0.991 |
| External jq wall, sparse Take(10) | 1.176 / 1.314 | 1.008 / 0.990 |
| External jq CPU, sparse Take(10) | 1.116 / 1.221 | 1.020 / 0.986 |

The initial empty medians ranged from 146 to 208 ns with only 12 samples per arm. The [longer probe](ReleaseStages.cs) checked 36 processes, each with nine timed blocks of 65,536 reductions per case. Generated images were unchanged and allocation stayed at 464 B in CIL and 504 B under interpretation. The external process ran 132 measured times with the same executable, query, input and result. None of the four signals persisted. This comparison cannot identify the cause of individual outliers.
