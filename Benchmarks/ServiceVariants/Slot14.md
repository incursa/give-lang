# Quote comparison · lean14

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot14.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.81 → 12.76 | 39.74 → 39.58 | 52.31 → 65.06 | +24.26% [+21.65%, +25.31%] | slower |
| quote-skip | AOT | 13.49 → 13.56 | 26.23 → 26.32 | 31.05 → 32.66 | +4.21% [+1.73%, +7.06%] | — |
| quote-ready | JIT | 33.14 → 33.28 | 78.22 → 77.34 | 90.82 → 134.71 | +48.16% [+46.83%, +51.96%] | slower |
| quote-ready | AOT | 31.62 → 31.49 | 65.26 → 64.65 | 68.46 → 78.75 | +13.39% [+10.23%, +15.51%] | slower |
| quote-held | JIT | 161.94 → 162.91 | 314.93 → 315.04 | 342.82 → 296.14 | -13.48% [-14.71%, -12.52%] | faster |
| quote-held | AOT | 83.11 → 84.83 | 167.31 → 166.98 | 181.25 → 156.92 | -13.29% [-16.25%, -11.38%] | faster |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.50% [-0.88%, +0.60%] | -0.92% [-2.54%, +0.74%] | +23.86% / +24.48% | +24.05% [+21.89%, +25.24%] |
| quote-skip | AOT | +1.34% [-5.19%, +4.35%] | -0.17% [-1.03%, +1.59%] | +3.44% / +6.03% | +3.92% [+2.26%, +6.14%] |
| quote-ready | JIT | +0.06% [-2.62%, +1.77%] | -1.23% [-1.33%, +0.06%] | +50.21% / +47.67% | +45.67% [+44.83%, +47.70%] |
| quote-ready | AOT | -0.08% [-1.78%, +1.46%] | -0.99% [-1.39%, +0.57%] | +12.87% / +13.39% | +11.74% [+9.36%, +13.74%] |
| quote-held | JIT | +0.56% [-0.00%, +1.35%] | -0.22% [-1.40%, +2.13%] | -13.95% / -13.35% | -13.37% [-14.70%, -12.78%] |
| quote-held | AOT | +1.65% [+0.85%, +3.01%] | +0.07% [-1.21%, +1.01%] | -14.09% / -12.59% | -13.00% [-14.88%, -10.66%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 5.104 [5.011, 5.149] | 1.648 [1.617, 1.674] | 12.68 → 25.27 | 12.66 [11.38, 14.54] |
| quote-skip | AOT | 2.407 [2.366, 2.448] | 1.241 [1.215, 1.273] | 4.77 → 6.33 | 1.37 [0.64, 2.81] |
| quote-ready | JIT | 4.065 [4.029, 4.108] | 1.738 [1.729, 1.751] | 12.65 → 57.39 | 44.46 [43.32, 46.67] |
| quote-ready | AOT | 2.462 [2.446, 2.504] | 1.204 [1.166, 1.232] | 3.03 → 13.23 | 9.65 [6.70, 11.87] |
| quote-held | JIT | 1.819 [1.794, 1.836] | 0.940 [0.932, 0.950] | 27.64 → -18.85 | -45.67 [-53.20, -40.53] |
| quote-held | AOT | 1.854 [1.827, 1.870] | 0.942 [0.912, 0.954] | 13.40 → -9.77 | -25.58 [-30.22, -18.50] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1006 | 0.1001 → 0.1006 | 0.1001 → 0.1006 | +0.000549 [+0.000549, +0.000549] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1046 | 216.1041 → 216.1046 | 216.1041 → 216.1046 | +0.000549 [+0.000549, +0.000549] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 312.0050 | -208.000000 [-208.000000, -208.000000] |
| quote-held | AOT | 304.1041 → 304.1046 | 464.1041 → 464.1046 | 520.1041 → 312.1046 | -207.999451 [-207.999451, -207.999451] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 82.50% to 90.15% idle, median 86.44%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → 032d496c1b61d9333238fa51435d26752cea4800e11bfa5e5ae2020ca01cbc5c | b52fa9e4058b8e0fe714c8ab1e8b62fe93fe726dc1c47b8aa997c342e0337026 | 523ddfd9eb45be509fc4796b933cc29234889dcef84327ff30e798bd6651c4c2 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot14.json.gz" 337b5d360982981bece46026e97d4b4f04a5bc12a07e03696322240b0282c79a ad5d56fec8a24813287e47c12ef61509fc743fcb160c66753045f0c0034c0a55
python3 -B "$dir/series.py" --replay "$dir/slot14.json.gz" --sha256 337b5d360982981bece46026e97d4b4f04a5bc12a07e03696322240b0282c79a
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
