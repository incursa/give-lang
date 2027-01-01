# Slot 22 · Two independent Balance reads

[Protocol](Protocol.md) · [Inspection](retained.txt) · [Controls](../ServiceBalance/README.md) · [Raw evidence](slot22.json.gz)

**The revised join saved 32 managed bytes per held request in all 24 same-slot pairs with desc18.** Allocation fell from about 1,464 to 1,432 B on both deployments. Completed calls skip Join and remained at 432 B. The measured allocation change is net of all state and task costs.

**No incremental time change passed the 5% screen.** Held JIT changed −0.30% and held Native AOT +1.13%, both with intervals spanning parity. Held AOT reversed between odd and even blocks. Both actual build-first groups were slower on AOT. Cached JIT flipped with order. Cached AOT was 1.35% slower with an interval above parity even though that case skips Join. The controls also moved, so these observations cannot assign the small differences to the changed call.

**Against seq the complete candidate was faster in all 48 pairs.** Cached time fell 65.96% on JIT and 61.39% on AOT. Held time fell 18.37% and 16.99% respectively. Those differences include pairFive and desc18. The held service still took 1.535× and 2.237× the isolated C# time and allocated 400 B more than matched and 1,120 B more than direct.

## Paired comparisons across builds

Each row compares the left build with the right within 12 blocks. Negative values favor the left. Time uses paired ratios of process medians of batch means. Brackets give positions 3 and 10 sorted. The odd and even groups differ from actual build order on the secondary contrasts. Left first and right first each contain six pairs. Flags require an absolute median change of at least 5% with the interval excluding parity. Only the Give rows comparing either optimized build with seq met this screen. The largest absolute C# change was +4.57% for cached direct AOT on desc18 vs seq.

| Work | Builds | Arm | Time change | Odd / even | Left first / right first | CPU change | Δ B | Faster pairs | Flag |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| Cached JIT | join22 / seq | give | -65.96% [-66.35%, -64.77%] | -65.96% / -65.42% | -65.42% / -65.96% | -62.95% [-63.57%, -62.43%] | -1104.00 | 12/12 | faster |
| Cached AOT | join22 / seq | give | -61.39% [-61.95%, -60.96%] | -61.39% / -61.48% | -61.48% / -61.39% | -59.62% [-59.87%, -59.52%] | -1039.99 | 12/12 | faster |
| Held JIT | join22 / seq | give | -18.37% [-18.77%, -17.33%] | -18.48% / -17.78% | -17.78% / -18.48% | -18.05% [-18.63%, -17.22%] | -1064.00 | 12/12 | faster |
| Held AOT | join22 / seq | give | -16.99% [-19.66%, -15.93%] | -16.99% / -17.01% | -17.01% / -16.99% | -16.44% [-18.97%, -15.78%] | -999.99 | 12/12 | faster |
| Cached JIT | join22 / seq | matched | +0.13% [-3.12%, +1.07%] | -1.18% / +0.69% | +0.69% / -1.18% | -0.40% [-2.11%, +0.66%] | +0.00 | 5/12 | — |
| Cached AOT | join22 / seq | matched | +1.92% [+0.59%, +3.87%] | +3.13% / +0.88% | +0.88% / +3.13% | +0.93% [+0.63%, +2.71%] | +0.00 | 1/12 | — |
| Held JIT | join22 / seq | matched | +0.42% [-1.64%, +0.97%] | +0.43% / +0.31% | +0.31% / +0.43% | +0.22% [-1.63%, +1.04%] | +0.00 | 3/12 | — |
| Held AOT | join22 / seq | matched | +0.15% [-1.08%, +1.76%] | -0.52% / +0.68% | +0.68% / -0.52% | +0.37% [-0.68%, +1.81%] | +0.00 | 5/12 | — |
| Cached JIT | join22 / seq | direct | +1.68% [-0.66%, +4.50%] | -0.11% / +2.45% | +2.45% / -0.11% | +2.02% [+0.61%, +6.69%] | +0.00 | 5/12 | — |
| Cached AOT | join22 / seq | direct | +3.23% [+2.14%, +4.35%] | +4.21% / +2.47% | +2.47% / +4.21% | +3.79% [+2.91%, +4.80%] | +0.00 | 2/12 | — |
| Held JIT | join22 / seq | direct | +0.15% [-1.73%, +1.32%] | -1.11% / +1.19% | +1.19% / -1.11% | +0.16% [-1.50%, +0.92%] | +0.00 | 5/12 | — |
| Held AOT | join22 / seq | direct | +2.19% [+0.20%, +4.34%] | +2.28% / +2.19% | +2.19% / +2.28% | +2.26% [+0.23%, +4.46%] | +0.00 | 2/12 | — |
| Cached JIT | join22 / desc18 | give | -0.79% [-1.40%, +1.53%] | -1.07% / +0.19% | +0.04% / -0.92% | -0.97% [-1.63%, -0.39%] | +0.00 | 7/12 | — |
| Cached AOT | join22 / desc18 | give | +1.35% [+0.34%, +2.25%] | +1.35% / +1.07% | +0.74% / +1.68% | +1.07% [+0.92%, +1.25%] | +0.00 | 2/12 | — |
| Held JIT | join22 / desc18 | give | -0.30% [-0.81%, +0.31%] | -0.05% / -0.68% | -0.24% / -0.30% | -0.32% [-1.46%, +0.17%] | -32.00 | 7/12 | — |
| Held AOT | join22 / desc18 | give | +1.13% [-0.48%, +2.96%] | -0.46% / +1.80% | +2.45% / +0.11% | +1.49% [-0.48%, +3.10%] | -32.00 | 4/12 | — |
| Cached JIT | join22 / desc18 | matched | +0.04% [-0.70%, +2.36%] | -0.13% / +0.24% | -0.25% / +0.09% | +0.40% [-0.30%, +1.18%] | +0.00 | 6/12 | — |
| Cached AOT | join22 / desc18 | matched | +0.71% [-0.40%, +2.18%] | +1.56% / -0.10% | +1.07% / +0.66% | +0.04% [-0.70%, +1.53%] | +0.00 | 6/12 | — |
| Held JIT | join22 / desc18 | matched | -0.71% [-1.43%, +0.19%] | -0.27% / -1.09% | -1.02% / -0.34% | -0.63% [-1.28%, +0.88%] | +0.00 | 7/12 | — |
| Held AOT | join22 / desc18 | matched | -0.53% [-2.25%, +1.27%] | -1.36% / +1.23% | -0.53% / +0.08% | +0.41% [-1.49%, +2.00%] | +0.00 | 7/12 | — |
| Cached JIT | join22 / desc18 | direct | +1.00% [-0.42%, +3.23%] | +0.34% / +1.58% | +0.90% / +1.84% | +1.34% [-0.53%, +3.47%] | +0.00 | 3/12 | — |
| Cached AOT | join22 / desc18 | direct | -0.28% [-1.70%, +1.13%] | -0.37% / -0.19% | +0.66% / -1.12% | +0.22% [-0.84%, +1.20%] | +0.00 | 8/12 | — |
| Held JIT | join22 / desc18 | direct | -0.41% [-4.09%, +0.24%] | -1.50% / +0.17% | +0.24% / -2.97% | -0.40% [-3.25%, +0.02%] | +0.00 | 7/12 | — |
| Held AOT | join22 / desc18 | direct | -0.52% [-1.48%, +2.85%] | +1.25% / -0.80% | -0.93% / +2.76% | +0.35% [-1.89%, +2.98%] | +0.00 | 8/12 | — |
| Cached JIT | desc18 / seq | give | -65.51% [-66.32%, -65.02%] | -66.16% / -65.41% | -65.20% / -65.77% | -62.59% [-63.62%, -61.93%] | -1104.00 | 12/12 | faster |
| Cached AOT | desc18 / seq | give | -62.18% [-62.46%, -61.70%] | -62.06% / -62.38% | -61.93% / -62.25% | -60.12% [-60.37%, -59.68%] | -1039.99 | 12/12 | faster |
| Held JIT | desc18 / seq | give | -18.15% [-18.65%, -16.65%] | -18.44% / -16.93% | -17.54% / -18.27% | -17.78% [-18.09%, -16.30%] | -1032.00 | 12/12 | faster |
| Held AOT | desc18 / seq | give | -18.22% [-20.22%, -16.56%] | -17.45% / -19.47% | -17.83% / -18.61% | -17.74% [-19.99%, -16.74%] | -967.99 | 12/12 | faster |
| Cached JIT | desc18 / seq | matched | +0.03% [-5.19%, +1.50%] | -2.29% / +0.09% | +0.06% / -0.45% | -0.85% [-3.47%, +0.11%] | +0.00 | 6/12 | — |
| Cached AOT | desc18 / seq | matched | +1.06% [+0.25%, +1.87%] | +1.20% / +1.04% | +1.06% / +1.19% | +1.05% [+0.30%, +1.88%] | +0.00 | 2/12 | — |
| Held JIT | desc18 / seq | matched | +1.04% [-1.24%, +2.40%] | +0.71% / +1.21% | +0.57% / +1.25% | +0.37% [-1.23%, +1.58%] | +0.00 | 3/12 | — |
| Held AOT | desc18 / seq | matched | +0.72% [-2.12%, +2.57%] | +1.08% / -0.28% | -0.28% / +1.42% | +0.36% [-2.08%, +3.05%] | +0.00 | 5/12 | — |
| Cached JIT | desc18 / seq | direct | +0.97% [-1.74%, +3.42%] | -0.34% / +1.86% | +0.99% / +0.44% | +0.99% [-2.01%, +4.63%] | +0.00 | 5/12 | — |
| Cached AOT | desc18 / seq | direct | +4.57% [-0.09%, +6.15%] | +5.16% / +1.03% | +3.58% / +4.57% | +3.45% [+0.96%, +5.55%] | +0.00 | 3/12 | — |
| Held JIT | desc18 / seq | direct | +1.11% [-0.45%, +4.12%] | +0.74% / +1.11% | +1.54% / -0.17% | +1.01% [-0.17%, +2.42%] | +0.00 | 3/12 | — |
| Held AOT | desc18 / seq | direct | +1.08% [-0.13%, +3.80%] | +0.88% / +2.30% | +1.08% / +1.54% | +1.37% [+0.14%, +3.59%] | +0.00 | 3/12 | — |

## Absolute work and same-build controls

Values are medians per request in direct C#, matched C#, Give order. CPU is process CPU. Ratios use paired blocks. Direct C# lacks matched isolation and full error handling. Individual timestamp readings stay separate because the clock is quantized.

| Work | Build | Time ns | CPU ns | Managed B | Matched / direct | Give / matched | Give / direct |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Cached JIT | seq | 28.37 / 79.41 / 257.93 | 30.64 / 87.09 / 258.85 | 72.01 / 432.01 / 1536.00 | 2.779× | 3.255× | 9.098× |
| Cached JIT | desc18 | 28.71 / 78.96 / 88.85 | 30.78 / 86.06 / 96.12 | 72.01 / 432.01 / 432.01 | 2.730× | 1.130× | 3.111× |
| Cached JIT | join22 | 28.93 / 79.65 / 88.65 | 31.38 / 86.72 / 95.21 | 72.01 / 432.01 / 432.01 | 2.712× | 1.119× | 3.008× |
| Cached AOT | seq | 26.26 / 84.25 / 254.08 | 27.19 / 91.13 / 257.37 | 72.10 / 432.10 / 1472.10 | 3.196× | 3.023× | 9.707× |
| Cached AOT | desc18 | 27.21 / 85.63 / 96.89 | 28.31 / 92.75 / 102.70 | 72.10 / 432.10 / 432.10 | 3.132× | 1.128× | 3.545× |
| Cached AOT | join22 | 27.21 / 86.85 / 97.90 | 28.27 / 93.11 / 103.78 | 72.10 / 432.10 / 432.10 | 3.188× | 1.136× | 3.600× |
| Held JIT | seq | 204.21 / 685.55 / 1297.17 | 213.82 / 692.16 / 1299.06 | 312.01 / 1032.00 / 2496.00 | 3.356× | 1.884× | 6.342× |
| Held JIT | desc18 | 205.72 / 692.27 / 1062.14 | 215.31 / 697.49 / 1070.43 | 312.01 / 1032.00 / 1464.00 | 3.365× | 1.545× | 5.177× |
| Held JIT | join22 | 204.60 / 688.40 / 1059.72 | 213.81 / 693.02 / 1063.97 | 312.01 / 1032.00 / 1432.00 | 3.369× | 1.535× | 5.179× |
| Held AOT | seq | 98.16 / 345.86 / 940.26 | 105.59 / 348.82 / 941.19 | 312.10 / 1032.10 / 2432.09 | 3.523× | 2.713× | 9.609× |
| Held AOT | desc18 | 100.34 / 346.27 / 762.95 | 107.22 / 350.17 / 767.12 | 312.10 / 1032.10 / 1464.10 | 3.475× | 2.200× | 7.645× |
| Held AOT | join22 | 100.19 / 349.57 / 770.70 | 107.60 / 352.21 / 778.17 | 312.10 / 1032.10 / 1432.10 | 3.468× | 2.237× | 7.696× |

## Capture and scope

All 720 controls, 36 ordered traversals and 432 fresh launches passed. The 6,912 measured batches covered 56,623,104 requests. With Asset held, the caller observed both providers admitted, Offset settled and the exported result pending before one release. Cached reads completed without suspension. Both cases used 2,048 distinct accounts per traversal. No claim about parallel CPU work, a forced thread switch or network waits follows.

Apple M4 Pro, SDK 10.0.302, .NET 10.0.16 arm64, one logical processor and tiering disabled. Finder and mediaanalysisd were reported near one core each before launch. Aggregate second readings at block boundaries ranged from 68.39% to 82.36% idle with median 76.88%. No filtering or retries. Snapshots cannot identify process-level interference. Intervals are exploratory without multiplicity adjustment. No historical measurements were pooled.

Manifest SHA-256 b65efb167cc84ea441d0e0d7208c655948408ac1e43dcc363225a64bee45204c. Bundle SHA-256 b6eb19fde5deeff958009a9b1ecdc1c7893bfea517529b7470939847c098cc60. Offline replay returns all observations, ranges, within-build differences, first traversals and order groups.

~~~sh
dir=Benchmarks/ServiceJoin
python3 -B "$dir/slot22.py"
python3 -B "$dir/join.py" --replay "$dir/slot22.json.gz" --sha256 b6eb19fde5deeff958009a9b1ecdc1c7893bfea517529b7470939847c098cc60
~~~
