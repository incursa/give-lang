# Quote comparison · trace07

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot07.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.86 → 12.89 | 39.94 → 39.70 | 52.20 → 48.02 | -8.09% [-10.08%, -6.59%] | faster |
| quote-skip | AOT | 13.67 → 13.56 | 26.01 → 27.02 | 31.10 → 29.17 | -6.33% [-6.95%, -5.79%] | faster |
| quote-ready | JIT | 33.83 → 33.61 | 79.22 → 79.11 | 91.21 → 85.05 | -6.84% [-8.61%, -6.43%] | faster |
| quote-ready | AOT | 31.68 → 32.03 | 65.01 → 65.08 | 68.85 → 64.43 | -5.92% [-7.68%, -4.48%] | faster |
| quote-held | JIT | 163.43 → 163.74 | 317.31 → 316.16 | 341.76 → 336.63 | -1.45% [-2.87%, -0.66%] | — |
| quote-held | AOT | 83.81 → 83.07 | 169.12 → 166.13 | 181.82 → 172.38 | -5.36% [-7.27%, -2.38%] | faster |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | +0.20% [-0.27%, +0.81%] | -0.80% [-2.41%, +0.71%] | -8.09% / -7.98% | -8.16% [-10.60%, -5.99%] |
| quote-skip | AOT | -0.96% [-6.73%, +1.80%] | +2.36% [+0.72%, +5.73%] | -5.91% / -6.66% | -6.32% [-7.15%, -5.66%] |
| quote-ready | JIT | -0.85% [-5.41%, +1.66%] | -0.34% [-1.80%, +2.86%] | -6.51% / -7.21% | -7.33% [-7.78%, -5.97%] |
| quote-ready | AOT | +1.47% [-0.87%, +3.97%] | +0.73% [-2.12%, +2.76%] | -6.75% / -5.92% | -5.58% [-6.96%, -4.81%] |
| quote-held | JIT | +0.13% [-1.14%, +0.62%] | -0.07% [-1.43%, +0.62%] | -1.21% / -1.97% | -2.38% [-4.50%, -0.97%] |
| quote-held | AOT | +0.22% [-1.63%, +1.02%] | -1.50% [-3.15%, -0.20%] | -2.99% / -6.35% | -5.12% [-7.31%, -2.73%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 3.717 [3.694, 3.758] | 1.208 [1.202, 1.218] | 12.62 → 8.19 | -4.29 [-5.05, -3.15] |
| quote-skip | AOT | 2.154 [2.093, 2.189] | 1.084 [1.065, 1.093] | 5.07 → 2.25 | -2.68 [-3.55, -1.97] |
| quote-ready | JIT | 2.524 [2.505, 2.591] | 1.081 [1.054, 1.102] | 13.26 → 6.35 | -6.20 [-8.28, -4.38] |
| quote-ready | AOT | 2.018 [2.006, 2.054] | 0.991 [0.971, 1.032] | 3.63 → -0.61 | -4.69 [-5.92, -0.84] |
| quote-held | JIT | 2.065 [2.014, 2.086] | 1.063 [1.054, 1.078] | 25.16 → 20.02 | -5.38 [-10.56, -1.37] |
| quote-held | AOT | 2.079 [2.034, 2.098] | 1.034 [1.021, 1.051] | 12.57 → 5.68 | -5.92 [-11.32, -3.43] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1008 | 0.1001 → 0.1008 | 0.1001 → 0.1008 | +0.000732 [+0.000732, +0.000732] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1048 | 216.1041 → 216.1048 | 216.1041 → 216.1048 | +0.000732 [+0.000732, +0.000732] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 448.0050 | -72.000000 [-72.000000, -72.000000] |
| quote-held | AOT | 304.1041 → 304.1048 | 464.1041 → 464.1048 | 520.1041 → 448.1048 | -71.999268 [-71.999268, -71.999268] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 79.88% to 90.54% idle, median 85.22%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 | 69e07702ce850ab47a0beeb319056aeff390b17fe9ca33d16ee41f710f1b8791 | 470612c57fdd6ae4d60f659a482dda97149c3a410461d617060d2dab39528dc9 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot07.json.gz" 3b2c09fe756823f6518ed561df3688194f6b4f67c5f55e9f54ac7f994c794af4 012e07bbf4f7a249e92a42c9b0048970a22aff8e56c08be274ea09161578a89e
python3 -B "$dir/series.py" --replay "$dir/slot07.json.gz" --sha256 3b2c09fe756823f6518ed561df3688194f6b4f67c5f55e9f54ac7f994c794af4
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
