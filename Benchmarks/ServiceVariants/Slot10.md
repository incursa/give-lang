# Quote comparison · combo10

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot10.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.87 → 12.87 | 39.51 → 39.72 | 52.57 → 27.96 | -46.82% [-47.10%, -46.09%] | faster |
| quote-skip | AOT | 13.35 → 13.31 | 26.01 → 26.22 | 31.10 → 31.25 | +0.88% [-1.11%, +1.37%] | — |
| quote-ready | JIT | 33.02 → 33.15 | 77.47 → 78.37 | 91.77 → 63.89 | -30.12% [-31.55%, -29.29%] | faster |
| quote-ready | AOT | 32.07 → 31.63 | 64.84 → 64.79 | 68.99 → 70.22 | +1.72% [+1.51%, +3.14%] | — |
| quote-held | JIT | 161.78 → 162.56 | 315.76 → 313.58 | 342.70 → 346.81 | +1.50% [-0.61%, +2.02%] | — |
| quote-held | AOT | 83.73 → 82.73 | 168.13 → 164.59 | 181.91 → 177.66 | -2.28% [-3.77%, -0.00%] | — |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.13% [-0.80%, +0.49%] | +0.50% [-2.60%, +2.02%] | -46.43% / -46.87% | -46.93% [-47.13%, -45.88%] |
| quote-skip | AOT | -0.06% [-4.12%, +1.88%] | +1.09% [-1.89%, +1.98%] | +0.27% / +1.22% | +0.67% [-0.90%, +1.68%] |
| quote-ready | JIT | +0.11% [-0.23%, +2.53%] | +0.86% [-1.51%, +2.15%] | -29.82% / -31.26% | -28.18% [-29.40%, -27.71%] |
| quote-ready | AOT | -0.14% [-3.36%, +1.90%] | -0.04% [-1.21%, +0.81%] | +2.26% / +1.60% | +1.79% [+1.53%, +2.11%] |
| quote-held | JIT | +0.45% [-0.38%, +0.70%] | -0.78% [-2.02%, +0.49%] | +0.89% / +1.60% | +0.34% [-1.47%, +1.10%] |
| quote-held | AOT | -0.77% [-3.84%, +1.17%] | -2.00% [-3.88%, -0.43%] | -2.28% / -1.62% | -2.26% [-3.58%, -0.06%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 2.180 [2.158, 2.201] | 0.701 [0.688, 0.714] | 12.79 → -11.86 | -24.78 [-25.60, -23.22] |
| quote-skip | AOT | 2.341 [2.242, 2.392] | 1.189 [1.181, 1.202] | 4.97 → 4.94 | 0.05 [-0.71, 0.41] |
| quote-ready | JIT | 1.912 [1.887, 1.950] | 0.812 [0.805, 0.828] | 13.58 → -14.77 | -27.93 [-30.01, -26.97] |
| quote-ready | AOT | 2.208 [2.182, 2.254] | 1.082 [1.073, 1.091] | 3.95 → 5.37 | 1.52 [0.81, 1.89] |
| quote-held | JIT | 2.132 [2.101, 2.147] | 1.105 [1.093, 1.119] | 27.17 → 32.39 | 5.15 [0.59, 10.82] |
| quote-held | AOT | 2.128 [2.075, 2.221] | 1.083 [1.066, 1.088] | 11.67 → 13.70 | 1.67 [-6.29, 3.44] |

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

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 75.85% to 93.78% idle, median 87.02%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → 83fa874f5819cead627f8a6fe709b9f262345af1ba9d7cf79cec0ee1917b8a6d | 69e07702ce850ab47a0beeb319056aeff390b17fe9ca33d16ee41f710f1b8791 | 210678542f90981f451812ceb446d67f82657d5c40359a674647c9fefb5d1a8f |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot10.json.gz" 6b091c02b4f13a1104b2da3d994b5e86138a15dfdee5bdce9f9a4bb89e83f953 f595aa147fcbd5d5b0d3f884d5487b42f06158b7eb0f25604f490a63ae77ecd0
python3 -B "$dir/series.py" --replay "$dir/slot10.json.gz" --sha256 6b091c02b4f13a1104b2da3d994b5e86138a15dfdee5bdce9f9a4bb89e83f953
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
