# Quote comparison · act08

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot08.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.78 → 12.84 | 39.88 → 39.97 | 52.00 → 35.57 | -32.22% [-39.42%, -28.56%] | faster |
| quote-skip | AOT | 13.68 → 13.57 | 25.99 → 26.28 | 31.15 → 33.59 | +7.87% [+6.83%, +8.56%] | slower |
| quote-ready | JIT | 33.09 → 33.22 | 78.40 → 77.78 | 91.76 → 74.64 | -17.94% [-20.00%, -14.41%] | faster |
| quote-ready | AOT | 31.91 → 31.85 | 65.51 → 64.43 | 68.52 → 74.15 | +7.83% [+6.90%, +9.31%] | slower |
| quote-held | JIT | 162.42 → 163.05 | 316.56 → 315.56 | 343.36 → 356.31 | +4.00% [+2.92%, +4.69%] | — |
| quote-held | AOT | 83.24 → 83.77 | 166.64 → 167.75 | 181.31 → 185.67 | +1.95% [+1.13%, +3.30%] | — |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | +0.27% [-0.22%, +1.15%] | +0.13% [-1.88%, +1.96%] | -31.54% / -32.84% | -33.36% [-37.99%, -27.60%] |
| quote-skip | AOT | +0.02% [-3.36%, +2.10%] | +0.94% [-0.20%, +3.11%] | +8.34% / +7.28% | +7.43% [+6.72%, +8.82%] |
| quote-ready | JIT | +0.18% [-0.30%, +2.32%] | -1.00% [-2.19%, +0.59%] | -16.77% / -19.15% | -16.63% [-18.77%, -13.85%] |
| quote-ready | AOT | -0.60% [-2.18%, +2.90%] | -1.94% [-2.75%, -0.98%] | +8.55% / +7.64% | +7.72% [+7.26%, +8.79%] |
| quote-held | JIT | +0.44% [-1.02%, +2.18%] | -0.56% [-1.21%, +0.63%] | +4.16% / +3.96% | +3.02% [+1.75%, +3.35%] |
| quote-held | AOT | +0.57% [-1.06%, +1.32%] | +0.17% [-0.94%, +1.69%] | +2.46% / +1.58% | +3.47% [+3.08%, +4.53%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 2.741 [2.550, 2.915] | 0.886 [0.835, 0.945] | 12.36 → -4.46 | -16.64 [-19.77, -13.83] |
| quote-skip | AOT | 2.471 [2.433, 2.545] | 1.277 [1.261, 1.289] | 5.20 → 7.26 | 1.90 [1.57, 2.71] |
| quote-ready | JIT | 2.257 [2.211, 2.303] | 0.961 [0.951, 0.993] | 13.38 → -3.03 | -14.01 [-17.73, -12.96] |
| quote-ready | AOT | 2.340 [2.279, 2.359] | 1.151 [1.144, 1.163] | 2.95 → 9.73 | 6.99 [5.87, 12.52] |
| quote-held | JIT | 2.177 [2.149, 2.212] | 1.131 [1.121, 1.151] | 27.36 → 41.37 | 14.92 [7.12, 20.66] |
| quote-held | AOT | 2.223 [2.194, 2.251] | 1.107 [1.101, 1.118] | 15.02 → 17.79 | 3.13 [-0.25, 5.88] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1005 | 0.1001 → 0.1005 | 0.1001 → 0.1005 | +0.000427 [+0.000427, +0.000427] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1045 | 216.1041 → 216.1045 | 216.1041 → 216.1045 | +0.000427 [+0.000427, +0.000427] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 480.0050 | -40.000000 [-40.000000, -40.000000] |
| quote-held | AOT | 304.1041 → 304.1045 | 464.1041 → 464.1045 | 520.1041 → 480.1045 | -39.999573 [-39.999573, -39.999573] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 77.51% to 87.77% idle, median 83.87%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 3e1e98db4d3e360abfe5326cab72205bd63bf5519fe565a06873b4d5d05271a6 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | 7c4d08f91bfef47b5daf89fa566b3c8646484e487954fc0aa83f175dd31cc0ca |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot08.json.gz" 94423d2b30c94eb8885778404b26227202d7690f8f45d75d6eb7118ac8ea7e4f abb6840920f9cc49fdfe2e33a8635f42389d6efa35b7c7caa8137f026c6c346d
python3 -B "$dir/series.py" --replay "$dir/slot08.json.gz" --sha256 94423d2b30c94eb8885778404b26227202d7690f8f45d75d6eb7118ac8ea7e4f
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
