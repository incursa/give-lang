# Quote comparison · guard12

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot12.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.83 → 12.86 | 39.58 → 39.34 | 52.75 → 44.21 | -15.91% [-16.90%, -14.39%] | faster |
| quote-skip | AOT | 13.54 → 13.79 | 26.17 → 26.43 | 31.09 → 26.64 | -14.33% [-15.20%, -12.83%] | faster |
| quote-ready | JIT | 33.13 → 33.68 | 77.74 → 78.06 | 92.11 → 81.43 | -10.63% [-12.35%, -9.24%] | faster |
| quote-ready | AOT | 31.87 → 31.84 | 65.27 → 64.87 | 68.62 → 61.95 | -9.67% [-11.00%, -9.07%] | faster |
| quote-held | JIT | 162.68 → 161.99 | 314.64 → 313.83 | 343.60 → 333.49 | -3.07% [-3.51%, -1.85%] | — |
| quote-held | AOT | 83.25 → 83.31 | 168.54 → 165.45 | 181.84 → 170.80 | -6.36% [-8.17%, -4.91%] | faster |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | +0.04% [-0.22%, +0.80%] | -0.09% [-2.09%, +0.12%] | -15.65% / -16.21% | -15.61% [-16.95%, -14.44%] |
| quote-skip | AOT | +1.44% [-4.91%, +2.12%] | +1.35% [-0.31%, +2.16%] | -13.98% / -14.71% | -14.35% [-15.29%, -13.09%] |
| quote-ready | JIT | +0.82% [-0.77%, +4.48%] | +0.42% [-0.36%, +1.71%] | -10.54% / -10.66% | -10.43% [-11.62%, -8.48%] |
| quote-ready | AOT | -0.21% [-1.43%, +1.14%] | -0.88% [-1.69%, +0.10%] | -9.67% / -10.05% | -9.24% [-10.47%, -8.64%] |
| quote-held | JIT | -0.26% [-1.45%, +0.97%] | +0.56% [-1.10%, +0.88%] | -2.64% / -3.14% | -2.91% [-4.56%, -1.66%] |
| quote-held | AOT | -0.35% [-2.12%, +2.14%] | -1.55% [-3.05%, -0.14%] | -5.74% / -6.55% | -5.75% [-8.02%, -4.55%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 3.449 [3.412, 3.461] | 1.128 [1.113, 1.134] | 12.85 → 5.05 | -8.10 [-8.93, -7.54] |
| quote-skip | AOT | 1.940 [1.901, 2.029] | 1.006 [0.999, 1.010] | 5.16 → 0.16 | -4.88 [-5.29, -4.39] |
| quote-ready | JIT | 2.436 [2.390, 2.491] | 1.045 [1.027, 1.059] | 14.31 → 3.47 | -10.54 [-12.72, -8.49] |
| quote-ready | AOT | 1.941 [1.924, 1.969] | 0.954 [0.943, 0.975] | 3.45 → -2.98 | -5.64 [-7.29, -4.07] |
| quote-held | JIT | 2.049 [2.021, 2.082] | 1.059 [1.040, 1.077] | 27.83 → 18.86 | -11.53 [-14.66, -2.85] |
| quote-held | AOT | 2.061 [2.022, 2.093] | 1.030 [1.018, 1.055] | 13.43 → 4.98 | -8.74 [-13.52, -4.96] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1008 | 0.1001 → 0.1008 | 0.1001 → 0.1008 | +0.000732 [+0.000732, +0.000732] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1048 | 216.1041 → 216.1048 | 216.1041 → 216.1048 | +0.000732 [+0.000732, +0.000732] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 440.0050 | -80.000000 [-80.000000, -80.000000] |
| quote-held | AOT | 304.1041 → 304.1048 | 464.1041 → 464.1048 | 520.1041 → 440.1048 | -79.999268 [-79.999268, -79.999268] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 80.92% to 93.37% idle, median 87.25%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d | f4fce8bf75dc9ed4f6b1b6b9ecdbf1411f52b358e39aa53784c2218f072b3bad | 470612c57fdd6ae4d60f659a482dda97149c3a410461d617060d2dab39528dc9 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot12.json.gz" cdf20cc31f2db5ea1810ccdcb22539ec40892760e2825481b8c8e5399cc3d7f4 e19e5efa1448e7a413c7398f87c196c151ea00218f178f1b0596a15546266860
python3 -B "$dir/series.py" --replay "$dir/slot12.json.gz" --sha256 cdf20cc31f2db5ea1810ccdcb22539ec40892760e2825481b8c8e5399cc3d7f4
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
