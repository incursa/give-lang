# Quote comparison · direct17

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot17.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.82 → 12.77 | 39.64 → 40.12 | 52.55 → 61.58 | +16.98% [+13.98%, +20.23%] | slower |
| quote-skip | AOT | 13.44 → 13.78 | 26.13 → 26.70 | 31.23 → 29.30 | -6.39% [-8.61%, -3.54%] | faster |
| quote-ready | JIT | 32.93 → 33.06 | 77.88 → 78.00 | 91.45 → 128.08 | +40.27% [+37.27%, +41.77%] | slower |
| quote-ready | AOT | 31.49 → 32.08 | 65.47 → 64.77 | 69.19 → 73.38 | +6.57% [+4.44%, +7.52%] | slower |
| quote-held | JIT | 163.21 → 161.93 | 314.10 → 315.26 | 343.93 → 288.35 | -16.37% [-17.31%, -15.22%] | faster |
| quote-held | AOT | 83.37 → 84.65 | 167.38 → 168.09 | 181.70 → 150.90 | -17.22% [-18.27%, -15.47%] | faster |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.23% [-0.81%, +0.34%] | +0.95% [-1.31%, +2.92%] | +17.68% / +16.98% | +17.34% [+13.48%, +20.42%] |
| quote-skip | AOT | +1.81% [-1.68%, +5.45%] | +1.83% [+0.72%, +5.40%] | -4.49% / -8.06% | -6.45% [-8.26%, -2.85%] |
| quote-ready | JIT | -0.62% [-1.61%, +1.73%] | +0.59% [-0.30%, +1.98%] | +39.11% / +40.27% | +38.01% [+37.22%, +39.44%] |
| quote-ready | AOT | +1.54% [+0.11%, +2.50%] | -0.93% [-2.06%, +0.14%] | +5.40% / +7.10% | +5.34% [+4.01%, +7.73%] |
| quote-held | JIT | -0.86% [-1.81%, +0.52%] | +0.29% [-0.38%, +0.84%] | -15.22% / -16.85% | -16.31% [-17.37%, -15.06%] |
| quote-held | AOT | +1.96% [-0.17%, +3.16%] | +0.05% [-1.20%, +2.05%] | -17.17% / -17.22% | -16.21% [-17.31%, -14.81%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 4.840 [4.749, 4.889] | 1.539 [1.526, 1.552] | 12.54 → 21.66 | 8.35 [7.44, 10.25] |
| quote-skip | AOT | 2.151 [2.089, 2.202] | 1.097 [1.063, 1.105] | 5.20 → 2.62 | -3.02 [-3.63, -1.75] |
| quote-ready | JIT | 3.882 [3.835, 3.927] | 1.636 [1.601, 1.657] | 13.35 → 49.69 | 35.90 [33.73, 37.13] |
| quote-ready | AOT | 2.273 [2.236, 2.329] | 1.130 [1.106, 1.152] | 3.76 → 8.51 | 5.27 [2.96, 7.60] |
| quote-held | JIT | 1.772 [1.762, 1.798] | 0.915 [0.904, 0.929] | 29.45 → -26.95 | -59.00 [-62.54, -51.26] |
| quote-held | AOT | 1.778 [1.744, 1.822] | 0.887 [0.880, 0.922] | 14.70 → -19.06 | -33.48 [-35.39, -28.06] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1010 | 0.1001 → 0.1010 | 0.1001 → 0.1010 | +0.000916 [+0.000916, +0.000916] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1050 | 216.1041 → 216.1050 | 216.1041 → 216.1050 | +0.000916 [+0.000916, +0.000916] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 304.0050 | -216.000000 [-216.000000, -216.000000] |
| quote-held | AOT | 304.1041 → 304.1050 | 464.1041 → 464.1050 | 520.1041 → 304.1050 | -215.999084 [-215.999084, -215.999084] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 80.80% to 88.20% idle, median 86.50%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d → 734785cdeeb710d12eced57ec3c34795293352806e796d58f413bad10cd3ac92 | a0978998870b44ac8908c6b84ac2b94caa3c66b2905bb7ba0ccb0feaaf0e42fd | 2101c747458a91c64dbafaa3fc1d54a7238c0206aa55dcfd2b05f60189570aa1 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot17.json.gz" 788539d9db35a5de1cf83e9fa4d311438db799d305b2cf001c4134adefea3138 11b7c9edd169735f124b48620c4f57dc8fe5116b249535d50316d6f204414703
python3 -B "$dir/series.py" --replay "$dir/slot17.json.gz" --sha256 788539d9db35a5de1cf83e9fa4d311438db799d305b2cf001c4134adefea3138
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
