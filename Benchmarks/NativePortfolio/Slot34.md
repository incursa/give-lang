# Slot 34 · Five native workloads

**Keep the baseline compiler.** The combined build improved the paired medians for Alpha and Orientation. The unchanged Capacity executable also moved enough to fail the [predeclared stability check](Protocol.md). Defer both experimental changes.

In Capacity the valid-case ratio was 0.94870× (allowed range 0.95–1.05). The mixed-case repeat maximum divided by its minimum was 1.16114× (limit 1.10). Neither comparison changed its reference vote. The reason the identical binary varied is unresolved.

Each family gets one vote per reference. All four repeats must be at most 1.25× C or 1.10× C# Native AOT. The target is four of five families for each reference. These counts describe this session even though the stability check failed.

| Give build | Reference | Passes | Meets target | Passing families |
| --- | --- | --- | --- | --- |
| Baseline | C | 2/5 | No | Capacity, Calendar |
| Baseline | C# AOT | 5/5 | Yes | Capacity, Alpha, Route, Orientation, Calendar |
| Combined | C | 2/5 | No | Capacity, Calendar |
| Combined | C# AOT | 5/5 | Yes | Capacity, Alpha, Route, Orientation, Calendar |

## What changed

The baseline uses the stage39c kernels. The combined build uses unsigned 64-bit division for a verified positive variable divisor and a nonnegative dividend within the unsigned 32-bit range. It also combines consecutive, identical power-of-two-width range checks on three to eight immutable inputs by OR-ing their unsigned offsets. All checks in the group must have the same failure. Alpha uses both changes, Orientation only the range change. The Alpha result cannot separate the two effects. The other three families use identical executables in both positions.

These are complete call paths on an Apple M4 Pro running macOS 27.2.1 arm64, .NET 10.0.16 and SDK 10.0.302. Give and C# AOT use managed rows and an output argument. The C# reference adds debug information. The Clang -O3 C reference uses contiguous rows, a returned pair, separate translation units and no link-time optimization. The retained Calendar Wasm sidecar was unused. The ratios include the different calling conventions and exclude startup.

## Paired change

Ratios divide combined time by baseline time. Lower is faster. Each repeat pairs opposite orders. The family row weights valid and mixed equally. The two first-position columns use only blocks where the named Give build ran first. Spread is maximum divided by minimum across the four repeats. A crossing means repeats fell on both sides of 1.

| Family | Case | R1 | R2 | R3 | R4 | Median | Baseline first | Combined first | Spread | Crossing |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Capacity | valid | 0.9305 | 0.9749 | 0.9605 | 0.9369 | 0.94870 | 0.9086 | 0.9588 | 1.0478 |  |
| Capacity | mixed | 1.0538 | 1.0145 | 1.0322 | 0.9075 | 1.02334 | 1.0441 | 0.9972 | 1.1611 | Yes |
| Capacity | family | 0.9921 | 0.9947 | 0.9964 | 0.9222 | 0.99342 | 0.9763 | 0.9780 | 1.0804 |  |
| Alpha | valid | 0.9228 | 0.9203 | 0.9451 | 0.9097 | 0.92155 | 0.9124 | 0.9342 | 1.0390 |  |
| Alpha | mixed | 0.8465 | 0.8481 | 0.8557 | 0.8797 | 0.85192 | 0.8490 | 0.8552 | 1.0391 |  |
| Alpha | family | 0.8847 | 0.8842 | 0.9004 | 0.8947 | 0.88967 | 0.8807 | 0.8947 | 1.0184 |  |
| Route | valid | 0.9997 | 0.9554 | 1.0013 | 1.0133 | 1.00053 | 0.9999 | 1.0005 | 1.0606 | Yes |
| Route | mixed | 1.0145 | 1.0050 | 0.9991 | 1.0140 | 1.00949 | 1.0070 | 1.0050 | 1.0154 | Yes |
| Route | family | 1.0071 | 0.9802 | 1.0002 | 1.0136 | 1.00366 | 1.0035 | 1.0028 | 1.0341 | Yes |
| Orientation | valid | 1.0001 | 0.9994 | 0.9987 | 1.0058 | 0.99976 | 0.9977 | 1.0044 | 1.0070 | Yes |
| Orientation | mixed | 0.8940 | 0.8727 | 0.8608 | 0.8857 | 0.87924 | 0.8770 | 0.8771 | 1.0385 |  |
| Orientation | family | 0.9470 | 0.9361 | 0.9298 | 0.9457 | 0.94091 | 0.9373 | 0.9407 | 1.0186 |  |
| Calendar | valid | 1.0044 | 1.0041 | 1.0047 | 0.9981 | 1.00422 | 1.0030 | 1.0051 | 1.0066 | Yes |
| Calendar | mixed | 0.9988 | 1.0025 | 1.0073 | 1.0029 | 1.00270 | 1.0003 | 1.0023 | 1.0085 | Yes |
| Calendar | family | 1.0016 | 1.0033 | 1.0060 | 1.0005 | 1.00243 | 1.0016 | 1.0037 | 1.0055 |  |

## Reference comparisons

Each row divides Give time by the reference time in the same block. Valid and mixed columns give case medians. Votes use unrounded family repeats.

| Family | Give build | Reference | R1 | R2 | R3 | R4 | Median | Valid | Mixed | Spread | Vote |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Capacity | Baseline | C | 1.2130 | 1.2127 | 1.2243 | 1.2342 | 1.21867 | 1.2216 | 1.2209 | 1.0177 | Pass |
| Capacity | Baseline | C# AOT | 1.0077 | 1.0320 | 0.9033 | 1.0196 | 1.01370 | 1.0519 | 0.9734 | 1.1425 | Pass |
| Capacity | Combined | C | 1.2017 | 1.1991 | 1.2098 | 1.1379 | 1.20039 | 1.1423 | 1.2479 | 1.0631 | Pass |
| Capacity | Combined | C# AOT | 0.9961 | 1.0182 | 0.8794 | 0.9410 | 0.96858 | 0.9848 | 0.9955 | 1.1579 | Pass |
| Alpha | Baseline | C | 1.4245 | 1.4438 | 1.4237 | 1.4486 | 1.43417 | 1.4700 | 1.4012 | 1.0175 | Miss |
| Alpha | Baseline | C# AOT | 0.6594 | 0.6549 | 0.6539 | 0.6720 | 0.65716 | 0.6157 | 0.6999 | 1.0277 | Pass |
| Alpha | Combined | C | 1.2615 | 1.2775 | 1.2838 | 1.2964 | 1.28061 | 1.3536 | 1.1904 | 1.0277 | Miss |
| Alpha | Combined | C# AOT | 0.5818 | 0.5774 | 0.5870 | 0.6007 | 0.58439 | 0.5751 | 0.5937 | 1.0404 | Pass |
| Route | Baseline | C | 1.3218 | 1.3550 | 1.3209 | 1.3254 | 1.32357 | 1.2192 | 1.4315 | 1.0258 | Miss |
| Route | Baseline | C# AOT | 0.8093 | 0.8347 | 0.8326 | 0.8307 | 0.83165 | 0.7722 | 0.8870 | 1.0313 | Pass |
| Route | Combined | C | 1.3320 | 1.3297 | 1.3211 | 1.3435 | 1.33085 | 1.2199 | 1.4451 | 1.0170 | Miss |
| Route | Combined | C# AOT | 0.8156 | 0.8194 | 0.8327 | 0.8423 | 0.82606 | 0.7628 | 0.8927 | 1.0328 | Pass |
| Orientation | Baseline | C | 1.7432 | 1.7498 | 1.7508 | 1.7418 | 1.74649 | 1.6250 | 1.8672 | 1.0052 | Miss |
| Orientation | Baseline | C# AOT | 0.7291 | 0.7339 | 0.7380 | 0.7307 | 0.73229 | 0.6761 | 0.7932 | 1.0122 | Pass |
| Orientation | Combined | C | 1.6445 | 1.6302 | 1.6191 | 1.6402 | 1.63520 | 1.6255 | 1.6403 | 1.0157 | Miss |
| Orientation | Combined | C# AOT | 0.6878 | 0.6833 | 0.6819 | 0.6873 | 0.68527 | 0.6755 | 0.6940 | 1.0087 | Pass |
| Calendar | Baseline | C | 1.0862 | 1.1193 | 1.1000 | 1.0971 | 1.09856 | 1.0571 | 1.1338 | 1.0305 | Pass |
| Calendar | Baseline | C# AOT | 0.6156 | 0.6197 | 0.6210 | 0.6207 | 0.62022 | 0.6200 | 0.6205 | 1.0088 | Pass |
| Calendar | Combined | C | 1.0878 | 1.1230 | 1.1067 | 1.0977 | 1.10220 | 1.0586 | 1.1369 | 1.0323 | Pass |
| Calendar | Combined | C# AOT | 0.6165 | 0.6218 | 0.6247 | 0.6210 | 0.62138 | 0.6206 | 0.6221 | 1.0133 | Pass |

## Steady time in nanoseconds per query

Each cell is the median of eight process medians. Dividing these summaries does not reproduce the paired results above.

| Family | Case | Baseline | Combined | C | C# AOT |
| --- | --- | --- | --- | --- | --- |
| Capacity | valid | 2.1195 | 1.9859 | 1.7428 | 2.0422 |
| Capacity | mixed | 2.1629 | 2.1650 | 1.7343 | 2.1365 |
| Alpha | valid | 1.4826 | 1.3603 | 1.0045 | 2.3939 |
| Alpha | mixed | 1.5744 | 1.3385 | 1.1148 | 2.2487 |
| Route | valid | 1.2259 | 1.2247 | 1.0061 | 1.6416 |
| Route | mixed | 1.4389 | 1.4456 | 1.0042 | 1.6171 |
| Orientation | valid | 1.2658 | 1.2672 | 0.7787 | 1.8730 |
| Orientation | mixed | 1.4556 | 1.2764 | 0.7789 | 1.8347 |
| Calendar | valid | 2.6776 | 2.6852 | 2.5184 | 4.3378 |
| Calendar | mixed | 2.6632 | 2.6698 | 2.3422 | 4.2840 |

## Variation and checks

The table includes every comparison whose repeat spread exceeded 1.10, any combined repeat more than 10% slower than baseline, and any repeat above 2× C. The last two columns list repeat numbers. No repeats were excluded.

| Family | Ratio | Case | Spread | Slow repeats | Above 2× C |
| --- | --- | --- | --- | --- | --- |
| Capacity | Combined / C | mixed | 1.1142 |  |  |
| Capacity | Baseline / C# AOT | valid | 1.2316 |  |  |
| Capacity | Baseline / C# AOT | family | 1.1425 |  |  |
| Capacity | Combined / C# AOT | valid | 1.2949 |  |  |
| Capacity | Combined / C# AOT | mixed | 1.1502 |  |  |
| Capacity | Combined / C# AOT | family | 1.1579 |  |  |
| Capacity | Combined / Baseline | mixed | 1.1611 |  |  |

Within a process, a coefficient of variation above 10% or a range above 25% of the median triggers a flag. The block and process positions below start at zero. Variation across separate processes can also affect ratios.

| Block | Position | Family | Case | Role | CV | Range / median |
| --- | --- | --- | --- | --- | --- | --- |
| 2 | 4 | Route | valid | Baseline | 23.93% | 78.28% |
| 2 | 23 | Calendar | mixed | Combined | 9.17% | 28.88% |
| 5 | 11 | Capacity | valid | C# AOT | 26.26% | 71.48% |

Eight blocks ran on 2026-12-19 from 15:16:07 to 15:16:26 UTC (18.515 s across the recorded block windows). One-minute load snapshots ranged from 3.04 to 3.26. Each of 320 fresh processes ran three warm and nine measured batches of 1,024 passes over 2,048 rows. Replay validates counters, results and order for 2,013,265,920 warm and 6,039,797,760 measured queries.

Sixty separate checks compared 122,880 answers before timing. The [independent clearance](evidence34.json) records 767,907 managed calls, including invalid input shapes, all 6,144 labels per family and extra Alpha and Orientation cases. The range change increased the instruction count for early Orientation rejections from 19 to 25. Mixed time includes those failures. No individual failure path was timed.

## Offline replay

From the repository root, run the following commands to check the archive, regenerate this page and inspect the process statistics. Replay verifies the recorded clearance digest and the [pinned inputs](pins.json). It does not run the measured executables.

```sh
python3 -B Benchmarks/NativePortfolio/report34.py
python3 -B Benchmarks/NativePortfolio/report34.py --json
```

- Archive SHA-256 `2645b7ab0682a37840c9a1de61d923309170ad7208bded7b7105df83885ce3d2`
- Manifest SHA-256 `4abd6d3a711ad78ab148977fdaad57cedd0a6d4a6dd05a31629cfec356c1faf5`
- Reservation SHA-256 `56778819e7bd8da5ce74fcbc160692bd03bec47531cd9b4e083b2071b6243bfa`
- Clearance receipt SHA-256 `b55b43adfc5fcc0875384f5f2b202e314dd991b912432f7809e7806e7400b156`
