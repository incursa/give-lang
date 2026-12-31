# Quote comparison · shared09

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot09.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.83 → 12.77 | 39.83 → 39.49 | 52.33 → 73.27 | +40.43% [+37.72%, +42.60%] | slower |
| quote-skip | AOT | 13.48 → 13.62 | 26.21 → 26.39 | 31.14 → 33.88 | +8.73% [+7.67%, +9.86%] | slower |
| quote-ready | JIT | 33.04 → 33.38 | 78.27 → 78.06 | 91.84 → 155.60 | +70.29% [+68.48%, +73.97%] | slower |
| quote-ready | AOT | 31.96 → 31.62 | 65.07 → 65.48 | 68.66 → 80.52 | +17.61% [+16.42%, +18.70%] | slower |
| quote-held | JIT | 162.21 → 163.85 | 314.59 → 313.56 | 343.48 → 329.77 | -4.21% [-5.73%, -2.82%] | — |
| quote-held | AOT | 82.65 → 84.09 | 167.88 → 166.20 | 180.94 → 164.33 | -8.82% [-10.09%, -7.95%] | faster |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.30% [-0.67%, -0.08%] | -1.11% [-2.42%, +1.34%] | +40.49% / +40.43% | +40.07% [+37.93%, +42.98%] |
| quote-skip | AOT | +1.10% [-1.54%, +3.52%] | +0.31% [-1.47%, +2.64%] | +8.96% / +8.66% | +8.81% [+7.91%, +9.33%] |
| quote-ready | JIT | -0.27% [-0.95%, +2.11%] | -0.77% [-2.14%, +2.17%] | +70.27% / +72.03% | +66.08% [+63.66%, +68.18%] |
| quote-ready | AOT | -1.07% [-2.04%, -0.11%] | +0.69% [-0.51%, +1.23%] | +17.62% / +17.52% | +16.71% [+15.49%, +17.44%] |
| quote-held | JIT | -0.20% [-0.97%, +2.62%] | +0.17% [-1.93%, +1.04%] | -3.77% / -4.38% | -3.14% [-5.02%, -2.27%] |
| quote-held | AOT | +1.58% [+0.57%, +3.17%] | -1.43% [-2.54%, +1.19%] | -9.38% / -8.53% | -8.31% [-9.42%, -6.87%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 5.751 [5.696, 5.789] | 1.855 [1.811, 1.899] | 12.61 → 33.57 | 21.61 [18.53, 22.88] |
| quote-skip | AOT | 2.485 [2.415, 2.539] | 1.288 [1.266, 1.310] | 5.03 → 7.55 | 2.42 [2.01, 3.34] |
| quote-ready | JIT | 4.670 [4.575, 4.793] | 2.008 [1.971, 2.018] | 12.89 → 77.96 | 65.33 [61.36, 67.01] |
| quote-ready | AOT | 2.566 [2.521, 2.592] | 1.229 [1.217, 1.245] | 3.58 → 14.97 | 11.51 [10.06, 12.58] |
| quote-held | JIT | 2.013 [1.981, 2.042] | 1.048 [1.044, 1.057] | 28.86 → 15.06 | -12.94 [-20.63, -9.79] |
| quote-held | AOT | 1.957 [1.918, 1.995] | 0.995 [0.975, 1.004] | 13.07 → -0.83 | -12.80 [-18.53, -11.53] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1010 | 0.1001 → 0.1010 | 0.1001 → 0.1010 | +0.000916 [+0.000916, +0.000916] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1050 | 216.1041 → 216.1050 | 216.1041 → 216.1050 | +0.000916 [+0.000916, +0.000916] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 360.0050 | -160.000000 [-160.000000, -160.000000] |
| quote-held | AOT | 304.1041 → 304.1050 | 464.1041 → 464.1050 | 520.1041 → 360.1050 | -159.999084 [-159.999084, -159.999084] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 82.51% to 94.90% idle, median 87.34%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → 22d755087051a6773a0fd25b6da300b8cebfc23e1b2e673f87f072b8ab01e52f | b52fa9e4058b8e0fe714c8ab1e8b62fe93fe726dc1c47b8aa997c342e0337026 | 0e5d6211019a9e0efa6dcca31b2e46ce10578d9a4b1b133d358add39c1016ae2 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot09.json.gz" e6de44b196f913b90677d579bf53b44bf0c5dca75458ce5f2d26515127e79a38 262d526c8285d620c4fbeb8b990a78f8b0c69fa8a9bc2bafd8515ecb5d383941
python3 -B "$dir/series.py" --replay "$dir/slot09.json.gz" --sha256 e6de44b196f913b90677d579bf53b44bf0c5dca75458ce5f2d26515127e79a38
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
