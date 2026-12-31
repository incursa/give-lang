# Calendar on Native AOT · Slot 32

**Decision.** Keep the CIL membership change. The candidate took 13.7% less time per query in this family than the preceding Give build. Its median ratio was 1.0974 to optimized C and 0.6172 to C# Native AOT. Each of the four paired comparisons met both predeclared limits. The result applies to Calendar on the recorded Apple Silicon host. The five-family requirement remains open.

The [compiler](../../Experiments/Library/NumericTarget.Membership.cs) recognizes a short-circuit list of four to sixteen distinct equalities on the same read-only input. It checks that each temporary it removes has no other consumer. An unsigned comparison excludes values outside 0 through 63, including negatives, before a masked shift can produce a false hit. All other schedules keep their previous lowering. The [CIL checks](../../Experiments/PipelineChecks/MembershipCilChecks.cs) cover out-of-range aliases, shared values and faults.

For Calendar this replaces the four comparisons for April, June, September and November. The .38 and .39 linked kernels contained 159 and 146 ARM64 instructions respectively, excluding padding. Conditional branch sites fell from 16 to 13. The changed block ran on 1,818 mixed inputs, including 32 dates rejected at a later check. Both linked callers produced the expected status and result on 6,144 ordered rows. Plan and Wasm bytes matched the previous caller.

## Elapsed time

[Admission](README.md) used 12 untimed processes. The [protocol](Protocol.md) then used 64 timed processes across eight blocks. Each process ran three warm-up and nine measured batches. Each batch repeated 2,048 queries 1,024 times. All 768 batches passed the checksum and allocation checks. No run was discarded or repeated.

The entries below are median nanoseconds per query for each process. The final column divides the slowest process median by the fastest within a row.

| Input | Implementation | B0 | B1 | B2 | B3 | B4 | B5 | B6 | B7 | Max/min |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Valid | Give .38 | 3.1002 | 3.1144 | 3.1089 | 3.1037 | 3.0979 | 3.1426 | 3.1016 | 3.0953 | 1.0153 |
| Valid | Give .39 | 2.6740 | 2.6751 | 2.6765 | 2.6723 | 2.6688 | 2.6815 | 2.6727 | 2.6634 | 1.0068 |
| Valid | C | 2.4991 | 2.5311 | 2.5282 | 2.4595 | 2.5730 | 2.4881 | 2.5477 | 2.5277 | 1.0461 |
| Valid | C# AOT | 4.3400 | 4.3707 | 4.3690 | 4.3550 | 4.3531 | 4.3679 | 4.3349 | 4.3399 | 1.0083 |
| Mixed | Give .38 | 3.1377 | 3.0834 | 3.0722 | 3.0761 | 3.0698 | 3.0644 | 3.0837 | 3.0985 | 1.0239 |
| Mixed | Give .39 | 2.6953 | 2.6744 | 2.6551 | 2.7210 | 2.6762 | 2.6722 | 2.6624 | 2.6575 | 1.0248 |
| Mixed | C | 2.3746 | 2.3599 | 2.3537 | 2.3656 | 2.3208 | 2.3947 | 2.3875 | 2.3732 | 1.0318 |
| Mixed | C# AOT | 4.3765 | 4.3185 | 4.3140 | 4.2785 | 4.3507 | 4.2880 | 4.2662 | 4.3021 | 1.0258 |

Ratios use the concurrent implementations in each block. Each repeat pairs two opposite orders. Valid and mixed carry equal weight in the family result. A smaller value favors the first implementation.

| Time ratio | Input | R1 | R2 | R3 | R4 | Median |
|---|---|---:|---:|---:|---:|---:|
| Give .39 / Give .38 | Valid | 0.860730 | 0.860952 | 0.857379 | 0.861092 | 0.860841 |
| Give .39 / Give .38 | Mixed | 0.863188 | 0.874395 | 0.871910 | 0.860510 | 0.867549 |
| Give .39 / Give .38 | Family | 0.861959 | 0.867674 | 0.864644 | 0.860801 | 0.863302 |
| Give .39 / C | Valid | 1.063448 | 1.072575 | 1.057473 | 1.051360 | 1.060461 |
| Give .39 / C | Mixed | 1.134171 | 1.139156 | 1.134532 | 1.117445 | 1.134351 |
| Give .39 / C | Family | 1.098809 | 1.105865 | 1.096003 | 1.084403 | 1.097406 |
| Give .39 / C# AOT | Valid | 0.614088 | 0.613111 | 0.613500 | 0.615121 | 0.613794 |
| Give .39 / C# AOT | Mixed | 0.617587 | 0.625714 | 0.619161 | 0.620887 | 0.620024 |
| Give .39 / C# AOT | Family | 0.615838 | 0.619412 | 0.616331 | 0.618004 | 0.617167 |
| Give .38 / C | Valid | 1.235508 | 1.245800 | 1.233521 | 1.220964 | 1.234515 |
| Give .38 / C | Mixed | 1.313969 | 1.302821 | 1.301207 | 1.298607 | 1.302014 |
| Give .38 / C | Family | 1.274739 | 1.274311 | 1.267364 | 1.259786 | 1.270837 |
| Give .38 / C# AOT | Valid | 0.713449 | 0.712131 | 0.715572 | 0.714350 | 0.713899 |
| Give .38 / C# AOT | Mixed | 0.715480 | 0.715557 | 0.710120 | 0.721529 | 0.715518 |
| Give .38 / C# AOT | Family | 0.714464 | 0.713844 | 0.712846 | 0.717939 | 0.714154 |

## Launch order and variation

The following medians group blocks by the implementation that ran first. Forward blocks have even indices. Every forward block is followed by its reverse.

| .39 / .38 | .39 first | .38 first | Forward | Reverse |
|---|---:|---:|---:|---:|
| Valid | 0.860687 | 0.861246 | 0.861599 | 0.859706 |
| Mixed | 0.869578 | 0.861618 | 0.863795 | 0.869701 |

The largest block spread was 1.0462× for C on valid dates (rounded up). The host's one-minute load average ranged from 4.368 to 4.575. Neither input changed the direction of the improvement when the order reversed. No family repeat reversed it either.

One C process in valid block 4, position 2 crossed both variability thresholds. Its coefficient of variation was 10.15% and the range was 34.58% of its median. All nine samples remain in the decision. As a sensitivity check, using its fastest sample in place of the median gives a .39 / C family ratio of 1.111970 for that repeat. It remains below 1.25. Both input classes improved against .38 across the four paired repeats independently of the C run.

## Reproduce the calculations

Run `python3 -B Benchmarks/CalendarMembership/replay32.py` from the source root. It checks the [capture](slot32.json.gz) and the [manifest](manifest.json) before recomputing the comparisons, including the sensitivity check. The replay reads the original data and performs no measurements.

This comparison covers warm, scalar Native AOT execution. It does not establish startup time, tail latency, JIT or Wasm performance. In the last complete five-family measurement, one family met the C threshold and four met the C# threshold. A new full comparison is required to update either count.
