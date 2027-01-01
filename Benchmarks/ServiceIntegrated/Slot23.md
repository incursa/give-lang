# Slot 23 · Integrated service calls

[Protocol](Protocol.md) · [Ordinary evidence](slot23-ordinary.json.gz) · [Closed evidence](slot23-closed.json.gz)

**All 14 ordinary cases took less median time than signed b100aeb.** Thirteen cleared the 5% screen. The smallest improvement, 0.92%, was Directory with the first read held on JIT. Completed Directory improved 40.43% JIT and 22.97% Native AOT against signed. The discarded single-continuation implementation was outside this run.

**Held Directory on JIT regressed against seq.** Time rose 8.46% [7.70%, 9.46%] despite saving 72 B per request. The slowdown appeared with either build first. Held Quote on JIT also rose 0.86% [0.26%, 2.58%] against seq and saved 80 B. These are different revision comparisons. Neither is a repeatable above-10% regression finding.

**Held Balance remains the largest gap to matched C#.** The integrated implementation took 1.57× JIT and 2.22× Native AOT time and allocated about 1,432 B versus 1,032 B matched and 312 B direct. Investigate the suspension and join costs separately. No individual compiler step can be credited from this combined stack.

## Ordinary workloads

The signed build uses b100aeb. The seq comparison adds the initial sequence change only. Final means the unsigned stage27 integration used here. All three builds were freshly launched under one schedule. Direct C# has weaker failure and isolation behavior. Matched C# preserves the tested provider boundaries. Provider isolation here concerns CLR interoperation.

Values below are medians of 12 process medians of batch means in ns per request. The two C# columns refer to the final caller. Ratios are medians of within-block ratios, which can differ from ratios of medians.

| Work | Signed | Seq | Final | Matched | Direct | Final / matched | Final / direct | Final B / matched B |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Quote skip JIT | 60.79 | 52.83 | 25.67 | 39.38 | 12.90 | 0.651× | 1.998× | 0.00 / 0.00 |
| Quote skip AOT | 40.48 | 31.32 | 26.99 | 26.48 | 13.86 | 1.024× | 1.978× | 0.10 / 0.10 |
| Quote ready JIT | 123.50 | 91.81 | 63.13 | 79.49 | 33.96 | 0.797× | 1.859× | 216.01 / 216.01 |
| Quote ready AOT | 94.51 | 70.17 | 63.44 | 66.67 | 32.37 | 0.955× | 1.932× | 216.10 / 216.10 |
| Quote held JIT | 375.70 | 346.06 | 350.40 | 320.29 | 165.54 | 1.095× | 2.106× | 440.01 / 464.01 |
| Quote held AOT | 197.37 | 184.69 | 171.83 | 167.94 | 84.30 | 1.028× | 2.026× | 440.10 / 464.10 |
| Directory cached JIT | 123.06 | 86.49 | 73.17 | 77.81 | 34.32 | 0.942× | 2.130× | 72.01 / 72.01 |
| Directory cached AOT | 90.53 | 71.60 | 69.68 | 66.85 | 30.71 | 1.043× | 2.277× | 72.10 / 72.10 |
| Directory held JIT | 355.50 | 324.27 | 351.91 | 316.62 | 153.89 | 1.112× | 2.289× | 368.01 / 392.01 |
| Directory held AOT | 193.18 | 181.59 | 174.78 | 174.12 | 81.96 | 0.997× | 2.121× | 368.11 / 392.11 |
| Balance cached JIT | 282.37 | 279.52 | 87.93 | 78.74 | 28.51 | 1.112× | 3.046× | 432.01 / 432.01 |
| Balance cached AOT | 257.88 | 256.93 | 98.01 | 87.25 | 27.79 | 1.125× | 3.546× | 432.10 / 432.10 |
| Balance held JIT | 1314.05 | 1315.43 | 1070.42 | 686.01 | 207.95 | 1.567× | 5.148× | 1432.00 / 1032.00 |
| Balance held AOT | 950.16 | 947.73 | 777.43 | 350.96 | 102.30 | 2.219× | 7.585× | 1432.10 / 1032.10 |

## Comparison with both references

Negative changes favor the numerator on time or bytes. Brackets give positions 3 and 10 among 12 sorted paired estimates. A flag requires at least a 5% median change with an interval excluding parity. First and second order groups here mean the left or right arm launched first in the block. Odd/even alone cannot tell which was first.

| Work | Pair | Paired time change | Faster | Odd / even | Left first / right first | Process CPU change | Δ B | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Quote skip JIT | final-give/signed-give | -57.84% [-58.35%, -57.15%] | 12/12 | -58.13% / -57.41% | -57.41% / -58.13% | -57.56% [-58.13%, -56.95%] | +0.00 | faster |
| Quote skip AOT | final-give/signed-give | -33.09% [-34.21%, -32.15%] | 12/12 | -33.00% / -33.46% | -33.46% / -33.00% | -32.81% [-34.36%, -31.99%] | -0.00 | faster |
| Quote ready JIT | final-give/signed-give | -48.71% [-49.50%, -48.08%] | 12/12 | -49.13% / -48.36% | -48.36% / -49.13% | -47.04% [-47.69%, -46.02%] | +0.00 | faster |
| Quote ready AOT | final-give/signed-give | -32.71% [-33.50%, -31.97%] | 12/12 | -33.49% / -32.40% | -32.40% / -33.49% | -31.41% [-32.76%, -30.52%] | -0.00 | faster |
| Quote held JIT | final-give/signed-give | -6.75% [-8.14%, -5.82%] | 12/12 | -7.65% / -6.50% | -6.50% / -7.65% | -7.08% [-7.95%, -6.12%] | -80.00 | faster |
| Quote held AOT | final-give/signed-give | -11.40% [-14.90%, -10.38%] | 12/12 | -12.02% / -11.40% | -11.40% / -12.02% | -10.91% [-14.51%, -10.14%] | -80.00 | faster |
| Directory cached JIT | final-give/signed-give | -40.43% [-41.67%, -40.12%] | 12/12 | -40.32% / -40.96% | -40.96% / -40.32% | -42.06% [-42.38%, -40.93%] | +0.00 | faster |
| Directory cached AOT | final-give/signed-give | -22.97% [-24.11%, -22.38%] | 12/12 | -22.97% / -23.30% | -23.30% / -22.97% | -22.54% [-24.24%, -20.88%] | -0.00 | faster |
| Directory held JIT | final-give/signed-give | -0.92% [-1.73%, -0.21%] | 10/12 | -0.74% / -1.08% | -1.08% / -0.74% | -1.71% [-2.46%, -0.27%] | -72.00 | — |
| Directory held AOT | final-give/signed-give | -9.71% [-11.12%, -8.20%] | 12/12 | -8.53% / -10.89% | -10.89% / -8.53% | -9.18% [-10.26%, -7.53%] | -72.00 | faster |
| Balance cached JIT | final-give/signed-give | -69.00% [-69.64%, -67.78%] | 12/12 | -69.17% / -68.92% | -68.92% / -69.17% | -66.51% [-67.04%, -65.86%] | -1104.00 | faster |
| Balance cached AOT | final-give/signed-give | -61.77% [-62.38%, -61.34%] | 12/12 | -62.00% / -61.61% | -61.61% / -62.00% | -59.45% [-59.99%, -59.24%] | -1039.99 | faster |
| Balance held JIT | final-give/signed-give | -18.81% [-19.35%, -17.37%] | 12/12 | -18.10% / -18.88% | -18.88% / -18.10% | -18.62% [-19.20%, -17.35%] | -1064.00 | faster |
| Balance held AOT | final-give/signed-give | -18.13% [-19.30%, -16.34%] | 12/12 | -18.13% / -18.08% | -18.08% / -18.13% | -17.98% [-18.54%, -16.10%] | -999.99 | faster |
| Quote skip JIT | final-give/seq-give | -51.34% [-52.02%, -48.90%] | 12/12 | -50.74% / -51.95% | -51.99% / -50.74% | -51.27% [-51.70%, -48.74%] | +0.00 | faster |
| Quote skip AOT | final-give/seq-give | -13.88% [-14.85%, -12.78%] | 12/12 | -13.38% / -14.70% | -14.38% / -13.45% | -13.72% [-14.79%, -12.52%] | +0.00 | faster |
| Quote ready JIT | final-give/seq-give | -31.47% [-32.86%, -29.77%] | 12/12 | -32.08% / -30.77% | -32.06% / -30.96% | -29.62% [-31.03%, -27.78%] | +0.00 | faster |
| Quote ready AOT | final-give/seq-give | -9.50% [-11.07%, -8.47%] | 12/12 | -10.18% / -9.08% | -9.50% / -9.91% | -9.02% [-10.58%, -8.10%] | +0.00 | faster |
| Quote held JIT | final-give/seq-give | +0.86% [+0.26%, +2.58%] | 1/12 | +1.56% / +0.81% | +1.65% / +0.48% | +1.83% [+0.77%, +3.39%] | -80.00 | — |
| Quote held AOT | final-give/seq-give | -6.46% [-8.96%, -4.70%] | 12/12 | -6.12% / -7.12% | -6.46% / -6.45% | -6.25% [-8.48%, -2.30%] | -80.00 | faster |
| Directory cached JIT | final-give/seq-give | -16.04% [-16.73%, -14.86%] | 12/12 | -16.07% / -15.62% | -16.04% / -15.77% | -17.86% [-19.90%, -16.90%] | +0.00 | faster |
| Directory cached AOT | final-give/seq-give | -2.69% [-3.20%, -1.64%] | 12/12 | -2.45% / -2.81% | -2.85% / -2.54% | -2.38% [-3.76%, -0.32%] | +0.00 | — |
| Directory held JIT | final-give/seq-give | +8.46% [+7.70%, +9.46%] | 0/12 | +8.74% / +7.76% | +8.43% / +8.46% | +7.99% [+7.43%, +8.68%] | -72.00 | slower |
| Directory held AOT | final-give/seq-give | -4.17% [-5.66%, -2.42%] | 12/12 | -2.54% / -5.17% | -4.50% / -3.89% | -3.65% [-4.76%, -2.51%] | -72.00 | — |
| Balance cached JIT | final-give/seq-give | -68.66% [-69.58%, -67.97%] | 12/12 | -68.40% / -68.78% | -69.07% / -68.59% | -65.91% [-67.02%, -65.53%] | -1104.00 | faster |
| Balance cached AOT | final-give/seq-give | -61.88% [-62.13%, -60.99%] | 12/12 | -62.00% / -61.56% | -61.97% / -61.55% | -59.60% [-59.85%, -59.08%] | -1039.99 | faster |
| Balance held JIT | final-give/seq-give | -18.39% [-19.71%, -17.84%] | 12/12 | -18.71% / -18.15% | -19.17% / -18.15% | -18.60% [-19.52%, -17.75%] | -1064.00 | faster |
| Balance held AOT | final-give/seq-give | -17.20% [-19.16%, -16.52%] | 12/12 | -17.20% / -17.69% | -18.53% / -16.84% | -17.11% [-19.25%, -16.29%] | -999.99 | faster |

## Closed arithmetic read

This schedule changes Rate to the pure expression 3 × account + 1. It holds authorization instead of Lookup and uses its own control processes. Compare bound and open in the same DLL. Both ready and held favor bound in every pair. Ready saves about 72 B and held saves about 80 B per request. AOT denial is close to parity and reverses by launch order. Held JIT still costs 15.13% more than isolated closed C# and 1.51% more than the dynamic seq service. No earlier timing is pooled here.

| Work | Pair | Paired time change | Faster | Odd / even | Left first / right first | Process CPU change | Δ B | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Denied JIT | bound/open | -7.24% [-8.79%, -6.28%] | 12/12 | -7.47% / -6.88% | -6.69% / -7.47% | -7.62% [-8.54%, -6.11%] | +0.00 | faster |
| Denied AOT | bound/open | -0.33% [-1.29%, +1.12%] | 7/12 | -0.69% / +0.18% | +0.18% / -0.60% | -0.34% [-1.57%, +0.51%] | +0.00 | — |
| Ready JIT | bound/open | -24.58% [-25.53%, -21.99%] | 12/12 | -23.89% / -24.99% | -24.31% / -24.58% | -23.48% [-24.54%, -21.68%] | -71.93 | faster |
| Ready AOT | bound/open | -19.85% [-21.92%, -19.62%] | 12/12 | -19.74% / -21.06% | -21.69% / -19.71% | -20.31% [-21.17%, -19.39%] | -71.93 | faster |
| Held JIT | bound/open | -2.55% [-3.57%, -1.76%] | 12/12 | -2.90% / -2.41% | -2.90% / -2.46% | -2.75% [-4.62%, -1.36%] | -79.93 | — |
| Held AOT | bound/open | -7.43% [-8.47%, -6.93%] | 12/12 | -7.03% / -7.87% | -7.71% / -7.35% | -5.56% [-6.63%, -5.01%] | -79.93 | faster |
| Denied JIT | bound/seq | -54.25% [-55.96%, -53.16%] | 12/12 | -55.19% / -53.80% | -53.74% / -55.00% | -54.02% [-55.74%, -52.99%] | +0.00 | faster |
| Denied AOT | bound/seq | -15.87% [-17.33%, -15.07%] | 12/12 | -16.27% / -15.87% | -15.77% / -15.87% | -15.81% [-17.36%, -15.44%] | +0.00 | faster |
| Ready JIT | bound/seq | -50.06% [-51.20%, -48.90%] | 12/12 | -49.24% / -51.04% | -49.18% / -50.53% | -48.58% [-49.47%, -47.19%] | -71.93 | faster |
| Ready AOT | bound/seq | -28.47% [-30.00%, -26.81%] | 12/12 | -27.44% / -29.09% | -29.13% / -27.03% | -27.70% [-28.58%, -26.91%] | -71.93 | faster |
| Held JIT | bound/seq | +1.51% [+1.01%, +2.10%] | 0/12 | +1.37% / +1.72% | +1.28% / +1.72% | +2.06% [+1.36%, +2.66%] | -159.93 | — |
| Held AOT | bound/seq | -12.08% [-13.16%, -11.33%] | 12/12 | -12.56% / -12.01% | -11.77% / -12.98% | -10.41% [-12.12%, -9.23%] | -159.93 | faster |
| Denied JIT | bound/matched | -48.01% [-48.81%, -47.08%] | 12/12 | -47.28% / -48.40% | -48.59% / -47.67% | -47.79% [-48.67%, -46.45%] | +0.00 | faster |
| Denied AOT | bound/matched | +2.70% [+0.81%, +5.36%] | 2/12 | +2.79% / +2.11% | +2.70% / +2.09% | +2.65% [+0.87%, +4.66%] | +0.00 | — |
| Ready JIT | bound/matched | -33.69% [-34.82%, -31.34%] | 12/12 | -32.45% / -34.06% | -32.91% / -34.21% | -31.24% [-32.16%, -30.33%] | +0.00 | faster |
| Ready AOT | bound/matched | -1.45% [-3.72%, -0.60%] | 12/12 | -0.86% / -1.92% | -1.92% / -0.69% | -2.51% [-3.79%, -1.56%] | +0.00 | — |
| Held JIT | bound/matched | +15.13% [+14.12%, +17.05%] | 0/12 | +15.35% / +15.13% | +15.13% / +15.35% | +13.91% [+13.21%, +15.01%] | -16.00 | slower |
| Held AOT | bound/matched | +4.66% [+3.79%, +6.51%] | 0/12 | +4.18% / +6.42% | +5.24% / +4.14% | +4.47% [+3.39%, +6.80%] | -16.00 | — |

## Controls, variation and limits

No ordinary C# control drift between builds crossed the screen. The largest absolute median change was +4.79% for direct cached Balance AOT, final vs signed. The detailed tables below retain adverse results, differences by order, ranges, all C# controls and the secondary contrasts. The closed C# controls compare different read boundaries. Direct is a lower-work reference throughout.

Apple M4 Pro arm64, macOS 27.2.1, SDK 10.0.302, self-contained .NET 10.0.16. One advertised processor, tiering off. Background desktop activity was reported. Second host readings at block boundaries show aggregate CPU availability and cannot identify interference with a specific row.

| Schedule | First / last process launch, UTC | Idle min / median / max | First / second half medians |
| --- | --- | ---: | ---: |
| ordinary | 2026-12-19T05:34:12.440264+00:00 / 2026-12-19T05:36:49.952025+00:00 | 77.26% / 82.90% / 84.34% | 82.15% / 83.48% |
| closed | 2026-12-19T05:36:57.306557+00:00 / 2026-12-19T05:38:34.726885+00:00 | 72.83% / 82.92% / 87.37% | 82.60% / 83.22% |

Admission verified 2,736 controls and 162 exact 2,048-ID traversals. Each of 1,944 fresh processes checked the first traversal, four warmups, 16 measured batches of 8,192 requests and a separate duration probe. All 31,104 batches were retained. Batch time excludes process startup and first traversal. Managed bytes cover process allocations during the batch. Individual durations and empty clocks are quantized. UTC labels describe launch order only. No tail estimates, fixed-load claims or portfolio inference follow. Intervals are exploratory without multiplicity adjustment.

<details><summary>Absolute time, process CPU, managed bytes and first traversals for every arm</summary>

| Work | Arm | Median ns | Min–max ns | CPU ns | Managed B | First traversal ns/request |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| ordinary Quote skip JIT | signed-direct | 12.81 | 12.66–13.07 | 12.98 | 0.00 | 1111.18 |
| ordinary Quote skip JIT | signed-matched | 39.97 | 38.60–41.08 | 40.30 | 0.00 | 2274.03 |
| ordinary Quote skip JIT | signed-give | 60.79 | 59.27–63.29 | 60.97 | 0.00 | 2171.61 |
| ordinary Quote skip JIT | seq-direct | 12.82 | 12.67–12.95 | 12.99 | 0.00 | 1122.60 |
| ordinary Quote skip JIT | seq-matched | 39.13 | 38.57–40.55 | 39.47 | 0.00 | 2242.78 |
| ordinary Quote skip JIT | seq-give | 52.83 | 49.97–54.49 | 53.08 | 0.00 | 2458.41 |
| ordinary Quote skip JIT | final-direct | 12.90 | 12.65–13.15 | 13.05 | 0.00 | 1127.09 |
| ordinary Quote skip JIT | final-matched | 39.38 | 39.08–40.48 | 39.60 | 0.00 | 2277.76 |
| ordinary Quote skip JIT | final-give | 25.67 | 25.11–27.84 | 25.84 | 0.00 | 2014.04 |
| ordinary Quote skip AOT | signed-direct | 13.84 | 13.31–14.77 | 14.05 | 0.10 | 15.93 |
| ordinary Quote skip AOT | signed-matched | 26.31 | 25.84–27.40 | 26.50 | 0.10 | 30.01 |
| ordinary Quote skip AOT | signed-give | 40.48 | 39.87–40.99 | 40.66 | 0.10 | 42.69 |
| ordinary Quote skip AOT | seq-direct | 13.80 | 13.15–14.52 | 14.06 | 0.10 | 15.79 |
| ordinary Quote skip AOT | seq-matched | 26.35 | 25.83–27.10 | 26.57 | 0.10 | 30.16 |
| ordinary Quote skip AOT | seq-give | 31.32 | 31.17–31.59 | 31.56 | 0.10 | 34.91 |
| ordinary Quote skip AOT | final-direct | 13.86 | 12.89–14.29 | 13.98 | 0.10 | 16.51 |
| ordinary Quote skip AOT | final-matched | 26.48 | 26.00–27.26 | 26.66 | 0.10 | 30.43 |
| ordinary Quote skip AOT | final-give | 26.99 | 26.56–27.69 | 27.26 | 0.10 | 30.88 |
| ordinary Quote ready JIT | signed-direct | 34.29 | 33.07–42.53 | 39.84 | 216.01 | 1241.18 |
| ordinary Quote ready JIT | signed-matched | 80.19 | 77.67–88.13 | 85.98 | 216.01 | 2368.65 |
| ordinary Quote ready JIT | signed-give | 123.50 | 121.74–128.76 | 129.00 | 216.01 | 2353.80 |
| ordinary Quote ready JIT | seq-direct | 33.76 | 33.15–35.54 | 39.24 | 216.01 | 1196.43 |
| ordinary Quote ready JIT | seq-matched | 79.78 | 77.21–83.84 | 85.51 | 216.01 | 2362.58 |
| ordinary Quote ready JIT | seq-give | 91.81 | 89.23–97.35 | 97.50 | 216.01 | 2530.13 |
| ordinary Quote ready JIT | final-direct | 33.96 | 32.71–39.14 | 39.76 | 216.01 | 1194.36 |
| ordinary Quote ready JIT | final-matched | 79.49 | 77.94–86.18 | 85.19 | 216.01 | 2317.38 |
| ordinary Quote ready JIT | final-give | 63.13 | 62.16–65.12 | 68.77 | 216.01 | 2114.48 |
| ordinary Quote ready AOT | signed-direct | 32.58 | 31.57–33.02 | 36.19 | 216.10 | 46.30 |
| ordinary Quote ready AOT | signed-matched | 66.50 | 65.17–67.81 | 69.79 | 216.10 | 82.22 |
| ordinary Quote ready AOT | signed-give | 94.51 | 93.08–96.36 | 97.77 | 216.10 | 108.42 |
| ordinary Quote ready AOT | seq-direct | 32.23 | 31.13–33.64 | 36.16 | 216.10 | 47.68 |
| ordinary Quote ready AOT | seq-matched | 66.39 | 64.87–69.35 | 69.99 | 216.10 | 81.78 |
| ordinary Quote ready AOT | seq-give | 70.17 | 69.06–72.00 | 73.96 | 216.10 | 86.31 |
| ordinary Quote ready AOT | final-direct | 32.37 | 31.49–33.62 | 36.12 | 216.10 | 46.16 |
| ordinary Quote ready AOT | final-matched | 66.67 | 65.21–68.57 | 70.09 | 216.10 | 80.53 |
| ordinary Quote ready AOT | final-give | 63.44 | 61.97–64.63 | 66.96 | 216.10 | 80.16 |
| ordinary Quote held JIT | signed-direct | 166.10 | 162.47–170.48 | 171.15 | 304.01 | 1936.47 |
| ordinary Quote held JIT | signed-matched | 317.05 | 311.92–324.20 | 322.53 | 464.01 | 3604.63 |
| ordinary Quote held JIT | signed-give | 375.70 | 370.83–389.25 | 382.11 | 520.01 | 3467.33 |
| ordinary Quote held JIT | seq-direct | 164.45 | 162.44–174.44 | 174.18 | 304.01 | 1960.91 |
| ordinary Quote held JIT | seq-matched | 321.21 | 313.95–324.26 | 324.44 | 464.01 | 3527.99 |
| ordinary Quote held JIT | seq-give | 346.06 | 342.89–352.67 | 349.67 | 520.01 | 3685.29 |
| ordinary Quote held JIT | final-direct | 165.54 | 163.02–170.75 | 170.51 | 304.01 | 1976.66 |
| ordinary Quote held JIT | final-matched | 320.29 | 315.93–326.00 | 324.19 | 464.01 | 3554.77 |
| ordinary Quote held JIT | final-give | 350.40 | 345.51–357.64 | 356.19 | 440.01 | 3691.61 |
| ordinary Quote held AOT | signed-direct | 84.31 | 83.06–87.53 | 90.50 | 304.10 | 106.02 |
| ordinary Quote held AOT | signed-matched | 166.41 | 161.27–173.08 | 169.72 | 464.10 | 203.09 |
| ordinary Quote held AOT | signed-give | 197.37 | 193.80–201.67 | 199.75 | 520.10 | 236.25 |
| ordinary Quote held AOT | seq-direct | 86.26 | 83.02–89.46 | 89.18 | 304.10 | 109.31 |
| ordinary Quote held AOT | seq-matched | 170.12 | 165.36–173.36 | 173.58 | 464.10 | 209.51 |
| ordinary Quote held AOT | seq-give | 184.69 | 179.68–188.23 | 186.84 | 520.10 | 228.53 |
| ordinary Quote held AOT | final-direct | 84.30 | 81.96–86.66 | 91.37 | 304.10 | 107.82 |
| ordinary Quote held AOT | final-matched | 167.94 | 165.06–172.58 | 170.96 | 464.10 | 209.22 |
| ordinary Quote held AOT | final-give | 171.83 | 168.28–178.51 | 174.59 | 440.10 | 211.62 |
| ordinary Directory cached JIT | signed-direct | 34.49 | 33.60–36.51 | 36.79 | 72.01 | 1197.27 |
| ordinary Directory cached JIT | signed-matched | 77.26 | 75.85–78.47 | 79.81 | 72.01 | 2250.15 |
| ordinary Directory cached JIT | signed-give | 123.06 | 121.77–127.25 | 126.91 | 72.01 | 2222.07 |
| ordinary Directory cached JIT | seq-direct | 34.68 | 33.62–37.75 | 36.42 | 72.01 | 1202.40 |
| ordinary Directory cached JIT | seq-matched | 77.93 | 76.32–79.23 | 80.75 | 72.01 | 2257.03 |
| ordinary Directory cached JIT | seq-give | 86.49 | 85.20–92.01 | 89.43 | 72.01 | 2455.03 |
| ordinary Directory cached JIT | final-direct | 34.32 | 33.82–36.67 | 36.77 | 72.01 | 1194.20 |
| ordinary Directory cached JIT | final-matched | 77.81 | 76.12–79.28 | 80.48 | 72.01 | 2282.09 |
| ordinary Directory cached JIT | final-give | 73.17 | 72.07–74.33 | 73.59 | 72.01 | 2077.82 |
| ordinary Directory cached AOT | signed-direct | 30.45 | 29.93–31.23 | 31.39 | 72.10 | 32.55 |
| ordinary Directory cached AOT | signed-matched | 67.08 | 66.02–68.20 | 68.20 | 72.10 | 69.41 |
| ordinary Directory cached AOT | signed-give | 90.53 | 89.48–92.56 | 91.50 | 72.10 | 93.78 |
| ordinary Directory cached AOT | seq-direct | 30.58 | 30.23–32.63 | 31.83 | 72.10 | 33.26 |
| ordinary Directory cached AOT | seq-matched | 67.52 | 66.78–72.00 | 68.55 | 72.10 | 69.78 |
| ordinary Directory cached AOT | seq-give | 71.60 | 70.63–73.06 | 72.76 | 72.10 | 74.05 |
| ordinary Directory cached AOT | final-direct | 30.71 | 29.85–31.32 | 31.65 | 72.10 | 33.70 |
| ordinary Directory cached AOT | final-matched | 66.85 | 64.86–67.81 | 67.98 | 72.10 | 69.06 |
| ordinary Directory cached AOT | final-give | 69.68 | 68.05–71.06 | 70.72 | 72.10 | 72.52 |
| ordinary Directory held JIT | signed-direct | 152.71 | 149.62–155.41 | 160.95 | 232.01 | 1890.94 |
| ordinary Directory held JIT | signed-matched | 316.70 | 311.29–337.52 | 325.20 | 392.01 | 3431.97 |
| ordinary Directory held JIT | signed-give | 355.50 | 352.83–359.78 | 364.42 | 440.01 | 3343.09 |
| ordinary Directory held JIT | seq-direct | 153.47 | 149.46–156.66 | 161.33 | 232.01 | 1925.15 |
| ordinary Directory held JIT | seq-matched | 314.03 | 311.76–317.51 | 322.86 | 392.01 | 3399.66 |
| ordinary Directory held JIT | seq-give | 324.27 | 321.33–329.61 | 333.48 | 440.01 | 3580.19 |
| ordinary Directory held JIT | final-direct | 153.89 | 150.04–160.66 | 161.21 | 232.01 | 1952.72 |
| ordinary Directory held JIT | final-matched | 316.62 | 309.90–319.77 | 324.32 | 392.01 | 3415.08 |
| ordinary Directory held JIT | final-give | 351.91 | 347.80–357.87 | 359.48 | 368.01 | 3588.90 |
| ordinary Directory held AOT | signed-direct | 81.80 | 79.98–87.69 | 88.54 | 232.11 | 102.10 |
| ordinary Directory held AOT | signed-matched | 173.48 | 171.42–180.50 | 179.93 | 392.11 | 206.33 |
| ordinary Directory held AOT | signed-give | 193.18 | 188.97–197.41 | 198.89 | 440.11 | 227.71 |
| ordinary Directory held AOT | seq-direct | 80.95 | 78.16–82.91 | 87.72 | 232.11 | 103.92 |
| ordinary Directory held AOT | seq-matched | 172.98 | 167.71–177.28 | 179.05 | 392.11 | 207.63 |
| ordinary Directory held AOT | seq-give | 181.59 | 178.82–193.17 | 187.99 | 440.11 | 215.03 |
| ordinary Directory held AOT | final-direct | 81.96 | 80.72–86.41 | 88.66 | 232.11 | 105.57 |
| ordinary Directory held AOT | final-matched | 174.12 | 170.66–178.75 | 180.60 | 392.11 | 206.23 |
| ordinary Directory held AOT | final-give | 174.78 | 170.74–178.27 | 181.19 | 368.11 | 208.07 |
| ordinary Balance cached JIT | signed-direct | 28.78 | 28.15–30.81 | 31.27 | 72.01 | 1185.74 |
| ordinary Balance cached JIT | signed-matched | 78.82 | 76.90–83.61 | 86.65 | 432.01 | 3151.27 |
| ordinary Balance cached JIT | signed-give | 282.37 | 271.14–298.76 | 286.79 | 1536.00 | 4789.15 |
| ordinary Balance cached JIT | seq-direct | 28.47 | 27.54–29.72 | 30.31 | 72.01 | 1197.74 |
| ordinary Balance cached JIT | seq-matched | 80.19 | 77.13–82.99 | 86.95 | 432.01 | 3167.73 |
| ordinary Balance cached JIT | seq-give | 279.52 | 271.38–290.22 | 281.59 | 1536.00 | 4776.41 |
| ordinary Balance cached JIT | final-direct | 28.51 | 28.14–30.38 | 30.46 | 72.01 | 1197.65 |
| ordinary Balance cached JIT | final-matched | 78.74 | 77.85–81.67 | 86.99 | 432.01 | 3199.93 |
| ordinary Balance cached JIT | final-give | 87.93 | 85.37–91.17 | 95.73 | 432.01 | 3438.17 |
| ordinary Balance cached AOT | signed-direct | 26.97 | 26.02–27.72 | 27.82 | 72.10 | 32.41 |
| ordinary Balance cached AOT | signed-matched | 85.62 | 84.17–86.51 | 91.63 | 432.10 | 114.54 |
| ordinary Balance cached AOT | signed-give | 257.88 | 255.10–261.37 | 260.11 | 1472.10 | 353.78 |
| ordinary Balance cached AOT | seq-direct | 26.94 | 25.99–27.56 | 27.97 | 72.10 | 31.91 |
| ordinary Balance cached AOT | seq-matched | 86.00 | 84.67–89.21 | 91.60 | 432.10 | 115.18 |
| ordinary Balance cached AOT | seq-give | 256.93 | 252.44–281.42 | 259.69 | 1472.10 | 354.19 |
| ordinary Balance cached AOT | final-direct | 27.79 | 26.96–29.79 | 28.78 | 72.10 | 32.67 |
| ordinary Balance cached AOT | final-matched | 87.25 | 85.70–89.90 | 93.94 | 432.10 | 118.34 |
| ordinary Balance cached AOT | final-give | 98.01 | 97.17–102.31 | 105.12 | 432.10 | 131.32 |
| ordinary Balance held JIT | signed-direct | 209.11 | 205.01–213.66 | 218.48 | 312.01 | 2048.32 |
| ordinary Balance held JIT | signed-matched | 687.01 | 669.70–708.54 | 692.80 | 1032.00 | 5400.71 |
| ordinary Balance held JIT | signed-give | 1314.05 | 1305.32–1394.48 | 1319.59 | 2496.00 | 9022.24 |
| ordinary Balance held JIT | seq-direct | 208.35 | 204.78–212.99 | 218.84 | 312.01 | 1999.93 |
| ordinary Balance held JIT | seq-matched | 697.44 | 688.46–700.35 | 701.67 | 1032.00 | 5451.90 |
| ordinary Balance held JIT | seq-give | 1315.43 | 1298.77–1330.60 | 1318.14 | 2496.00 | 8979.99 |
| ordinary Balance held JIT | final-direct | 207.95 | 204.75–221.89 | 217.16 | 312.01 | 1996.68 |
| ordinary Balance held JIT | final-matched | 686.01 | 675.40–706.27 | 690.59 | 1032.00 | 5340.24 |
| ordinary Balance held JIT | final-give | 1070.42 | 1056.58–1100.67 | 1074.10 | 1432.00 | 7288.32 |
| ordinary Balance held AOT | signed-direct | 99.99 | 98.44–102.35 | 107.57 | 312.10 | 128.71 |
| ordinary Balance held AOT | signed-matched | 349.44 | 339.97–354.39 | 353.58 | 1032.10 | 425.82 |
| ordinary Balance held AOT | signed-give | 950.16 | 934.77–963.48 | 951.84 | 2432.09 | 1124.67 |
| ordinary Balance held AOT | seq-direct | 100.47 | 96.82–102.90 | 107.52 | 312.10 | 124.87 |
| ordinary Balance held AOT | seq-matched | 351.54 | 334.21–361.91 | 356.19 | 1032.10 | 431.65 |
| ordinary Balance held AOT | seq-give | 947.73 | 926.69–961.93 | 947.56 | 2432.09 | 1124.41 |
| ordinary Balance held AOT | final-direct | 102.30 | 98.79–107.07 | 109.43 | 312.10 | 128.19 |
| ordinary Balance held AOT | final-matched | 350.96 | 337.69–360.79 | 354.51 | 1032.10 | 433.23 |
| ordinary Balance held AOT | final-give | 777.43 | 761.01–793.99 | 782.55 | 1432.10 | 889.57 |
| closed Denied JIT | seq | 50.69 | 49.12–52.58 | 50.98 | 0.00 | 2790.01 |
| closed Denied JIT | open | 25.03 | 24.71–27.89 | 25.28 | 0.00 | 2343.87 |
| closed Denied JIT | bound | 23.16 | 22.87–23.79 | 23.38 | 0.00 | 2320.24 |
| closed Denied JIT | direct | 12.13 | 12.11–12.61 | 12.44 | 0.00 | 1474.02 |
| closed Denied JIT | matched | 44.67 | 43.20–47.26 | 44.86 | 0.00 | 2504.62 |
| closed Denied JIT | dynamic | 38.71 | 38.25–42.35 | 38.88 | 0.00 | 2596.78 |
| closed Denied AOT | seq | 31.77 | 31.26–32.51 | 31.97 | 0.10 | 35.13 |
| closed Denied AOT | open | 26.63 | 26.36–27.15 | 26.87 | 0.10 | 30.59 |
| closed Denied AOT | bound | 26.55 | 25.99–27.45 | 26.69 | 0.10 | 30.66 |
| closed Denied AOT | direct | 13.34 | 12.76–14.03 | 13.49 | 0.10 | 15.29 |
| closed Denied AOT | matched | 26.00 | 25.34–26.60 | 26.18 | 0.10 | 29.96 |
| closed Denied AOT | dynamic | 26.70 | 25.27–27.40 | 26.84 | 0.10 | 29.49 |
| closed Ready JIT | seq | 88.35 | 85.44–91.52 | 93.29 | 215.93 | 2929.39 |
| closed Ready JIT | open | 57.77 | 56.29–60.39 | 62.88 | 215.93 | 2565.63 |
| closed Ready JIT | bound | 43.69 | 42.55–46.79 | 48.44 | 144.01 | 2488.98 |
| closed Ready JIT | direct | 24.76 | 23.64–29.26 | 29.96 | 144.01 | 1610.91 |
| closed Ready JIT | matched | 66.43 | 62.75–67.73 | 70.57 | 144.01 | 2628.09 |
| closed Ready JIT | dynamic | 75.03 | 73.26–79.84 | 80.96 | 215.93 | 2751.18 |
| closed Ready AOT | seq | 65.02 | 64.08–70.72 | 68.76 | 216.03 | 81.13 |
| closed Ready AOT | open | 59.07 | 56.97–60.82 | 62.07 | 216.03 | 76.10 |
| closed Ready AOT | bound | 46.97 | 45.57–48.22 | 49.74 | 144.10 | 58.02 |
| closed Ready AOT | direct | 23.84 | 23.40–26.57 | 27.53 | 144.10 | 33.37 |
| closed Ready AOT | matched | 47.88 | 46.34–50.86 | 51.14 | 144.10 | 57.74 |
| closed Ready AOT | dynamic | 61.68 | 60.64–63.22 | 65.19 | 216.03 | 77.28 |
| closed Held JIT | seq | 324.17 | 321.85–334.59 | 326.54 | 591.93 | 4053.79 |
| closed Held JIT | open | 339.55 | 334.46–352.83 | 344.18 | 511.93 | 3931.04 |
| closed Held JIT | bound | 330.93 | 327.61–341.46 | 334.39 | 432.01 | 3843.65 |
| closed Held JIT | direct | 139.65 | 135.88–146.31 | 148.21 | 296.01 | 2206.97 |
| closed Held JIT | matched | 286.76 | 282.88–299.16 | 293.40 | 448.01 | 3680.90 |
| closed Held JIT | dynamic | 299.99 | 293.74–307.73 | 304.46 | 535.93 | 3788.74 |
| closed Held AOT | seq | 178.36 | 172.83–186.21 | 180.17 | 592.03 | 225.41 |
| closed Held AOT | open | 169.90 | 165.25–173.70 | 170.91 | 512.03 | 213.40 |
| closed Held AOT | bound | 155.75 | 152.97–160.39 | 160.87 | 432.10 | 191.44 |
| closed Held AOT | direct | 76.34 | 73.89–77.82 | 79.46 | 296.10 | 99.77 |
| closed Held AOT | matched | 148.80 | 146.24–151.94 | 153.62 | 448.10 | 187.18 |
| closed Held AOT | dynamic | 168.98 | 163.62–172.96 | 172.70 | 536.03 | 212.06 |

</details>

<details><summary>All ordinary contrasts including control drift</summary>

| Work | Pair | Paired time change | Faster | Odd / even | Left first / right first | Process CPU change | Δ B | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Quote skip JIT | final-direct/signed-direct | +0.35% [-0.86%, +2.19%] | 5/12 | +0.35% / +0.44% | +0.44% / +0.35% | +0.18% [-1.56%, +2.48%] | +0.00 | — |
| Quote skip JIT | final-matched/signed-matched | -1.96% [-2.47%, +1.84%] | 7/12 | -0.53% / -2.31% | -2.31% / -0.53% | -1.10% [-2.13%, +1.55%] | +0.00 | — |
| Quote skip JIT | final-give/signed-give | -57.84% [-58.35%, -57.15%] | 12/12 | -58.13% / -57.41% | -57.41% / -58.13% | -57.56% [-58.13%, -56.95%] | +0.00 | faster |
| Quote skip JIT | final-direct/seq-direct | +0.62% [-0.24%, +1.73%] | 4/12 | +0.62% / +0.81% | +0.86% / +0.62% | +1.03% [-0.06%, +1.77%] | +0.00 | — |
| Quote skip JIT | final-matched/seq-matched | +0.96% [-0.54%, +2.20%] | 4/12 | +1.26% / +0.96% | +1.58% / +0.13% | +1.00% [+0.08%, +2.53%] | +0.00 | — |
| Quote skip JIT | final-give/seq-give | -51.34% [-52.02%, -48.90%] | 12/12 | -50.74% / -51.95% | -51.99% / -50.74% | -51.27% [-51.70%, -48.74%] | +0.00 | faster |
| Quote skip JIT | seq-direct/signed-direct | -0.01% [-1.19%, +0.75%] | 6/12 | -0.16% / +0.27% | +0.12% / -0.01% | +0.03% [-2.41%, +1.01%] | +0.00 | — |
| Quote skip JIT | seq-matched/signed-matched | -1.45% [-4.07%, +1.22%] | 9/12 | -1.45% / -2.64% | -3.01% / +0.31% | -1.77% [-3.71%, +1.29%] | +0.00 | — |
| Quote skip JIT | seq-give/signed-give | -13.22% [-14.77%, -12.12%] | 12/12 | -14.45% / -12.16% | -13.01% / -13.29% | -12.91% [-14.43%, -11.84%] | +0.00 | faster |
| Quote skip JIT | signed-matched/signed-direct | +210.05% [+206.39%, +214.90%] | 0/12 | +209.40% / +211.91% | +212.58% / +208.46% | +208.19% [+203.15%, +211.85%] | +0.00 | slower |
| Quote skip JIT | signed-give/signed-matched | +52.45% [+48.55%, +57.13%] | 0/12 | +54.68% / +50.31% | +56.15% / +51.12% | +52.86% [+48.12%, +55.57%] | +0.00 | slower |
| Quote skip JIT | signed-give/signed-direct | +375.33% [+367.20%, +385.51%] | 0/12 | +381.79% / +369.61% | +373.16% / +375.33% | +370.82% [+359.67%, +375.77%] | +0.00 | slower |
| Quote skip JIT | seq-matched/seq-direct | +206.15% [+200.69%, +207.62%] | 0/12 | +206.49% / +203.85% | +203.51% / +206.52% | +204.53% [+198.88%, +206.34%] | +0.00 | slower |
| Quote skip JIT | seq-give/seq-matched | +33.88% [+30.96%, +36.90%] | 0/12 | +33.55% / +34.75% | +35.24% / +31.65% | +34.76% [+31.06%, +36.91%] | +0.00 | slower |
| Quote skip JIT | seq-give/seq-direct | +313.25% [+301.23%, +318.12%] | 0/12 | +310.48% / +314.87% | +315.00% / +311.17% | +307.51% [+301.41%, +313.14%] | +0.00 | slower |
| Quote skip JIT | final-matched/final-direct | +205.99% [+202.00%, +208.73%] | 0/12 | +207.57% / +204.51% | +203.35% / +207.95% | +203.54% [+200.64%, +209.29%] | +0.00 | slower |
| Quote skip JIT | final-give/final-matched | -34.91% [-35.69%, -34.37%] | 12/12 | -34.99% / -34.77% | -35.43% / -34.66% | -34.92% [-35.24%, -34.21%] | +0.00 | faster |
| Quote skip JIT | final-give/final-direct | +99.75% [+95.08%, +105.14%] | 0/12 | +99.17% / +99.82% | +97.29% / +100.35% | +98.27% [+95.22%, +102.83%] | +0.00 | slower |
| Quote skip AOT | final-direct/signed-direct | -0.74% [-5.36%, +3.00%] | 6/12 | +0.99% / -4.35% | -4.35% / +0.99% | -0.41% [-5.98%, +3.11%] | -0.00 | — |
| Quote skip AOT | final-matched/signed-matched | +0.12% [-0.61%, +2.02%] | 6/12 | +0.12% / +0.79% | +0.79% / +0.12% | +0.23% [-0.46%, +1.85%] | -0.00 | — |
| Quote skip AOT | final-give/signed-give | -33.09% [-34.21%, -32.15%] | 12/12 | -33.00% / -33.46% | -33.46% / -33.00% | -32.81% [-34.36%, -31.99%] | -0.00 | faster |
| Quote skip AOT | final-direct/seq-direct | -0.85% [-4.93%, +1.72%] | 6/12 | +1.47% / -3.33% | +0.06% / -2.55% | -1.06% [-5.31%, +2.72%] | +0.00 | — |
| Quote skip AOT | final-matched/seq-matched | +0.91% [-0.67%, +2.29%] | 3/12 | +1.06% / -0.18% | +0.32% / +1.27% | +0.98% [-0.09%, +1.75%] | +0.00 | — |
| Quote skip AOT | final-give/seq-give | -13.88% [-14.85%, -12.78%] | 12/12 | -13.38% / -14.70% | -14.38% / -13.45% | -13.72% [-14.79%, -12.52%] | +0.00 | faster |
| Quote skip AOT | seq-direct/signed-direct | -1.04% [-3.82%, +2.90%] | 8/12 | -3.57% / -0.08% | -2.65% / +1.42% | -1.21% [-4.02%, +3.04%] | -0.00 | — |
| Quote skip AOT | seq-matched/signed-matched | -0.01% [-1.54%, +1.70%] | 6/12 | -1.14% / +1.64% | +0.74% / -0.01% | -0.23% [-1.10%, +1.45%] | -0.00 | — |
| Quote skip AOT | seq-give/signed-give | -22.54% [-23.41%, -21.94%] | 12/12 | -22.80% / -22.25% | -22.26% / -23.25% | -22.75% [-23.12%, -21.92%] | -0.00 | faster |
| Quote skip AOT | signed-matched/signed-direct | +89.90% [+86.62%, +92.66%] | 0/12 | +92.02% / +87.39% | +92.02% / +88.91% | +88.14% [+84.99%, +93.27%] | +0.00 | slower |
| Quote skip AOT | signed-give/signed-matched | +54.08% [+52.30%, +55.98%] | 0/12 | +52.99% / +55.16% | +55.14% / +52.45% | +53.54% [+51.57%, +55.42%] | +0.00 | slower |
| Quote skip AOT | signed-give/signed-direct | +192.10% [+186.00%, +196.79%] | 0/12 | +192.10% / +193.52% | +193.92% / +191.32% | +190.08% [+183.08%, +194.69%] | +0.00 | slower |
| Quote skip AOT | seq-matched/seq-direct | +89.83% [+87.85%, +99.92%] | 0/12 | +98.65% / +89.14% | +95.06% / +87.90% | +88.88% [+84.53%, +97.81%] | +0.00 | slower |
| Quote skip AOT | seq-give/seq-matched | +18.97% [+17.49%, +20.08%] | 0/12 | +18.46% / +19.04% | +19.42% / +17.74% | +18.69% [+17.32%, +19.71%] | +0.00 | slower |
| Quote skip AOT | seq-give/seq-direct | +126.95% [+119.58%, +136.21%] | 0/12 | +135.55% / +125.33% | +127.46% / +125.33% | +124.03% [+117.78%, +134.09%] | +0.00 | slower |
| Quote skip AOT | final-matched/final-direct | +93.77% [+88.24%, +97.94%] | 0/12 | +91.96% / +94.90% | +91.96% / +96.67% | +93.75% [+86.70%, +97.68%] | +0.00 | slower |
| Quote skip AOT | final-give/final-matched | +2.38% [-0.34%, +3.60%] | 3/12 | +2.79% / +1.61% | +2.50% / +1.90% | +2.38% [-0.45%, +3.43%] | +0.00 | — |
| Quote skip AOT | final-give/final-direct | +97.76% [+92.15%, +103.88%] | 0/12 | +96.36% / +100.19% | +95.11% / +101.22% | +97.05% [+90.71%, +103.99%] | +0.00 | slower |
| Quote ready JIT | final-direct/signed-direct | +0.41% [-6.96%, +3.20%] | 6/12 | -2.54% / +1.37% | +1.37% / -2.54% | -2.21% [-4.58%, +3.30%] | +0.00 | — |
| Quote ready JIT | final-matched/signed-matched | -1.31% [-2.69%, +0.45%] | 9/12 | -1.57% / +0.22% | +0.22% / -1.57% | -0.98% [-1.96%, +0.24%] | +0.00 | — |
| Quote ready JIT | final-give/signed-give | -48.71% [-49.50%, -48.08%] | 12/12 | -49.13% / -48.36% | -48.36% / -49.13% | -47.04% [-47.69%, -46.02%] | +0.00 | faster |
| Quote ready JIT | final-direct/seq-direct | +1.05% [-3.16%, +3.30%] | 4/12 | -2.58% / +2.24% | +0.95% / +1.86% | +0.74% [-2.00%, +3.88%] | +0.00 | — |
| Quote ready JIT | final-matched/seq-matched | -0.79% [-3.11%, +2.99%] | 7/12 | -1.20% / +0.13% | +1.21% / -1.20% | -0.26% [-1.34%, +1.78%] | +0.00 | — |
| Quote ready JIT | final-give/seq-give | -31.47% [-32.86%, -29.77%] | 12/12 | -32.08% / -30.77% | -32.06% / -30.96% | -29.62% [-31.03%, -27.78%] | +0.00 | faster |
| Quote ready JIT | seq-direct/signed-direct | -1.34% [-2.47%, +0.95%] | 8/12 | -0.67% / -1.34% | -0.87% / -2.38% | -1.59% [-5.57%, +2.45%] | +0.00 | — |
| Quote ready JIT | seq-matched/signed-matched | -0.70% [-5.57%, +2.30%] | 6/12 | -0.70% / -1.35% | +1.61% / -2.33% | -0.61% [-3.56%, +1.54%] | +0.00 | — |
| Quote ready JIT | seq-give/signed-give | -25.91% [-26.86%, -24.46%] | 12/12 | -25.31% / -26.22% | -25.91% / -25.36% | -24.95% [-25.58%, -23.38%] | +0.00 | faster |
| Quote ready JIT | signed-matched/signed-direct | +132.56% [+128.53%, +141.78%] | 0/12 | +132.56% / +132.40% | +135.39% / +132.56% | +112.50% [+108.73%, +122.32%] | +0.00 | slower |
| Quote ready JIT | signed-give/signed-matched | +54.23% [+49.74%, +56.60%] | 0/12 | +54.49% / +51.92% | +53.35% / +55.76% | +51.42% [+46.67%, +52.92%] | +0.00 | slower |
| Quote ready JIT | signed-give/signed-direct | +259.28% [+256.14%, +267.18%] | 0/12 | +259.05% / +261.50% | +260.06% / +258.12% | +224.00% [+216.22%, +225.33%] | +0.00 | slower |
| Quote ready JIT | seq-matched/seq-direct | +137.37% [+127.46%, +139.23%] | 0/12 | +130.83% / +138.06% | +134.87% / +138.83% | +116.65% [+111.73%, +122.76%] | +0.00 | slower |
| Quote ready JIT | seq-give/seq-matched | +14.53% [+12.78%, +19.54%] | 0/12 | +16.26% / +14.47% | +16.20% / +14.53% | +14.57% [+11.57%, +17.67%] | +0.00 | slower |
| Quote ready JIT | seq-give/seq-direct | +170.88% [+166.76%, +177.42%] | 0/12 | +169.66% / +172.45% | +169.99% / +172.45% | +149.57% [+143.15%, +154.07%] | +0.00 | slower |
| Quote ready JIT | final-matched/final-direct | +134.44% [+124.95%, +141.93%] | 0/12 | +136.21% / +131.88% | +138.72% / +133.11% | +114.84% [+110.95%, +120.68%] | +0.00 | slower |
| Quote ready JIT | final-give/final-matched | -20.29% [-21.47%, -19.44%] | 12/12 | -19.72% / -21.03% | -20.82% / -19.83% | -19.26% [-19.99%, -18.34%] | +0.00 | faster |
| Quote ready JIT | final-give/final-direct | +85.86% [+78.65%, +90.93%] | 0/12 | +90.08% / +81.96% | +80.13% / +89.57% | +72.93% [+65.18%, +78.79%] | +0.00 | slower |
| Quote ready AOT | final-direct/signed-direct | -0.99% [-2.73%, +2.94%] | 7/12 | -0.08% / -1.67% | -1.67% / -0.08% | -0.78% [-1.76%, +1.11%] | -0.00 | — |
| Quote ready AOT | final-matched/signed-matched | +0.57% [-0.93%, +1.08%] | 5/12 | +0.79% / -0.73% | -0.73% / +0.79% | +0.29% [-0.77%, +1.01%] | -0.00 | — |
| Quote ready AOT | final-give/signed-give | -32.71% [-33.50%, -31.97%] | 12/12 | -33.49% / -32.40% | -32.40% / -33.49% | -31.41% [-32.76%, -30.52%] | -0.00 | faster |
| Quote ready AOT | final-direct/seq-direct | +1.54% [-1.75%, +3.29%] | 5/12 | +2.51% / -0.42% | +2.79% / +0.28% | -0.33% [-0.68%, +1.21%] | +0.00 | — |
| Quote ready AOT | final-matched/seq-matched | -0.22% [-1.31%, +0.53%] | 6/12 | -0.42% / -0.13% | +0.48% / -0.81% | -0.01% [-1.15%, +0.60%] | +0.00 | — |
| Quote ready AOT | final-give/seq-give | -9.50% [-11.07%, -8.47%] | 12/12 | -10.18% / -9.08% | -9.50% / -9.91% | -9.02% [-10.58%, -8.10%] | +0.00 | faster |
| Quote ready AOT | seq-direct/signed-direct | -0.84% [-3.50%, +1.92%] | 7/12 | -1.21% / +0.71% | +0.70% / -1.21% | -0.00% [-1.50%, +1.20%] | -0.00 | — |
| Quote ready AOT | seq-matched/signed-matched | +0.18% [-1.06%, +2.73%] | 5/12 | +1.50% / -0.74% | +0.06% / +0.18% | +0.09% [-0.58%, +1.28%] | -0.00 | — |
| Quote ready AOT | seq-give/signed-give | -25.54% [-25.99%, -25.11%] | 12/12 | -25.54% / -25.52% | -25.20% / -25.64% | -24.40% [-24.97%, -23.74%] | -0.00 | faster |
| Quote ready AOT | signed-matched/signed-direct | +104.45% [+101.19%, +106.52%] | 0/12 | +102.68% / +105.88% | +104.29% / +104.45% | +92.17% [+90.03%, +94.73%] | +0.00 | slower |
| Quote ready AOT | signed-give/signed-matched | +42.32% [+41.09%, +42.77%] | 0/12 | +42.40% / +41.99% | +42.49% / +41.99% | +40.06% [+39.83%, +40.76%] | +0.00 | slower |
| Quote ready AOT | signed-give/signed-direct | +188.62% [+186.33%, +192.67%] | 0/12 | +188.62% / +189.50% | +188.05% / +189.60% | +168.98% [+167.10%, +172.87%] | +0.00 | slower |
| Quote ready AOT | seq-matched/seq-direct | +105.92% [+103.07%, +110.41%] | 0/12 | +109.36% / +103.41% | +107.07% / +103.96% | +93.84% [+91.32%, +96.37%] | +0.00 | slower |
| Quote ready AOT | seq-give/seq-matched | +5.46% [+3.33%, +7.35%] | 1/12 | +5.05% / +7.10% | +5.46% / +6.03% | +6.13% [+4.17%, +6.42%] | +0.00 | slower |
| Quote ready AOT | seq-give/seq-direct | +119.00% [+112.80%, +121.05%] | 0/12 | +117.86% / +119.84% | +118.75% / +119.00% | +104.43% [+101.65%, +109.06%] | +0.00 | slower |
| Quote ready AOT | final-matched/final-direct | +104.40% [+102.18%, +109.55%] | 0/12 | +105.41% / +102.84% | +104.96% / +103.94% | +94.03% [+91.94%, +95.83%] | +0.00 | slower |
| Quote ready AOT | final-give/final-matched | -4.48% [-6.28%, -3.52%] | 12/12 | -6.17% / -3.57% | -4.52% / -4.17% | -4.06% [-5.44%, -2.75%] | +0.00 | — |
| Quote ready AOT | final-give/final-direct | +93.21% [+92.60%, +98.70%] | 0/12 | +92.77% / +95.30% | +95.82% / +93.21% | +86.12% [+81.50%, +89.13%] | +0.00 | slower |
| Quote held JIT | final-direct/signed-direct | +0.06% [-2.21%, +0.99%] | 6/12 | -0.88% / +0.22% | +0.22% / -0.88% | -0.03% [-1.56%, +1.14%] | +0.00 | — |
| Quote held JIT | final-matched/signed-matched | +0.99% [+0.22%, +2.05%] | 2/12 | +0.62% / +1.38% | +1.38% / +0.62% | +0.74% [-0.14%, +1.34%] | +0.00 | — |
| Quote held JIT | final-give/signed-give | -6.75% [-8.14%, -5.82%] | 12/12 | -7.65% / -6.50% | -6.50% / -7.65% | -7.08% [-7.95%, -6.12%] | -80.00 | faster |
| Quote held JIT | final-direct/seq-direct | +0.44% [-0.81%, +1.35%] | 4/12 | +0.29% / +0.75% | +0.44% / +0.51% | -2.07% [-2.48%, -1.45%] | +0.00 | — |
| Quote held JIT | final-matched/seq-matched | -0.28% [-1.47%, +1.13%] | 7/12 | +0.16% / -0.81% | +0.85% / -0.43% | -0.13% [-0.94%, +1.15%] | +0.00 | — |
| Quote held JIT | final-give/seq-give | +0.86% [+0.26%, +2.58%] | 1/12 | +1.56% / +0.81% | +1.65% / +0.48% | +1.83% [+0.77%, +3.39%] | -80.00 | — |
| Quote held JIT | seq-direct/signed-direct | -0.88% [-2.99%, +0.62%] | 8/12 | -0.88% / -0.44% | -0.68% / -0.88% | +1.67% [+0.75%, +2.61%] | +0.00 | — |
| Quote held JIT | seq-matched/signed-matched | +0.74% [-0.00%, +2.18%] | 3/12 | +0.34% / +1.55% | +0.63% / +0.79% | +0.53% [+0.07%, +1.99%] | +0.00 | — |
| Quote held JIT | seq-give/signed-give | -8.15% [-8.66%, -6.80%] | 12/12 | -8.38% / -7.32% | -8.01% / -8.15% | -8.74% [-9.97%, -7.55%] | +0.00 | faster |
| Quote held JIT | signed-matched/signed-direct | +91.03% [+87.74%, +92.67%] | 0/12 | +91.60% / +90.11% | +90.11% / +91.49% | +87.67% [+86.35%, +89.87%] | +160.00 | slower |
| Quote held JIT | signed-give/signed-matched | +18.42% [+17.58%, +19.36%] | 0/12 | +18.94% / +17.91% | +18.37% / +18.65% | +18.86% [+18.12%, +19.65%] | +56.00 | slower |
| Quote held JIT | signed-give/signed-direct | +126.40% [+122.91%, +128.76%] | 0/12 | +127.65% / +124.62% | +123.24% / +128.53% | +123.84% [+121.14%, +127.04%] | +216.00 | slower |
| Quote held JIT | seq-matched/seq-direct | +93.91% [+93.18%, +95.69%] | 0/12 | +93.39% / +95.00% | +93.39% / +95.55% | +86.33% [+85.04%, +87.58%] | +160.00 | slower |
| Quote held JIT | seq-give/seq-matched | +7.40% [+7.11%, +9.60%] | 0/12 | +8.33% / +7.40% | +7.36% / +7.56% | +7.24% [+6.72%, +9.36%] | +56.00 | slower |
| Quote held JIT | seq-give/seq-direct | +110.84% [+107.13%, +111.93%] | 0/12 | +111.73% / +109.65% | +109.65% / +111.41% | +101.01% [+100.09%, +102.52%] | +216.00 | slower |
| Quote held JIT | final-matched/final-direct | +92.72% [+92.06%, +96.78%] | 0/12 | +93.67% / +92.72% | +92.72% / +93.21% | +90.56% [+88.54%, +91.43%] | +160.00 | slower |
| Quote held JIT | final-give/final-matched | +9.50% [+8.58%, +11.04%] | 0/12 | +9.68% / +9.15% | +9.69% / +9.32% | +9.52% [+8.87%, +12.02%] | -24.00 | slower |
| Quote held JIT | final-give/final-direct | +110.58% [+108.39%, +116.00%] | 0/12 | +110.90% / +110.36% | +110.83% / +109.52% | +108.47% [+106.69%, +112.73%] | +136.00 | slower |
| Quote held AOT | final-direct/signed-direct | -0.28% [-1.79%, +0.38%] | 6/12 | +0.09% / -0.80% | -0.80% / +0.09% | +0.09% [-1.32%, +1.23%] | -0.00 | — |
| Quote held AOT | final-matched/signed-matched | +0.23% [-1.07%, +3.24%] | 4/12 | +0.47% / +0.20% | +0.20% / +0.47% | +0.61% [-0.57%, +3.78%] | -0.00 | — |
| Quote held AOT | final-give/signed-give | -11.40% [-14.90%, -10.38%] | 12/12 | -12.02% / -11.40% | -11.40% / -12.02% | -10.91% [-14.51%, -10.14%] | -80.00 | faster |
| Quote held AOT | final-direct/seq-direct | -3.02% [-3.72%, -0.60%] | 10/12 | -3.52% / -1.01% | -1.94% / -3.43% | +1.86% [+0.23%, +3.54%] | +0.00 | — |
| Quote held AOT | final-matched/seq-matched | -0.65% [-2.44%, +0.06%] | 9/12 | -0.35% / -1.55% | -1.06% / -0.65% | -1.07% [-2.33%, +0.16%] | +0.00 | — |
| Quote held AOT | final-give/seq-give | -6.46% [-8.96%, -4.70%] | 12/12 | -6.12% / -7.12% | -6.46% / -6.45% | -6.25% [-8.48%, -2.30%] | -80.00 | faster |
| Quote held AOT | seq-direct/signed-direct | +3.10% [-0.96%, +4.23%] | 4/12 | +3.45% / +1.04% | +3.08% / +3.19% | -1.24% [-3.55%, +0.13%] | -0.00 | — |
| Quote held AOT | seq-matched/signed-matched | +2.06% [-0.66%, +3.70%] | 3/12 | +1.07% / +2.60% | +2.60% / +1.55% | +2.78% [+0.20%, +3.61%] | -0.00 | — |
| Quote held AOT | seq-give/signed-give | -6.09% [-8.53%, -5.01%] | 12/12 | -5.84% / -7.08% | -6.93% / -6.00% | -6.14% [-8.39%, -4.38%] | -0.00 | faster |
| Quote held AOT | signed-matched/signed-direct | +98.40% [+94.57%, +101.20%] | 0/12 | +99.66% / +94.62% | +98.40% / +98.35% | +87.52% [+84.11%, +89.61%] | +160.00 | slower |
| Quote held AOT | signed-give/signed-matched | +18.89% [+16.15%, +20.64%] | 0/12 | +19.07% / +17.73% | +17.68% / +19.22% | +18.34% [+16.19%, +20.32%] | +56.00 | slower |
| Quote held AOT | signed-give/signed-direct | +133.41% [+128.70%, +137.76%] | 0/12 | +136.28% / +130.12% | +134.61% / +132.36% | +120.51% [+117.28%, +123.83%] | +216.00 | slower |
| Quote held AOT | seq-matched/seq-direct | +97.62% [+92.37%, +99.27%] | 0/12 | +97.07% / +97.79% | +97.05% / +97.82% | +94.94% [+91.10%, +96.29%] | +160.00 | slower |
| Quote held AOT | seq-give/seq-matched | +7.91% [+7.02%, +10.46%] | 0/12 | +8.43% / +7.60% | +7.91% / +8.12% | +8.06% [+6.37%, +8.82%] | +56.00 | slower |
| Quote held AOT | seq-give/seq-direct | +112.88% [+106.61%, +117.68%] | 0/12 | +112.88% / +113.52% | +114.86% / +112.36% | +108.91% [+104.75%, +113.43%] | +216.00 | slower |
| Quote held AOT | final-matched/final-direct | +98.45% [+95.45%, +103.15%] | 0/12 | +102.72% / +97.92% | +99.33% / +97.54% | +87.31% [+85.97%, +90.48%] | +160.00 | slower |
| Quote held AOT | final-give/final-matched | +2.77% [+0.80%, +4.96%] | 1/12 | +3.21% / +2.57% | +2.47% / +3.54% | +2.35% [+1.13%, +4.48%] | -24.00 | — |
| Quote held AOT | final-give/final-direct | +102.57% [+100.31%, +111.34%] | 0/12 | +107.08% / +101.84% | +101.00% / +108.79% | +93.67% [+88.88%, +95.80%] | +136.00 | slower |
| Directory cached JIT | final-direct/signed-direct | +0.52% [-4.81%, +1.72%] | 5/12 | -0.69% / +0.82% | +0.82% / -0.69% | +0.72% [-2.78%, +2.94%] | +0.00 | — |
| Directory cached JIT | final-matched/signed-matched | +0.74% [-0.26%, +1.13%] | 3/12 | +0.19% / +0.88% | +0.88% / +0.19% | +0.57% [-0.47%, +1.86%] | +0.00 | — |
| Directory cached JIT | final-give/signed-give | -40.43% [-41.67%, -40.12%] | 12/12 | -40.32% / -40.96% | -40.96% / -40.32% | -42.06% [-42.38%, -40.93%] | +0.00 | faster |
| Directory cached JIT | final-direct/seq-direct | -0.25% [-6.13%, +1.38%] | 6/12 | +0.92% / -2.39% | -0.25% / -0.01% | +0.68% [-5.03%, +2.72%] | +0.00 | — |
| Directory cached JIT | final-matched/seq-matched | -0.19% [-1.38%, +0.82%] | 7/12 | -0.38% / -0.19% | -0.19% / -0.30% | -0.26% [-1.28%, +0.60%] | +0.00 | — |
| Directory cached JIT | final-give/seq-give | -16.04% [-16.73%, -14.86%] | 12/12 | -16.07% / -15.62% | -16.04% / -15.77% | -17.86% [-19.90%, -16.90%] | +0.00 | faster |
| Directory cached JIT | seq-direct/signed-direct | +1.16% [-5.20%, +8.36%] | 5/12 | -1.55% / +3.70% | +1.65% / -2.07% | +0.45% [-5.29%, +8.43%] | +0.00 | — |
| Directory cached JIT | seq-matched/signed-matched | +0.80% [-0.07%, +2.53%] | 3/12 | +0.80% / +0.65% | +0.22% / +0.92% | +1.62% [+0.69%, +2.25%] | +0.00 | — |
| Directory cached JIT | seq-give/signed-give | -29.54% [-31.65%, -28.07%] | 12/12 | -28.89% / -30.83% | -30.18% / -29.54% | -29.49% [-30.62%, -27.31%] | +0.00 | faster |
| Directory cached JIT | signed-matched/signed-direct | +123.82% [+113.66%, +127.27%] | 0/12 | +121.72% / +124.97% | +120.91% / +127.11% | +117.98% [+111.23%, +122.39%] | +0.00 | slower |
| Directory cached JIT | signed-give/signed-matched | +59.42% [+58.22%, +62.29%] | 0/12 | +58.91% / +60.75% | +59.00% / +60.13% | +58.24% [+57.03%, +61.22%] | +0.00 | slower |
| Directory cached JIT | signed-give/signed-direct | +255.17% [+243.07%, +263.63%] | 0/12 | +249.25% / +261.69% | +258.66% / +251.88% | +243.58% [+236.48%, +253.33%] | +0.00 | slower |
| Directory cached JIT | seq-matched/seq-direct | +122.95% [+114.63%, +129.63%] | 0/12 | +126.08% / +118.24% | +125.41% / +117.93% | +119.08% [+110.01%, +125.48%] | +0.00 | slower |
| Directory cached JIT | seq-give/seq-matched | +10.86% [+9.81%, +13.68%] | 0/12 | +11.75% / +10.86% | +10.55% / +12.79% | +11.25% [+10.54%, +13.65%] | +0.00 | slower |
| Directory cached JIT | seq-give/seq-direct | +148.67% [+142.71%, +153.68%] | 0/12 | +153.36% / +145.50% | +151.05% / +146.63% | +144.88% [+136.35%, +150.27%] | +0.00 | slower |
| Directory cached JIT | final-matched/final-direct | +126.11% [+119.20%, +127.73%] | 0/12 | +125.28% / +127.19% | +126.11% / +126.25% | +119.05% [+110.87%, +122.95%] | +0.00 | slower |
| Directory cached JIT | final-give/final-matched | -5.80% [-6.29%, -5.31%] | 12/12 | -5.78% / -5.80% | -5.81% / -5.64% | -8.08% [-9.57%, -7.59%] | +0.00 | faster |
| Directory cached JIT | final-give/final-direct | +112.99% [+107.54%, +115.01%] | 0/12 | +112.31% / +113.43% | +113.43% / +109.00% | +99.90% [+92.43%, +104.90%] | +0.00 | slower |
| Directory cached AOT | final-direct/signed-direct | +0.61% [-1.00%, +1.51%] | 4/12 | -0.26% / +1.36% | +1.36% / -0.26% | +0.42% [-0.95%, +1.60%] | -0.00 | — |
| Directory cached AOT | final-matched/signed-matched | -0.08% [-1.65%, +0.38%] | 6/12 | +0.09% / -0.38% | -0.38% / +0.09% | -0.63% [-1.43%, +0.47%] | -0.00 | — |
| Directory cached AOT | final-give/signed-give | -22.97% [-24.11%, -22.38%] | 12/12 | -22.97% / -23.30% | -23.30% / -22.97% | -22.54% [-24.24%, -20.88%] | -0.00 | faster |
| Directory cached AOT | final-direct/seq-direct | +0.33% [-3.55%, +1.70%] | 5/12 | -2.91% / +1.49% | +0.76% / -1.57% | -0.28% [-3.23%, +1.16%] | +0.00 | — |
| Directory cached AOT | final-matched/seq-matched | -1.04% [-2.49%, +0.01%] | 8/12 | -1.09% / -1.03% | -0.44% / -2.40% | -0.90% [-2.38%, -0.36%] | +0.00 | — |
| Directory cached AOT | final-give/seq-give | -2.69% [-3.20%, -1.64%] | 12/12 | -2.45% / -2.81% | -2.85% / -2.54% | -2.38% [-3.76%, -0.32%] | +0.00 | — |
| Directory cached AOT | seq-direct/signed-direct | +0.25% [-0.18%, +4.90%] | 4/12 | +2.67% / +0.04% | -0.03% / +1.58% | +0.83% [-0.21%, +3.30%] | -0.00 | — |
| Directory cached AOT | seq-matched/signed-matched | +1.00% [-0.20%, +1.93%] | 4/12 | +1.26% / +0.81% | +1.47% / +0.49% | +0.72% [-0.29%, +1.70%] | -0.00 | — |
| Directory cached AOT | seq-give/signed-give | -21.00% [-21.77%, -20.18%] | 12/12 | -21.16% / -20.71% | -21.02% / -20.78% | -20.32% [-21.60%, -19.90%] | -0.00 | faster |
| Directory cached AOT | signed-matched/signed-direct | +119.71% [+117.10%, +122.70%] | 0/12 | +119.11% / +120.19% | +118.25% / +120.30% | +116.97% [+112.33%, +118.40%] | +0.00 | slower |
| Directory cached AOT | signed-give/signed-matched | +35.19% [+34.12%, +37.10%] | 0/12 | +36.20% / +35.06% | +34.96% / +35.35% | +34.49% [+33.33%, +35.77%] | +0.00 | slower |
| Directory cached AOT | signed-give/signed-direct | +197.52% [+196.39%, +200.26%] | 0/12 | +197.52% / +198.47% | +197.84% / +197.52% | +191.98% [+188.59%, +193.13%] | +0.00 | slower |
| Directory cached AOT | seq-matched/seq-direct | +119.89% [+114.11%, +122.20%] | 0/12 | +116.79% / +121.23% | +119.29% / +122.12% | +115.74% [+112.85%, +117.64%] | +0.00 | slower |
| Directory cached AOT | seq-give/seq-matched | +5.80% [+4.40%, +7.46%] | 1/12 | +5.80% / +6.08% | +5.80% / +6.08% | +6.13% [+4.61%, +7.30%] | +0.00 | slower |
| Directory cached AOT | seq-give/seq-direct | +133.61% [+126.04%, +136.65%] | 0/12 | +129.82% / +134.15% | +130.53% / +135.67% | +127.84% [+124.99%, +130.77%] | +0.00 | slower |
| Directory cached AOT | final-matched/final-direct | +117.90% [+114.56%, +122.50%] | 0/12 | +121.13% / +115.37% | +118.06% / +117.90% | +114.71% [+111.05%, +115.81%] | +0.00 | slower |
| Directory cached AOT | final-give/final-matched | +4.26% [+2.87%, +5.17%] | 0/12 | +4.26% / +4.23% | +4.03% / +4.46% | +4.87% [+3.95%, +5.74%] | +0.00 | — |
| Directory cached AOT | final-give/final-direct | +127.71% [+122.59%, +130.50%] | 0/12 | +129.85% / +123.61% | +127.84% / +127.71% | +123.80% [+120.37%, +126.14%] | +0.00 | slower |
| Directory held JIT | final-direct/signed-direct | +0.77% [-0.32%, +3.30%] | 4/12 | +0.62% / +1.10% | +1.10% / +0.62% | +0.21% [-1.17%, +2.38%] | +0.00 | — |
| Directory held JIT | final-matched/signed-matched | +0.03% [-1.36%, +0.34%] | 6/12 | +0.29% / -0.90% | -0.90% / +0.29% | -0.45% [-1.56%, +0.63%] | +0.00 | — |
| Directory held JIT | final-give/signed-give | -0.92% [-1.73%, -0.21%] | 10/12 | -0.74% / -1.08% | -1.08% / -0.74% | -1.71% [-2.46%, -0.27%] | -72.00 | — |
| Directory held JIT | final-direct/seq-direct | -0.24% [-2.09%, +3.53%] | 7/12 | +0.61% / -0.77% | +1.35% / -0.67% | -0.22% [-1.54%, +3.00%] | +0.00 | — |
| Directory held JIT | final-matched/seq-matched | +0.51% [+0.03%, +1.64%] | 2/12 | +0.52% / +0.51% | +0.67% / +0.33% | +0.30% [-0.46%, +1.49%] | +0.00 | — |
| Directory held JIT | final-give/seq-give | +8.46% [+7.70%, +9.46%] | 0/12 | +8.74% / +7.76% | +8.43% / +8.46% | +7.99% [+7.43%, +8.68%] | -72.00 | slower |
| Directory held JIT | seq-direct/signed-direct | +0.17% [-1.34%, +2.06%] | 5/12 | -0.74% / +1.71% | +0.17% / +0.45% | -0.11% [-0.73%, +0.70%] | +0.00 | — |
| Directory held JIT | seq-matched/signed-matched | -0.29% [-1.81%, +0.22%] | 9/12 | -0.25% / -0.36% | -1.11% / -0.25% | -0.82% [-1.39%, +0.20%] | +0.00 | — |
| Directory held JIT | seq-give/signed-give | -8.56% [-9.68%, -7.78%] | 12/12 | -9.19% / -7.97% | -9.59% / -7.98% | -8.61% [-9.65%, -8.02%] | +0.00 | faster |
| Directory held JIT | signed-matched/signed-direct | +106.72% [+103.27%, +112.03%] | 0/12 | +105.37% / +111.37% | +107.89% / +106.72% | +102.17% [+99.14%, +105.06%] | +160.00 | slower |
| Directory held JIT | signed-give/signed-matched | +12.55% [+11.74%, +13.41%] | 0/12 | +12.55% / +12.55% | +12.43% / +12.63% | +11.92% [+10.43%, +13.35%] | +48.00 | slower |
| Directory held JIT | signed-give/signed-direct | +132.45% [+130.00%, +136.51%] | 0/12 | +131.15% / +135.45% | +136.42% / +131.47% | +126.38% [+124.12%, +126.83%] | +208.00 | slower |
| Directory held JIT | seq-matched/seq-direct | +105.24% [+102.21%, +107.06%] | 0/12 | +104.78% / +105.24% | +105.92% / +104.39% | +100.60% [+98.12%, +102.60%] | +160.00 | slower |
| Directory held JIT | seq-give/seq-matched | +3.46% [+1.83%, +4.26%] | 0/12 | +3.08% / +3.67% | +2.86% / +3.46% | +3.12% [+2.10%, +3.86%] | +48.00 | — |
| Directory held JIT | seq-give/seq-direct | +112.73% [+108.76%, +114.57%] | 0/12 | +111.64% / +113.00% | +114.28% / +110.65% | +105.52% [+104.15%, +108.94%] | +208.00 | slower |
| Directory held JIT | final-matched/final-direct | +104.17% [+101.88%, +110.81%] | 0/12 | +106.29% / +103.82% | +104.17% / +105.70% | +100.86% [+97.76%, +103.79%] | +160.00 | slower |
| Directory held JIT | final-give/final-matched | +11.18% [+10.74%, +12.25%] | 0/12 | +11.18% / +11.45% | +11.18% / +11.54% | +10.86% [+9.96%, +11.48%] | -24.00 | slower |
| Directory held JIT | final-give/final-direct | +128.92% [+126.06%, +132.72%] | 0/12 | +131.14% / +127.57% | +131.34% / +127.57% | +122.60% [+119.55%, +124.37%] | +136.00 | slower |
| Directory held AOT | final-direct/signed-direct | +0.21% [-1.32%, +4.18%] | 6/12 | +2.50% / -0.46% | -0.46% / +2.50% | +0.52% [-1.58%, +3.06%] | -0.00 | — |
| Directory held AOT | final-matched/signed-matched | +0.50% [-0.73%, +1.42%] | 5/12 | +0.50% / +0.01% | +0.01% / +0.50% | -0.16% [-0.78%, +1.92%] | -0.00 | — |
| Directory held AOT | final-give/signed-give | -9.71% [-11.12%, -8.20%] | 12/12 | -8.53% / -10.89% | -10.89% / -8.53% | -9.18% [-10.26%, -7.53%] | -72.00 | faster |
| Directory held AOT | final-direct/seq-direct | +1.90% [+0.10%, +3.78%] | 2/12 | +1.98% / +1.01% | +1.95% / +0.87% | +1.07% [-0.85%, +3.24%] | +0.00 | — |
| Directory held AOT | final-matched/seq-matched | +0.87% [-1.24%, +2.04%] | 3/12 | +0.48% / +1.11% | +0.99% / +0.87% | +1.13% [-0.63%, +2.22%] | +0.00 | — |
| Directory held AOT | final-give/seq-give | -4.17% [-5.66%, -2.42%] | 12/12 | -2.54% / -5.17% | -4.50% / -3.89% | -3.65% [-4.76%, -2.51%] | -72.00 | — |
| Directory held AOT | seq-direct/signed-direct | -1.72% [-3.17%, +1.38%] | 8/12 | -0.77% / -1.72% | -2.01% / -0.70% | -1.17% [-2.30%, +0.43%] | -0.00 | — |
| Directory held AOT | seq-matched/signed-matched | -0.42% [-2.36%, +2.23%] | 7/12 | +1.70% / -1.81% | -0.47% / -0.42% | +0.20% [-2.25%, +0.82%] | -0.00 | — |
| Directory held AOT | seq-give/signed-give | -5.86% [-6.95%, -4.72%] | 12/12 | -5.69% / -6.21% | -5.58% / -6.65% | -5.47% [-6.71%, -4.10%] | -0.00 | faster |
| Directory held AOT | signed-matched/signed-direct | +113.03% [+108.92%, +116.01%] | 0/12 | +113.69% / +112.79% | +114.09% / +110.17% | +103.60% [+101.25%, +104.73%] | +160.00 | slower |
| Directory held AOT | signed-give/signed-matched | +10.79% [+9.93%, +12.26%] | 0/12 | +10.79% / +10.86% | +10.50% / +11.07% | +10.87% [+9.04%, +12.31%] | +48.00 | slower |
| Directory held AOT | signed-give/signed-direct | +137.94% [+131.48%, +139.98%] | 0/12 | +138.34% / +137.76% | +137.51% / +139.22% | +125.88% [+121.76%, +127.06%] | +208.00 | slower |
| Directory held AOT | seq-matched/seq-direct | +114.41% [+109.72%, +120.13%] | 0/12 | +117.76% / +111.44% | +117.39% / +111.44% | +104.23% [+99.10%, +108.80%] | +160.00 | slower |
| Directory held AOT | seq-give/seq-matched | +4.58% [+2.94%, +7.24%] | 0/12 | +3.31% / +5.88% | +4.58% / +4.79% | +4.47% [+3.83%, +5.86%] | +48.00 | — |
| Directory held AOT | seq-give/seq-direct | +125.25% [+119.77%, +127.39%] | 0/12 | +125.62% / +124.98% | +127.16% / +124.63% | +115.63% [+108.22%, +117.89%] | +208.00 | slower |
| Directory held AOT | final-matched/final-direct | +112.88% [+108.79%, +113.89%] | 0/12 | +110.72% / +113.46% | +110.15% / +113.66% | +103.99% [+98.12%, +106.28%] | +160.00 | slower |
| Directory held AOT | final-give/final-matched | -0.30% [-1.22%, +1.26%] | 8/12 | +1.02% / -0.83% | +0.20% / -0.60% | +0.02% [-0.57%, +1.41%] | -24.00 | — |
| Directory held AOT | final-give/final-direct | +112.07% [+108.38%, +116.12%] | 0/12 | +113.54% / +111.96% | +112.07% / +111.98% | +104.28% [+101.26%, +105.35%] | +136.00 | slower |
| Balance cached JIT | final-direct/signed-direct | -1.44% [-4.86%, +3.31%] | 7/12 | +1.42% / -1.79% | -1.79% / +1.42% | -2.98% [-4.58%, +0.25%] | +0.00 | — |
| Balance cached JIT | final-matched/signed-matched | +0.35% [-2.05%, +2.26%] | 5/12 | +0.65% / -0.50% | -0.50% / +0.65% | -0.16% [-0.96%, +1.04%] | +0.00 | — |
| Balance cached JIT | final-give/signed-give | -69.00% [-69.64%, -67.78%] | 12/12 | -69.17% / -68.92% | -68.92% / -69.17% | -66.51% [-67.04%, -65.86%] | -1104.00 | faster |
| Balance cached JIT | final-direct/seq-direct | +0.70% [-1.03%, +2.19%] | 4/12 | +2.16% / -0.33% | -0.91% / +1.61% | +1.11% [-0.80%, +2.29%] | +0.00 | — |
| Balance cached JIT | final-matched/seq-matched | -0.86% [-3.89%, +1.58%] | 6/12 | -0.85% / -0.98% | -2.13% / +0.61% | -0.13% [-2.28%, +0.44%] | +0.00 | — |
| Balance cached JIT | final-give/seq-give | -68.66% [-69.58%, -67.97%] | 12/12 | -68.40% / -68.78% | -69.07% / -68.59% | -65.91% [-67.02%, -65.53%] | -1104.00 | faster |
| Balance cached JIT | seq-direct/signed-direct | -1.84% [-4.19%, +0.85%] | 8/12 | -0.79% / -2.18% | -2.39% / -1.03% | -3.40% [-4.57%, -0.05%] | +0.00 | — |
| Balance cached JIT | seq-matched/signed-matched | +1.62% [-0.71%, +2.91%] | 5/12 | +0.49% / +2.65% | +2.56% / +0.49% | +0.26% [-0.97%, +1.90%] | +0.00 | — |
| Balance cached JIT | seq-give/signed-give | -1.70% [-3.22%, +1.38%] | 7/12 | -2.33% / -0.08% | -2.99% / -0.02% | -1.53% [-2.87%, +1.09%] | +0.00 | — |
| Balance cached JIT | signed-matched/signed-direct | +172.33% [+163.53%, +181.87%] | 0/12 | +174.13% / +170.23% | +174.13% / +170.23% | +177.15% [+170.37%, +184.85%] | +360.00 | slower |
| Balance cached JIT | signed-give/signed-matched | +255.88% [+247.94%, +268.06%] | 0/12 | +255.24% / +258.75% | +255.88% / +258.11% | +226.31% [+220.31%, +234.72%] | +1104.00 | slower |
| Balance cached JIT | signed-give/signed-direct | +881.51% [+833.38%, +908.57%] | 0/12 | +891.60% / +872.08% | +875.87% / +881.51% | +808.56% [+781.97%, +841.82%] | +1464.00 | slower |
| Balance cached JIT | seq-matched/seq-direct | +180.53% [+173.99%, +185.84%] | 0/12 | +181.66% / +178.40% | +180.37% / +180.53% | +185.73% [+178.91%, +193.96%] | +360.00 | slower |
| Balance cached JIT | seq-give/seq-matched | +251.61% [+236.02%, +259.23%] | 0/12 | +250.03% / +255.72% | +255.01% / +248.92% | +224.59% [+214.33%, +229.01%] | +1104.00 | slower |
| Balance cached JIT | seq-give/seq-direct | +882.31% [+877.94%, +898.04%] | 0/12 | +879.93% / +888.40% | +886.14% / +879.58% | +833.58% [+812.89%, +858.53%] | +1464.00 | slower |
| Balance cached JIT | final-matched/final-direct | +175.61% [+171.67%, +180.57%] | 0/12 | +174.51% / +176.98% | +175.61% / +176.86% | +184.24% [+175.66%, +188.72%] | +360.00 | slower |
| Balance cached JIT | final-give/final-matched | +11.17% [+9.07%, +12.69%] | 0/12 | +11.17% / +10.58% | +11.24% / +10.95% | +10.08% [+9.52%, +11.45%] | +0.00 | slower |
| Balance cached JIT | final-give/final-direct | +204.57% [+202.08%, +212.83%] | 0/12 | +204.57% / +206.12% | +210.40% / +203.80% | +214.05% [+202.29%, +219.84%] | +360.00 | slower |
| Balance cached AOT | final-direct/signed-direct | +4.79% [+0.24%, +8.45%] | 2/12 | +3.34% / +7.86% | +7.86% / +3.34% | +5.05% [+0.41%, +6.79%] | -0.00 | — |
| Balance cached AOT | final-matched/signed-matched | +2.61% [+1.18%, +4.01%] | 0/12 | +2.61% / +2.44% | +2.44% / +2.61% | +2.46% [+1.61%, +3.91%] | -0.00 | — |
| Balance cached AOT | final-give/signed-give | -61.77% [-62.38%, -61.34%] | 12/12 | -62.00% / -61.61% | -61.61% / -62.00% | -59.45% [-59.99%, -59.24%] | -1039.99 | faster |
| Balance cached AOT | final-direct/seq-direct | +3.09% [-0.09%, +9.78%] | 3/12 | +1.23% / +6.71% | +4.29% / +1.80% | +2.61% [+0.46%, +9.22%] | +0.00 | — |
| Balance cached AOT | final-matched/seq-matched | +0.99% [-0.60%, +3.53%] | 3/12 | +0.72% / +1.58% | +0.99% / +0.73% | +1.94% [+1.06%, +3.08%] | +0.00 | — |
| Balance cached AOT | final-give/seq-give | -61.88% [-62.13%, -60.99%] | 12/12 | -62.00% / -61.56% | -61.97% / -61.55% | -59.60% [-59.85%, -59.08%] | -1039.99 | faster |
| Balance cached AOT | seq-direct/signed-direct | -0.81% [-2.29%, +2.75%] | 7/12 | +1.72% / -1.38% | -0.81% / +0.02% | -0.78% [-2.23%, +3.25%] | -0.00 | — |
| Balance cached AOT | seq-matched/signed-matched | +0.88% [-0.25%, +2.50%] | 4/12 | +1.32% / -0.21% | +1.30% / +0.73% | +0.05% [-0.81%, +1.63%] | -0.00 | — |
| Balance cached AOT | seq-give/signed-give | -0.75% [-1.19%, +0.97%] | 7/12 | -0.34% / -0.91% | -0.75% / -0.34% | -0.42% [-1.56%, +0.67%] | -0.00 | — |
| Balance cached AOT | signed-matched/signed-direct | +218.13% [+213.04%, +223.74%] | 0/12 | +218.13% / +217.85% | +216.04% / +219.95% | +229.05% [+224.66%, +234.90%] | +360.01 | slower |
| Balance cached AOT | signed-give/signed-matched | +201.37% [+199.69%, +204.45%] | 0/12 | +201.77% / +201.37% | +202.02% / +201.13% | +183.64% [+181.67%, +184.63%] | +1039.99 | slower |
| Balance cached AOT | signed-give/signed-direct | +858.32% [+841.23%, +880.49%] | 0/12 | +858.32% / +862.53% | +868.72% / +849.77% | +835.64% [+812.28%, +861.85%] | +1400.00 | slower |
| Balance cached AOT | seq-matched/seq-direct | +219.73% [+215.38%, +228.59%] | 0/12 | +216.08% / +225.03% | +218.77% / +222.60% | +230.48% [+223.76%, +237.82%] | +360.01 | slower |
| Balance cached AOT | seq-give/seq-matched | +198.10% [+191.85%, +203.07%] | 0/12 | +197.21% / +198.10% | +200.55% / +195.01% | +181.81% [+177.78%, +187.06%] | +1039.99 | slower |
| Balance cached AOT | seq-give/seq-direct | +857.74% [+839.60%, +871.08%] | 0/12 | +855.55% / +857.74% | +861.84% / +847.49% | +833.93% [+809.77%, +847.63%] | +1400.00 | slower |
| Balance cached AOT | final-matched/final-direct | +214.96% [+206.77%, +219.74%] | 0/12 | +219.19% / +212.34% | +216.80% / +212.34% | +226.40% [+216.40%, +232.02%] | +360.01 | slower |
| Balance cached AOT | final-give/final-matched | +12.45% [+11.03%, +13.35%] | 0/12 | +12.12% / +13.12% | +12.45% / +12.45% | +11.29% [+10.46%, +13.44%] | +0.00 | slower |
| Balance cached AOT | final-give/final-direct | +254.61% [+243.59%, +259.38%] | 0/12 | +255.63% / +245.66% | +255.63% / +248.94% | +263.25% [+251.72%, +271.18%] | +360.01 | slower |
| Balance held JIT | final-direct/signed-direct | +0.25% [-1.60%, +0.94%] | 5/12 | +0.27% / -0.37% | -0.37% / +0.27% | -0.01% [-0.90%, +0.97%] | +0.00 | — |
| Balance held JIT | final-matched/signed-matched | -0.51% [-2.46%, +2.86%] | 7/12 | +2.70% / -1.22% | -1.22% / +2.70% | -0.29% [-2.18%, +2.46%] | +0.00 | — |
| Balance held JIT | final-give/signed-give | -18.81% [-19.35%, -17.37%] | 12/12 | -18.10% / -18.88% | -18.88% / -18.10% | -18.62% [-19.20%, -17.35%] | -1064.00 | faster |
| Balance held JIT | final-direct/seq-direct | +0.19% [-1.31%, +1.84%] | 6/12 | +0.94% / -0.78% | -0.44% / +0.24% | +0.17% [-1.34%, +1.27%] | +0.00 | — |
| Balance held JIT | final-matched/seq-matched | -1.49% [-2.41%, +0.28%] | 8/12 | -0.22% / -1.99% | -1.34% / -1.49% | -1.36% [-2.74%, -0.05%] | +0.00 | — |
| Balance held JIT | final-give/seq-give | -18.39% [-19.71%, -17.84%] | 12/12 | -18.71% / -18.15% | -19.17% / -18.15% | -18.60% [-19.52%, -17.75%] | -1064.00 | faster |
| Balance held JIT | seq-direct/signed-direct | -0.64% [-1.44%, +1.15%] | 7/12 | -1.43% / +0.33% | +0.33% / -1.40% | -0.27% [-1.34%, +1.13%] | +0.00 | — |
| Balance held JIT | seq-matched/signed-matched | +1.53% [+0.46%, +2.59%] | 2/12 | +2.53% / +1.00% | +0.51% / +2.04% | +1.52% [-0.03%, +2.31%] | +0.00 | — |
| Balance held JIT | seq-give/signed-give | -0.46% [-1.16%, +0.96%] | 7/12 | +0.38% / -0.97% | +0.27% / -0.64% | -0.56% [-0.89%, +0.58%] | +0.00 | — |
| Balance held JIT | signed-matched/signed-direct | +225.62% [+222.11%, +236.11%] | 0/12 | +224.89% / +230.16% | +225.61% / +230.51% | +215.03% [+211.92%, +224.80%] | +720.00 | slower |
| Balance held JIT | signed-give/signed-matched | +91.68% [+88.50%, +96.22%] | 0/12 | +93.68% / +91.21% | +91.68% / +91.57% | +90.31% [+88.52%, +93.93%] | +1464.00 | slower |
| Balance held JIT | signed-give/signed-direct | +530.98% [+520.86%, +543.33%] | 0/12 | +527.36% / +532.72% | +534.30% / +530.98% | +505.47% [+498.47%, +516.39%] | +2183.99 | slower |
| Balance held JIT | seq-matched/seq-direct | +235.18% [+227.98%, +238.32%] | 0/12 | +236.72% / +232.62% | +235.18% / +234.92% | +223.86% [+215.55%, +226.43%] | +720.00 | slower |
| Balance held JIT | seq-give/seq-matched | +89.83% [+86.84%, +90.36%] | 0/12 | +90.11% / +88.52% | +87.41% / +90.23% | +87.54% [+86.04%, +89.64%] | +1464.00 | slower |
| Balance held JIT | seq-give/seq-direct | +533.15% [+521.71%, +537.78%] | 0/12 | +537.16% / +525.64% | +529.30% / +537.03% | +504.65% [+500.36%, +513.53%] | +2183.99 | slower |
| Balance held JIT | final-matched/final-direct | +232.34% [+224.47%, +234.17%] | 0/12 | +232.94% / +229.67% | +233.21% / +228.45% | +218.49% [+214.32%, +222.41%] | +720.00 | slower |
| Balance held JIT | final-give/final-matched | +56.69% [+52.69%, +58.09%] | 0/12 | +55.89% / +56.69% | +56.69% / +56.55% | +56.44% [+52.89%, +57.45%] | +400.00 | slower |
| Balance held JIT | final-give/final-direct | +414.78% [+405.06%, +420.80%] | 0/12 | +413.73% / +414.78% | +414.78% / +415.53% | +394.91% [+386.91%, +397.52%] | +1120.00 | slower |
| Balance held AOT | final-direct/signed-direct | +1.88% [+1.10%, +2.60%] | 1/12 | +1.28% / +2.10% | +2.10% / +1.28% | +1.91% [+1.41%, +3.12%] | -0.00 | — |
| Balance held AOT | final-matched/signed-matched | +0.03% [-1.56%, +2.40%] | 6/12 | -0.10% / +0.77% | +0.77% / -0.10% | +0.37% [-1.32%, +2.07%] | -0.00 | — |
| Balance held AOT | final-give/signed-give | -18.13% [-19.30%, -16.34%] | 12/12 | -18.13% / -18.08% | -18.08% / -18.13% | -17.98% [-18.54%, -16.10%] | -999.99 | faster |
| Balance held AOT | final-direct/seq-direct | +2.38% [+0.92%, +3.17%] | 2/12 | +1.81% / +2.38% | +2.38% / +1.91% | +2.35% [+1.40%, +3.27%] | +0.00 | — |
| Balance held AOT | final-matched/seq-matched | +0.70% [-2.97%, +2.51%] | 6/12 | -1.64% / +2.42% | +2.49% / -1.73% | +0.01% [-2.74%, +3.07%] | +0.00 | — |
| Balance held AOT | final-give/seq-give | -17.20% [-19.16%, -16.52%] | 12/12 | -17.20% / -17.69% | -18.53% / -16.84% | -17.11% [-19.25%, -16.29%] | -999.99 | faster |
| Balance held AOT | seq-direct/signed-direct | +0.15% [-1.67%, +0.88%] | 6/12 | -0.51% / +0.15% | +0.15% / -0.51% | -0.40% [-1.09%, +0.43%] | -0.00 | — |
| Balance held AOT | seq-matched/signed-matched | +0.85% [-0.82%, +2.56%] | 4/12 | +0.99% / +0.37% | +2.01% / +0.55% | +0.79% [-1.89%, +1.75%] | -0.00 | — |
| Balance held AOT | seq-give/signed-give | +0.08% [-1.88%, +1.21%] | 6/12 | -0.70% / +0.86% | -0.27% / +0.08% | -0.42% [-1.57%, +0.86%] | -0.00 | — |
| Balance held AOT | signed-matched/signed-direct | +250.35% [+246.51%, +252.96%] | 0/12 | +248.57% / +252.07% | +251.17% / +249.48% | +228.23% [+223.66%, +232.90%] | +719.99 | slower |
| Balance held AOT | signed-give/signed-matched | +172.09% [+169.61%, +173.90%] | 0/12 | +172.17% / +172.09% | +172.55% / +171.72% | +169.99% [+165.23%, +171.04%] | +1399.99 | slower |
| Balance held AOT | signed-give/signed-direct | +844.30% [+836.26%, +861.21%] | 0/12 | +848.40% / +842.82% | +843.61% / +849.67% | +781.96% [+778.09%, +792.02%] | +2119.99 | slower |
| Balance held AOT | seq-matched/seq-direct | +251.99% [+243.01%, +261.40%] | 0/12 | +252.77% / +245.81% | +250.09% / +254.49% | +232.07% [+225.29%, +238.77%] | +719.99 | slower |
| Balance held AOT | seq-give/seq-matched | +169.33% [+161.84%, +172.54%] | 0/12 | +166.94% / +171.59% | +170.42% / +165.41% | +166.54% [+162.27%, +170.56%] | +1399.99 | slower |
| Balance held AOT | seq-give/seq-direct | +841.49% [+832.63%, +851.30%] | 0/12 | +840.72% / +842.38% | +843.47% / +840.72% | +780.26% [+774.21%, +798.88%] | +2119.99 | slower |
| Balance held AOT | final-matched/final-direct | +242.82% [+241.12%, +247.10%] | 0/12 | +244.08% / +242.82% | +245.24% / +242.13% | +223.18% [+221.45%, +226.41%] | +719.99 | slower |
| Balance held AOT | final-give/final-matched | +121.93% [+117.77%, +125.04%] | 0/12 | +124.53% / +121.01% | +120.50% / +124.68% | +120.84% [+116.91%, +123.47%] | +400.00 | slower |
| Balance held AOT | final-give/final-direct | +658.48% [+653.53%, +681.05%] | 0/12 | +669.86% / +658.20% | +658.20% / +662.77% | +613.23% [+604.94%, +624.05%] | +1119.99 | slower |

</details>

<details><summary>All closed contrasts including control drift</summary>

| Work | Pair | Paired time change | Faster | Odd / even | Left first / right first | Process CPU change | Δ B | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Denied JIT | bound/open | -7.24% [-8.79%, -6.28%] | 12/12 | -7.47% / -6.88% | -6.69% / -7.47% | -7.62% [-8.54%, -6.11%] | +0.00 | faster |
| Denied JIT | open/seq | -50.66% [-52.44%, -49.93%] | 12/12 | -50.90% / -50.66% | -50.54% / -51.02% | -50.43% [-52.09%, -49.36%] | +0.00 | faster |
| Denied JIT | bound/seq | -54.25% [-55.96%, -53.16%] | 12/12 | -55.19% / -53.80% | -53.74% / -55.00% | -54.02% [-55.74%, -52.99%] | +0.00 | faster |
| Denied JIT | matched/dynamic | +12.85% [+11.75%, +17.03%] | 0/12 | +12.42% / +15.74% | +12.12% / +14.45% | +12.96% [+12.10%, +17.20%] | +0.00 | slower |
| Denied JIT | bound/matched | -48.01% [-48.81%, -47.08%] | 12/12 | -47.28% / -48.40% | -48.59% / -47.67% | -47.79% [-48.67%, -46.45%] | +0.00 | faster |
| Denied JIT | bound/direct | +89.95% [+88.37%, +91.24%] | 0/12 | +90.70% / +89.72% | +90.70% / +89.45% | +87.92% [+86.15%, +89.00%] | +0.00 | slower |
| Denied JIT | open/dynamic | -35.45% [-37.42%, -34.81%] | 12/12 | -35.42% / -35.79% | -35.10% / -36.60% | -35.10% [-36.48%, -34.51%] | +0.00 | faster |
| Denied AOT | bound/open | -0.33% [-1.29%, +1.12%] | 7/12 | -0.69% / +0.18% | +0.18% / -0.60% | -0.34% [-1.57%, +0.51%] | +0.00 | — |
| Denied AOT | open/seq | -15.99% [-16.63%, -15.42%] | 12/12 | -16.19% / -15.58% | -16.06% / -15.90% | -15.93% [-16.68%, -14.94%] | +0.00 | faster |
| Denied AOT | bound/seq | -15.87% [-17.33%, -15.07%] | 12/12 | -16.27% / -15.87% | -15.77% / -15.87% | -15.81% [-17.36%, -15.44%] | +0.00 | faster |
| Denied AOT | matched/dynamic | -3.02% [-4.78%, +1.71%] | 9/12 | -2.80% / -3.86% | -3.14% / -1.83% | -2.41% [-3.87%, +1.41%] | +0.00 | — |
| Denied AOT | bound/matched | +2.70% [+0.81%, +5.36%] | 2/12 | +2.79% / +2.11% | +2.70% / +2.09% | +2.65% [+0.87%, +4.66%] | +0.00 | — |
| Denied AOT | bound/direct | +97.71% [+96.26%, +105.51%] | 0/12 | +99.64% / +97.51% | +98.32% / +97.71% | +97.91% [+95.10%, +103.56%] | +0.00 | slower |
| Denied AOT | open/dynamic | +0.69% [-2.04%, +2.60%] | 4/12 | +1.08% / -1.53% | +0.76% / +0.69% | +1.11% [-0.73%, +2.52%] | +0.00 | — |
| Ready JIT | bound/open | -24.58% [-25.53%, -21.99%] | 12/12 | -23.89% / -24.99% | -24.31% / -24.58% | -23.48% [-24.54%, -21.68%] | -71.93 | faster |
| Ready JIT | open/seq | -34.41% [-36.43%, -32.92%] | 12/12 | -33.75% / -35.58% | -34.88% / -33.41% | -32.68% [-33.81%, -30.85%] | +0.00 | faster |
| Ready JIT | bound/seq | -50.06% [-51.20%, -48.90%] | 12/12 | -49.24% / -51.04% | -49.18% / -50.53% | -48.58% [-49.47%, -47.19%] | -71.93 | faster |
| Ready JIT | matched/dynamic | -12.24% [-14.35%, -10.79%] | 12/12 | -13.44% / -11.48% | -10.83% / -13.44% | -13.01% [-14.95%, -12.24%] | -71.93 | faster |
| Ready JIT | bound/matched | -33.69% [-34.82%, -31.34%] | 12/12 | -32.45% / -34.06% | -32.91% / -34.21% | -31.24% [-32.16%, -30.33%] | +0.00 | faster |
| Ready JIT | bound/direct | +75.52% [+68.52%, +80.49%] | 0/12 | +76.90% / +75.52% | +74.52% / +79.24% | +62.38% [+55.32%, +66.83%] | +0.00 | slower |
| Ready JIT | open/dynamic | -23.06% [-24.29%, -21.47%] | 12/12 | -22.64% / -23.06% | -23.51% / -21.77% | -22.19% [-22.66%, -20.63%] | +0.00 | faster |
| Ready AOT | bound/open | -19.85% [-21.92%, -19.62%] | 12/12 | -19.74% / -21.06% | -21.69% / -19.71% | -20.31% [-21.17%, -19.39%] | -71.93 | faster |
| Ready AOT | open/seq | -9.88% [-12.29%, -8.16%] | 12/12 | -8.66% / -10.64% | -10.72% / -9.08% | -9.30% [-10.32%, -8.52%] | +0.00 | faster |
| Ready AOT | bound/seq | -28.47% [-30.00%, -26.81%] | 12/12 | -27.44% / -29.09% | -29.13% / -27.03% | -27.70% [-28.58%, -26.91%] | -71.93 | faster |
| Ready AOT | matched/dynamic | -23.08% [-23.57%, -21.26%] | 12/12 | -22.51% / -23.17% | -23.37% / -21.55% | -21.50% [-22.18%, -21.14%] | -71.93 | faster |
| Ready AOT | bound/matched | -1.45% [-3.72%, -0.60%] | 12/12 | -0.86% / -1.92% | -1.92% / -0.69% | -2.51% [-3.79%, -1.56%] | +0.00 | — |
| Ready AOT | bound/direct | +96.09% [+91.74%, +97.53%] | 0/12 | +95.92% / +96.09% | +94.07% / +97.30% | +81.19% [+78.61%, +83.37%] | +0.00 | slower |
| Ready AOT | open/dynamic | -4.00% [-5.43%, -2.83%] | 12/12 | -3.73% / -4.19% | -4.19% / -3.93% | -4.64% [-4.91%, -3.21%] | +0.00 | — |
| Held JIT | bound/open | -2.55% [-3.57%, -1.76%] | 12/12 | -2.90% / -2.41% | -2.90% / -2.46% | -2.75% [-4.62%, -1.36%] | -79.93 | — |
| Held JIT | open/seq | +4.51% [+3.68%, +6.51%] | 0/12 | +4.81% / +4.36% | +5.23% / +4.29% | +5.05% [+4.09%, +7.12%] | -80.00 | — |
| Held JIT | bound/seq | +1.51% [+1.01%, +2.10%] | 0/12 | +1.37% / +1.72% | +1.28% / +1.72% | +2.06% [+1.36%, +2.66%] | -159.93 | — |
| Held JIT | matched/dynamic | -3.82% [-5.38%, -2.95%] | 12/12 | -3.92% / -3.82% | -3.82% / -4.46% | -3.20% [-4.14%, -2.07%] | -87.93 | — |
| Held JIT | bound/matched | +15.13% [+14.12%, +17.05%] | 0/12 | +15.35% / +15.13% | +15.13% / +15.35% | +13.91% [+13.21%, +15.01%] | -16.00 | slower |
| Held JIT | bound/direct | +136.95% [+133.73%, +138.95%] | 0/12 | +138.36% / +135.58% | +137.87% / +134.29% | +126.10% [+123.28%, +127.22%] | +136.00 | slower |
| Held JIT | open/dynamic | +14.22% [+11.18%, +15.57%] | 0/12 | +14.98% / +12.32% | +15.34% / +13.34% | +14.37% [+11.73%, +15.80%] | -24.00 | slower |
| Held AOT | bound/open | -7.43% [-8.47%, -6.93%] | 12/12 | -7.03% / -7.87% | -7.71% / -7.35% | -5.56% [-6.63%, -5.01%] | -79.93 | faster |
| Held AOT | open/seq | -5.53% [-6.66%, -3.98%] | 12/12 | -5.88% / -4.63% | -4.65% / -5.77% | -4.91% [-5.78%, -3.94%] | -80.00 | faster |
| Held AOT | bound/seq | -12.08% [-13.16%, -11.33%] | 12/12 | -12.56% / -12.01% | -11.77% / -12.98% | -10.41% [-12.12%, -9.23%] | -159.93 | faster |
| Held AOT | matched/dynamic | -11.82% [-12.52%, -10.51%] | 12/12 | -11.97% / -11.52% | -11.66% / -11.94% | -10.86% [-11.61%, -10.02%] | -87.93 | faster |
| Held AOT | bound/matched | +4.66% [+3.79%, +6.51%] | 0/12 | +4.18% / +6.42% | +5.24% / +4.14% | +4.47% [+3.39%, +6.80%] | -16.00 | — |
| Held AOT | bound/direct | +105.51% [+100.79%, +107.04%] | 0/12 | +104.24% / +106.36% | +105.54% / +104.83% | +102.37% [+101.25%, +104.69%] | +136.00 | slower |
| Held AOT | open/dynamic | +0.14% [-1.68%, +1.24%] | 6/12 | -1.03% / +1.17% | +0.14% / -0.09% | -1.27% [-2.51%, +1.46%] | -24.00 | — |

</details>

## Verified inputs and replay

Unsigned stage27 patch 3787b7274c7ee8a4654014379bd312134cde1cb1fd20b3ba9f82e531386ee9ba, tree efd2d4c7bc074b4700d2cf93c9f60330e0572745. The accepted runtime SHA-256 was 7677e31f2b6b37cd587aae32662f6036e223e2ae1b7c5796b0abc8e09f462f61 across all final callers. The ordinary Quote, shared Directory and Balance, and separate bound Quote DLL hashes begin f4fce8bf, 490c5db9 and ed092034. Each archive embeds the same compiler, application, check, host and proof pins. The external sign-off recorded 80 service observations, 184 dual outcomes, 384 transfers, lifetime, context, trace selection and fallback. The evidence archive pins those reports by digest. Replay verifies its own admission records and does not repeat external checks.

Use the harness tree and pinned anchor archives with Python 3.10+ from the repository root. The following commands do not launch services. The JSON outputs contain every paired estimate, range and order group.

~~~sh
dir=Benchmarks/ServiceIntegrated
python3 -B "$dir/slot23.py" | cmp - "$dir/Slot23.md"
pin=bfa4182641572bacaf9af96daa0ca5998be96d9e28b83eba92e3ad8d058baebb
python3 -B "$dir/integrate.py" --group ordinary --replay "$dir/slot23-ordinary.json.gz" --manifest-sha256 "$pin" --sha256 c140cac6be89371280186f0cd851206046df67a268e42d7e9559bf002a99b712 > slot23-ordinary.json
python3 -B "$dir/integrate.py" --group closed --replay "$dir/slot23-closed.json.gz" --manifest-sha256 "$pin" --sha256 5f7e3cce63fec8b698c0941bbe883e48a64639a2b5c41e786a31cac8076630a7 > slot23-closed.json
~~~
