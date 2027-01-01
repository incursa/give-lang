# Quote comparison · tier20

[Protocol](Protocol.md) · [Controls and reproduction](README.md) · [Raw evidence](slot20.json.gz)

## Batch time

Median ns per request across 12 process medians. Changes come from paired ratios within each block. Brackets show sorted positions 3 and 10 of the 12 paired estimates. Direct is ordinary C# without callback isolation. Matched adds a separate compiler-generated asynchronous boundary for each provider. Give runs the emitted service. Skip calls one provider. Ready and held call three, with a pending lookup in held.

| Case | Mode | Direct | Matched | Give | Give change [interval] | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| quote-skip | JIT | 12.84 → 12.76 | 39.74 → 39.38 | 52.33 → 25.68 | -51.02% [-51.66%, -50.36%] | faster |
| quote-skip | AOT | 13.67 → 13.78 | 26.18 → 26.29 | 31.12 → 26.81 | -13.85% [-14.35%, -12.95%] | faster |
| quote-ready | JIT | 33.13 → 32.86 | 78.70 → 77.69 | 91.66 → 61.35 | -32.26% [-34.67%, -31.69%] | faster |
| quote-ready | AOT | 31.97 → 31.89 | 64.95 → 64.90 | 68.82 → 62.20 | -10.43% [-12.84%, -9.33%] | faster |
| quote-held | JIT | 162.37 → 162.35 | 314.65 → 314.11 | 342.27 → 342.31 | +0.11% [-0.80%, +0.47%] | — |
| quote-held | AOT | 83.38 → 82.29 | 166.63 → 165.89 | 181.14 → 171.75 | -4.55% [-5.63%, -3.53%] | — |

## Controls and order

The first two columns of estimates show movement in the C# controls. Odd blocks started with baseline. Even blocks reversed every launch. A sign change between order groups is a reason for caution. CPU uses process user and system counters across the measured batches. It can include work outside the caller thread.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -0.67% [-1.48%, -0.04%] | -0.63% [-2.25%, +1.68%] | -51.40% / -50.41% | -50.92% [-51.72%, -50.12%] |
| quote-skip | AOT | -0.77% [-1.72%, +1.80%] | -0.04% [-1.32%, +1.79%] | -13.63% / -13.85% | -13.75% [-14.28%, -12.61%] |
| quote-ready | JIT | -0.90% [-2.06%, -0.22%] | -0.72% [-2.33%, +0.71%] | -32.26% / -32.37% | -30.58% [-32.71%, -29.90%] |
| quote-ready | AOT | -0.50% [-1.66%, +1.94%] | -0.12% [-0.79%, +0.87%] | -11.58% / -10.43% | -10.28% [-11.47%, -9.13%] |
| quote-held | JIT | +0.08% [-1.04%, +1.28%] | +0.15% [-0.65%, +0.84%] | +0.20% / -0.05% | -0.80% [-1.48%, -0.35%] |
| quote-held | AOT | -1.71% [-4.17%, +1.12%] | -0.64% [-2.17%, +1.26%] | -4.74% / -4.55% | -4.63% [-5.67%, -3.74%] |

## Residual differences

Candidate ratios compare Give against the two C# arms within the same block. The last columns show the paired median difference in ns per request for each build and the change in that difference. The median of block differences can differ from a difference of medians. Negative changes indicate a smaller residual. Differences include all implementation choices and cannot establish the cost of one instruction.

| Case | Mode | Give / direct | Give / matched | Give − matched before → after | Residual change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 2.008 [1.989, 2.026] | 0.650 [0.638, 0.660] | 12.74 → -13.74 | -26.77 [-27.53, -25.46] |
| quote-skip | AOT | 1.948 [1.938, 2.001] | 1.022 [1.009, 1.029] | 4.92 → 0.58 | -4.35 [-4.70, -4.12] |
| quote-ready | JIT | 1.866 [1.851, 1.886] | 0.787 [0.779, 0.801] | 13.07 → -16.55 | -29.51 [-30.73, -27.35] |
| quote-ready | AOT | 1.941 [1.924, 1.980] | 0.956 [0.950, 0.966] | 4.10 → -2.83 | -6.97 [-9.49, -5.90] |
| quote-held | JIT | 2.107 [2.089, 2.122] | 1.090 [1.083, 1.095] | 26.93 → 28.27 | 0.34 [-2.67, 3.33] |
| quote-held | AOT | 2.095 [2.027, 2.126] | 1.038 [1.025, 1.053] | 14.43 → 6.27 | -6.83 [-10.85, -5.02] |

## Managed bytes per request

Process-wide counters include the harness. Values are paired by block without background subtraction. The original first traversal and four warmups contribute no bytes to this statistic. Live object layouts were not measured.

| Case | Mode | Direct | Matched | Give | Paired Give change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.0008 → 0.0008 | 0.0008 → 0.0008 | 0.0008 → 0.0008 | +0.000000 [+0.000000, +0.000000] |
| quote-skip | AOT | 0.1001 → 0.1006 | 0.1001 → 0.1006 | 0.1001 → 0.1006 | +0.000549 [+0.000549, +0.000549] |
| quote-ready | JIT | 216.0050 → 216.0050 | 216.0050 → 216.0050 | 216.0050 → 216.0050 | +0.000000 [+0.000000, +0.000000] |
| quote-ready | AOT | 216.1041 → 216.1046 | 216.1041 → 216.1046 | 216.1041 → 216.1046 | +0.000549 [+0.000549, +0.000549] |
| quote-held | JIT | 304.0050 → 304.0050 | 464.0050 → 464.0050 | 520.0050 → 440.0050 | -80.000000 [-80.000000, -80.000000] |
| quote-held | AOT | 304.1041 → 304.1046 | 464.1041 → 464.1046 | 520.1041 → 440.1046 | -79.999451 [-79.999451, -79.999451] |

## Identity and limits

All 432 fresh serial launches and 6,912 measured batches are retained. Both builds passed 348 total adversarial checks and 36 full trace traversals. The second CPU readings before and after each block ranged from 75.71% to 87.90% idle, median 86.26%. Individual clocks remain quantized. The intervals are exploratory and assume independent blocks with a shared median. There is no adjustment for multiple comparisons. These observations do not establish production latency, a binary-provider effect or the performance of a different combination of changes.

The host used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. Both builds start from b100aebbecf4087dd3efb3c330590678d808e6d5. The following hashes identify the ordered unsigned overlays and artifacts.

| Build | Overlays in order | Quoting.dll | Monad.Runtime.dll |
| --- | --- | --- | --- |
| baseline | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 | 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d → a7bf3da31ae478c184e121bbfd7bbaae21cb7c99b410e50856e77c8abba2d1aa | f4fce8bf75dc9ed4f6b1b6b9ecdbf1411f52b358e39aa53784c2218f072b3bad | 8e3b27ebe274399f96e7102150352ac133ebcae3fe2aa4adfe1121332ac0c294 |

## Replay

~~~sh
dir=Benchmarks/ServiceVariants
python3 -B "$dir/render.py" "$dir/slot20.json.gz" 6985eccd28c1d3960e0289ab374f21ec71ad05c1344cba767d8bf1c6ff7d4568 17a51b5a54f80e2c5082ea1d018a55884a4cc896d93feb0d8b48d0b48ad517ff
python3 -B "$dir/series.py" --replay "$dir/slot20.json.gz" --sha256 6985eccd28c1d3960e0289ab374f21ec71ad05c1344cba767d8bf1c6ff7d4568
~~~

The second command also reports all ordered pairs, ranges, order groups for each arm, first traversals, CPU and allocation contrasts.
