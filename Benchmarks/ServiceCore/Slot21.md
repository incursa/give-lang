# Slot 21 · Integrated Quote with a closed arithmetic read

[Protocol](Protocol.md) · [Methods and controls](../ServiceClosed/README.md) · [Retained CIL](retained.txt) · [Archive](slot21.json.gz)

**Closing Rate reduced time on all 24 completed pairs.** The median change was −22.65% on JIT and −19.01% on Native AOT. Holding authorization reduced that advantage to 3.35% and 8.50% respectively. Denial favored bound on JIT. On AOT, denial split six pairs each way and the order groups disagreed.

## Primary comparison

Both exports reside in the same DLL. The open arm passes the same pure Rate as a delegate returning a completed task. The bound entry takes only authorization and publication providers. Denied requests execute neither Rate nor publication. Held waits for authorization, unlike earlier Quote runs that held Lookup. Do not pool the two experiments.

Each estimate pairs the two process medians of batch means in each of 12 blocks. Brackets show positions 3 and 10 of the sorted paired estimates. Negative means less time or allocation for bound.

| Case | Target | Bound vs open | Odd / even | CPU change | Managed B delta | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| Denied | JIT | -7.55% [-8.03%, -5.61%] | -7.35% / -7.72% | -7.18% [-7.99%, -6.68%] | +0.000 | faster |
| Denied | AOT | +0.27% [-2.06%, +2.57%] | +1.26% / -1.02% | +0.37% [-0.94%, +2.98%] | +0.000 | — |
| Ready | JIT | -22.65% [-24.49%, -20.53%] | -21.61% / -22.72% | -23.83% [-25.33%, -22.52%] | -71.930 | faster |
| Ready | AOT | -19.01% [-21.12%, -12.48%] | -16.95% / -20.05% | -20.52% [-21.47%, -18.76%] | -71.930 | faster |
| Held | JIT | -3.35% [-4.49%, -2.88%] | -3.38% / -3.17% | -4.49% [-7.92%, -3.90%] | -79.930 | — |
| Held | AOT | -8.50% [-9.86%, -5.88%] | -9.23% / -8.16% | -8.36% [-9.97%, -5.71%] | -79.930 | faster |

## Batch time in ns per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 50.26 | 25.04 | 23.14 | 12.11 | 43.85 | 38.64 |
| Denied | AOT | 31.74 | 26.60 | 26.67 | 13.39 | 25.59 | 26.01 |
| Ready | JIT | 87.60 | 59.88 | 45.90 | 26.94 | 67.51 | 75.80 |
| Ready | AOT | 66.25 | 58.63 | 47.47 | 24.19 | 49.37 | 62.59 |
| Held | JIT | 323.40 | 341.97 | 327.55 | 140.40 | 285.98 | 295.55 |
| Held | AOT | 177.33 | 167.36 | 154.24 | 77.20 | 150.69 | 165.27 |

## Managed bytes per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| Denied | AOT | 0.10 | 0.10 | 0.10 | 0.10 | 0.10 | 0.10 |
| Ready | JIT | 215.93 | 215.93 | 144.01 | 144.01 | 144.01 | 215.93 |
| Ready | AOT | 216.03 | 216.03 | 144.10 | 144.10 | 144.10 | 216.03 |
| Held | JIT | 591.93 | 511.93 | 432.01 | 296.01 | 448.01 | 535.93 |
| Held | AOT | 592.03 | 512.03 | 432.10 | 296.10 | 448.10 | 536.03 |

## Process CPU ns per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 50.48 | 25.18 | 23.37 | 12.28 | 44.09 | 38.98 |
| Denied | AOT | 31.99 | 26.71 | 27.01 | 13.53 | 25.79 | 26.34 |
| Ready | JIT | 93.86 | 64.36 | 49.34 | 30.20 | 71.01 | 81.62 |
| Ready | AOT | 69.03 | 62.02 | 49.26 | 27.78 | 50.96 | 66.26 |
| Held | JIT | 327.69 | 349.07 | 333.24 | 147.49 | 293.61 | 300.96 |
| Held | AOT | 180.05 | 170.43 | 156.70 | 79.66 | 153.13 | 167.80 |

## Additional paired time contrasts

**Held JIT remains the weak case.** The open arm was slower than seq in every block, by 6.13% at the median. Binding improved on open in every block but still took 1.57% more time than seq at the median, below the 5% screen. Bound took 14.52% more time than isolated closed C# on JIT. Held AOT took 4.39% more than isolated C# with an interval spanning zero. For both targets held allocation was about 592 B for seq, 512 B open, 432 B bound, 448 B isolated closed C# and 296 B direct C#. In ready both closed paths saved about 72 B against their dynamic counterparts.

C# matched preserves isolation and observer fallback. Dynamic C# has three isolated callbacks. Direct C# omits provider isolation and was faster than bound in every pair. The open and bound Give contrast includes different signatures, task creation and call paths. It cannot isolate the effect of a particular compiler change. Only the counters, artifacts and oracle from the earlier schedule serve as controls. No earlier timings enter this analysis.

| Case | Target | Contrast | Time change | Odd / even | 5% flag |
| --- | --- | --- | ---: | ---: | --- |
| Denied | JIT | open/seq | -50.33% [-51.24%, -49.10%] | -50.61% / -49.55% | faster |
| Denied | JIT | bound/seq | -53.79% [-54.77%, -53.05%] | -54.29% / -53.57% | faster |
| Denied | JIT | matched/dynamic | +13.36% [+10.35%, +16.59%] | +13.73% / +13.36% | slower |
| Denied | JIT | bound/matched | -47.31% [-48.40%, -46.65%] | -47.46% / -47.09% | faster |
| Denied | JIT | bound/direct | +91.15% [+89.14%, +92.36%] | +91.45% / +91.15% | slower |
| Denied | JIT | open/dynamic | -35.55% [-36.76%, -34.62%] | -35.55% / -35.27% | faster |
| Denied | AOT | open/seq | -16.12% [-17.54%, -15.78%] | -16.31% / -16.11% | faster |
| Denied | AOT | bound/seq | -16.88% [-18.54%, -13.74%] | -16.43% / -16.88% | faster |
| Denied | AOT | matched/dynamic | -1.32% [-3.60%, +3.03%] | +0.24% / -2.72% | — |
| Denied | AOT | bound/matched | +4.22% [-0.23%, +7.35%] | +4.73% / +3.74% | — |
| Denied | AOT | bound/direct | +99.32% [+86.18%, +105.79%] | +97.01% / +102.22% | slower |
| Denied | AOT | open/dynamic | +2.28% [+1.16%, +5.78%] | +4.08% / +1.85% | — |
| Ready | JIT | open/seq | -34.66% [-36.16%, -28.14%] | -34.85% / -32.76% | faster |
| Ready | JIT | bound/seq | -47.27% [-52.35%, -45.17%] | -47.21% / -48.48% | faster |
| Ready | JIT | matched/dynamic | -11.64% [-13.90%, -9.27%] | -11.60% / -11.75% | faster |
| Ready | JIT | bound/matched | -31.90% [-34.96%, -29.04%] | -30.54% / -33.10% | faster |
| Ready | JIT | bound/direct | +71.68% [+59.00%, +78.20%] | +71.68% / +69.37% | slower |
| Ready | JIT | open/dynamic | -21.98% [-26.89%, -17.72%] | -24.82% / -20.12% | faster |
| Ready | AOT | open/seq | -11.37% [-12.41%, -8.80%] | -11.84% / -10.62% | faster |
| Ready | AOT | bound/seq | -27.72% [-29.79%, -23.80%] | -25.70% / -28.77% | faster |
| Ready | AOT | matched/dynamic | -20.67% [-23.53%, -19.48%] | -20.43% / -20.82% | faster |
| Ready | AOT | bound/matched | -3.20% [-7.07%, -1.52%] | -3.20% / -3.65% | — |
| Ready | AOT | bound/direct | +91.72% [+84.35%, +110.17%] | +98.79% / +89.87% | slower |
| Ready | AOT | open/dynamic | -5.05% [-8.56%, -3.81%] | -5.01% / -5.89% | faster |
| Held | JIT | open/seq | +6.13% [+3.30%, +7.71%] | +6.12% / +6.13% | slower |
| Held | JIT | bound/seq | +1.57% [+0.27%, +3.35%] | +1.24% / +1.91% | — |
| Held | JIT | matched/dynamic | -2.99% [-4.46%, -1.80%] | -2.99% / -3.34% | — |
| Held | JIT | bound/matched | +14.52% [+13.47%, +16.13%] | +14.34% / +15.31% | slower |
| Held | JIT | bound/direct | +132.00% [+125.85%, +138.08%] | +127.06% / +137.66% | slower |
| Held | JIT | open/dynamic | +15.96% [+13.86%, +16.82%] | +15.40% / +16.33% | slower |
| Held | AOT | open/seq | -5.92% [-6.89%, -4.54%] | -4.93% / -6.21% | faster |
| Held | AOT | bound/seq | -13.03% [-14.49%, -11.81%] | -12.79% / -13.50% | faster |
| Held | AOT | matched/dynamic | -10.09% [-12.05%, -7.70%] | -11.56% / -8.41% | faster |
| Held | AOT | bound/matched | +4.39% [-1.07%, +6.72%] | +5.24% / +0.18% | — |
| Held | AOT | bound/direct | +97.06% [+92.22%, +109.37%] | +99.55% / +97.06% | slower |
| Held | AOT | open/dynamic | +0.96% [-0.63%, +3.26%] | +2.09% / +0.22% | — |

## Host variation

Finder and a brief period of mediaanalysisd activity were reported before launch. Snapshots record aggregate host CPU only. No row can be attributed to either process. The second reading immediately before block 2 was the least idle. For descriptive drift checks only, compare the median of blocks 7–12 against 1–6 per arm. The widest spread was in the direct ready C# control. Treat small differences cautiously, especially the denied AOT reversal. This additional check leaves every predeclared flag unchanged.

| Case | Target | Arm | Second half vs first | Min to max ns | Max / min |
| --- | --- | --- | ---: | ---: | ---: |
| Denied | JIT | seq | +1.09% | 48.44 to 52.08 | 1.075 |
| Denied | JIT | open | -0.16% | 24.63 to 25.42 | 1.032 |
| Denied | JIT | bound | +1.34% | 22.86 to 23.46 | 1.026 |
| Denied | JIT | direct | -0.08% | 12.08 to 13.02 | 1.078 |
| Denied | JIT | matched | +2.27% | 43.25 to 46.27 | 1.070 |
| Denied | JIT | dynamic | -0.93% | 37.87 to 39.67 | 1.047 |
| Denied | AOT | seq | +0.46% | 31.40 to 35.63 | 1.135 |
| Denied | AOT | open | +0.46% | 26.37 to 27.88 | 1.057 |
| Denied | AOT | bound | -0.86% | 26.04 to 27.94 | 1.073 |
| Denied | AOT | direct | -3.20% | 12.50 to 14.48 | 1.159 |
| Denied | AOT | matched | -0.56% | 24.79 to 26.87 | 1.084 |
| Denied | AOT | dynamic | +2.30% | 24.85 to 26.92 | 1.083 |
| Ready | JIT | seq | -1.33% | 84.86 to 96.52 | 1.138 |
| Ready | JIT | open | +0.03% | 55.36 to 63.36 | 1.145 |
| Ready | JIT | bound | -1.96% | 42.19 to 48.80 | 1.157 |
| Ready | JIT | direct | +4.54% | 23.23 to 31.18 | 1.342 |
| Ready | JIT | matched | +1.68% | 63.90 to 73.85 | 1.156 |
| Ready | JIT | dynamic | -1.20% | 73.69 to 82.98 | 1.126 |
| Ready | AOT | seq | -2.32% | 63.10 to 69.40 | 1.100 |
| Ready | AOT | open | -1.24% | 56.50 to 65.93 | 1.167 |
| Ready | AOT | bound | -1.81% | 45.34 to 55.55 | 1.225 |
| Ready | AOT | direct | -0.75% | 22.67 to 31.93 | 1.409 |
| Ready | AOT | matched | -5.17% | 46.04 to 54.01 | 1.173 |
| Ready | AOT | dynamic | -1.31% | 60.15 to 66.63 | 1.108 |
| Held | JIT | seq | +0.49% | 319.56 to 331.43 | 1.037 |
| Held | JIT | open | -1.21% | 332.84 to 352.21 | 1.058 |
| Held | JIT | bound | +0.87% | 321.22 to 342.84 | 1.067 |
| Held | JIT | direct | -0.76% | 138.19 to 147.87 | 1.070 |
| Held | JIT | matched | +0.80% | 281.21 to 295.18 | 1.050 |
| Held | JIT | dynamic | -0.87% | 290.22 to 301.10 | 1.037 |
| Held | AOT | seq | -0.08% | 174.04 to 181.22 | 1.041 |
| Held | AOT | open | -1.51% | 163.46 to 179.27 | 1.097 |
| Held | AOT | bound | +0.19% | 151.42 to 158.20 | 1.045 |
| Held | AOT | direct | -0.67% | 72.84 to 83.65 | 1.148 |
| Held | AOT | matched | +0.66% | 144.75 to 154.69 | 1.069 |
| Held | AOT | dynamic | -0.26% | 163.02 to 170.20 | 1.044 |

## Scope and replay

All 486 controls, 36 traversals and 432 serial launches passed. The 6,912 measured batches include 56,623,104 requests. Each traversal verifies the observable work and result digest. The oracle counts 2,048 potential Rate evaluations when granted and none on denial. Only the extra untimed open probes count actual delegate invocations.

Apple M4 Pro, .NET 10.0.16, SDK 10.0.302, one logical processor and tiering disabled. Second CPU readings around the blocks ranged from 50.77% to 73.24% idle with median 70.11%. No filtering or retries. Intervals are exploratory without correction for multiple comparisons. Empty clocks and individual durations are quantized. No tail or customer workload inference.

Manifest SHA-256 65087ccbe6d371c11f4e8082e3c752820460009eacc96167768c953a6111d422. Bundle SHA-256 1bd91749538f04699cc9b1d58fd83b8d05ccc1f7c86ab4f7fc333e7ea8300b2d. Replay retains all per-block estimates, ranges, order groups, first traversals, CPU and allocation contrasts.

~~~sh
dir=Benchmarks/ServiceCore
python3 -B "$dir/slot21.py"
python3 -B "$dir/core.py" --replay "$dir/slot21.json.gz" --sha256 1bd91749538f04699cc9b1d58fd83b8d05ccc1f7c86ab4f7fc333e7ea8300b2d
~~~
