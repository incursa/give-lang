# Quote comparison · guardact13

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot13.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.75 → 12.72 | 39.44 → 39.05 | 52.46 → 25.52 | -51.18% [-52.18%, -50.76%] | faster |
| quote-skip | AOT | 13.73 → 13.47 | 26.08 → 26.28 | 31.18 → 29.03 | -6.78% [-7.31%, -6.40%] | faster |
| quote-ready | JIT | 33.54 → 32.96 | 78.44 → 77.74 | 91.46 → 62.32 | -31.98% [-33.87%, -30.96%] | faster |
| quote-ready | AOT | 31.47 → 31.80 | 65.31 → 64.49 | 68.82 → 67.78 | -1.69% [-2.36%, -0.67%] | — |
| quote-held | JIT | 162.30 → 162.54 | 313.36 → 316.41 | 342.25 → 343.70 | +0.58% [-0.45%, +1.60%] | — |
| quote-held | AOT | 82.85 → 84.35 | 168.77 → 166.20 | 180.97 → 177.17 | -2.40% [-4.73%, -1.55%] | — |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.48% [-1.10%, +0.22%] | -0.48% [-2.03%, +1.39%] | -50.97% / -51.44% | -51.24% [-52.18%, -50.46%] |
| quote-skip | AOT | -1.35% [-3.46%, +0.15%] | +1.13% [-1.56%, +1.45%] | -6.82% / -6.74% | -6.73% [-7.31%, -6.15%] |
| quote-ready | JIT | -1.40% [-3.16%, +0.49%] | -0.36% [-2.01%, +1.32%] | -32.13% / -31.61% | -30.30% [-31.28%, -29.61%] |
| quote-ready | AOT | +0.83% [+0.10%, +3.11%] | -1.33% [-2.09%, +0.22%] | -1.37% / -1.98% | -0.86% [-2.03%, -0.08%] |
| quote-held | JIT | +0.19% [-0.77%, +1.07%] | +1.36% [-0.51%, +1.98%] | +0.13% / +1.09% | -0.56% [-1.05%, +0.69%] |
| quote-held | AOT | +0.90% [-0.79%, +3.87%] | -0.92% [-3.39%, -0.06%] | -3.05% / -2.30% | -2.09% [-5.38%, -1.01%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 2.007 [2.000, 2.011] | 0.649 [0.641, 0.661] | 12.75 → -13.67 | -26.71 [-27.96, -25.59] |
| quote-skip | AOT | 2.150 [2.104, 2.184] | 1.104 [1.098, 1.110] | 5.12 → 2.73 | -2.41 [-2.64, -1.94] |
| quote-ready | JIT | 1.882 [1.824, 1.906] | 0.787 [0.777, 0.807] | 12.70 → -16.54 | -28.96 [-30.64, -27.47] |
| quote-ready | AOT | 2.122 [2.100, 2.138] | 1.045 [1.038, 1.058] | 3.47 → 2.90 | -0.48 [-1.15, 0.21] |
| quote-held | JIT | 2.119 [2.077, 2.129] | 1.087 [1.078, 1.091] | 27.97 → 27.33 | -0.89 [-5.24, 2.53] |
| quote-held | AOT | 2.096 [2.069, 2.120] | 1.059 [1.043, 1.075] | 12.93 → 9.90 | -2.77 [-7.41, -0.21] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1014 | 0.1001 → 0.1014 | 0.1001 → 0.1014 | +0.001282 [+0.001282, +0.001282] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1053 | 216.1041 → 216.1053 | 216.1041 → 216.1053 | +0.001282 [+0.001282, +0.001282] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 440.0050 | -80.000000 [-80.000000, -80.000000] |
| quote-held | AOT | 304.1041 → 304.1053 | 464.1041 → 464.1053 | 520.1041 → 440.1053 | -79.998718 [-79.998718, -79.998718] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 85.13% to 92.36% idle, median 87.41%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d → 83fa874f5819cead627f8a6fe709b9f262345af1ba9d7cf79cec0ee1917b8a6d | f4fce8bf75dc9ed4f6b1b6b9ecdbf1411f52b358e39aa53784c2218f072b3bad | 210678542f90981f451812ceb446d67f82657d5c40359a674647c9fefb5d1a8f |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot13.json.gz" 9b3e4a4f037e306447af6e91b91bb33144c21845aefc2bb9ce02d9b0506b6c06 1e729bc09c32a91b5f56a6d18711d603a61a84e454380878f20478a89bda7591
python3 -B "$dir/series.py" --replay "$dir/slot13.json.gz" --sha256 9b3e4a4f037e306447af6e91b91bb33144c21845aefc2bb9ce02d9b0506b6c06
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
