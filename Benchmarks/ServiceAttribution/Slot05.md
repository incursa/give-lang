# Slot 05 · Comparing Quote with isolated C# providers

Adding the per-provider async boundary and callback checks to C# accounted for most of the measured gap to direct C#. Against this closer control, Give took another 13.59 ns for one provider and 14.41 ns for three on JIT. Native AOT differences were 5.15 and 3.88 ns. These are paired differences. The controls vary in more than one respect, so no specific instruction or individual safety check can be assigned the gap.

[Design](Protocol.md) · [Implementation and checks](README.md) · [Raw launches and checks](slot05.json.gz) · [Replay](slot05.py)

## Completed provider times

Direct calls the original C# reference. Matched uses ordinary sequential C# and a separate compiler-generated async boundary for each provider, along with trace, cancellation and invalid-task checks. Give is the emitted Quote using the sequence runtime. Each uses the same caller and providers. One means deny after authorization. Three means authorize, look up and publish. No timing includes a pending provider or active tracing.

The three arm columns report medians of 12 process medians in ns per request with observed ranges. The CPU column gives process CPU ns per request in direct, matched, Give order. All three arms had equal median process-wide allocation to the displayed precision within a cell.

| Providers | Mode | Direct [range] | Matched [range] | Give [range] | CPU ns | Managed B per request |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| One | JIT | 12.66 [12.54, 12.92] | 39.23 [38.03, 39.69] | 52.76 [51.96, 54.60] | 12.73 / 39.44 / 52.81 | 0.001 |
| One | AOT | 13.54 [12.73, 14.03] | 26.25 [25.85, 26.61] | 31.58 [31.10, 31.85] | 13.55 / 26.42 / 31.67 | 0.098 |
| Three | JIT | 33.22 [32.88, 34.90] | 78.83 [77.25, 80.47] | 92.49 [90.76, 97.54] | 38.58 / 84.12 / 98.40 | 216.005 |
| Three | AOT | 32.15 [31.61, 32.96] | 65.56 [64.06, 70.75] | 69.00 [67.42, 77.43] | 35.85 / 68.87 / 72.45 | 216.102 |

## Within-block differences

Each cell gives the median and sorted positions 3 and 10 of 12 within-block comparisons. Differences are ns per request. The ratios divide the first arm by the second within block. Medians of differences need not add exactly.

| Providers | Mode | Matched − direct | Give − matched | Give − direct |
| --- | --- | ---: | ---: | ---: |
| One | JIT | 26.49 [26.19, 27.00] | 13.59 [12.96, 14.50] | 39.98 [39.65, 40.64] |
| One | AOT | 12.73 [12.52, 13.23] | 5.15 [5.04, 5.42] | 17.97 [17.64, 18.38] |
| Three | JIT | 45.04 [43.96, 46.61] | 14.41 [11.97, 16.01] | 58.83 [57.98, 60.09] |
| Three | AOT | 33.47 [32.47, 33.74] | 3.88 [2.14, 4.77] | 36.62 [35.85, 38.50] |

| Providers | Mode | Matched / direct | Give / matched | Give / direct |
| --- | --- | ---: | ---: | ---: |
| One | JIT | 3.080 [3.068, 3.143] | 1.345 [1.327, 1.381] | 4.157 [4.133, 4.228] |
| One | AOT | 1.937 [1.925, 1.994] | 1.198 [1.189, 1.205] | 2.320 [2.296, 2.415] |
| Three | JIT | 2.349 [2.303, 2.414] | 1.185 [1.151, 1.207] | 2.770 [2.721, 2.811] |
| Three | AOT | 2.036 [2.008, 2.053] | 1.060 [1.032, 1.072] | 2.147 [2.121, 2.193] |

## Two extra admissions

Subtract the one-provider time from the three-provider time within block and divide by two. Each row shows ns per additional admission. These include provider calls, arithmetic, changed branch and result handling and extra managed allocation. The Give-minus-matched JIT interval spans zero. The AOT residual is slightly smaller with three providers. This comparison does not show a growing residual per extra callback.

| Arm or difference | JIT | AOT |
| --- | ---: | ---: |
| direct | 10.29 [10.19, 10.55] | 9.28 [9.12, 9.56] |
| matched | 19.69 [19.20, 20.07] | 19.62 [19.21, 20.00] |
| give | 19.99 [19.05, 20.50] | 18.77 [18.23, 19.83] |
| matched − direct | 9.12 [8.72, 10.05] | 10.17 [9.94, 10.44] |
| give − matched | 0.47 [-0.83, 1.30] | -0.63 [-1.40, -0.18] |
| give − direct | 9.45 [8.95, 10.16] | 9.52 [9.00, 10.06] |

## Order sensitivity

Give minus matched, ns per request. Each launch order appeared twice. D, M and G mean direct, matched and Give. A two-block median per order is descriptive. All six orders gave positive median differences in each cell.

| Providers | Mode | DMG | DGM | MDG | MGD | GDM | GMD |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| One | JIT | 12.87 | 12.84 | 14.65 | 13.47 | 13.69 | 14.70 |
| One | AOT | 5.13 | 5.27 | 5.51 | 5.09 | 5.08 | 5.20 |
| Three | JIT | 15.34 | 14.11 | 14.93 | 13.64 | 12.54 | 14.94 |
| Three | AOT | 3.54 | 4.76 | 5.08 | 4.08 | 3.45 | 2.79 |

## Scope and replay

The host was an Apple M4 Pro, arm64, macOS 27.2.1, .NET 10.0.16 and SDK 10.0.302. The runs used one logical processor and disabled JIT tiering. Second CPU snapshots before and after each block showed 80.35–88.58% idle, median 86.62%. All 144 serial fresh launches and 2,304 measured batches are present. This is an exploratory service study with shared host noise, possible dependence across blocks and no adjustment for multiple intervals. Request-level clocks are quantized. All raw individual observations are retained and no individual latency ratios are reported.

The 174 adversarial checks and 12 full traces passed before timing. Direct C# permits synchronous provider context changes to reach the next provider and lacks runtime trace and foreign-cancellation handling. Both matched C# and Give passed the isolation checks at each tested frontier. Equivalent results here do not prove general interchangeability. No code changes are proposed by this experiment.

The implementation was the b100aeb archive with only seq.patch 4386eb4c. The [protocol](Protocol.md) pins both libraries. Preflight SHA-256 9c00394e0db4b4be05d988dc0fb199c350a3fc7e6e1cf7eba31738ea855048b8. Archive SHA-256 f8bff0ef90f6fea06e4b3ea76680541208b6cca8973b7ecec8c11c6c9320e7d6.

~~~sh
python3 -B Benchmarks/ServiceAttribution/slot05.py
python3 -B Benchmarks/ServiceAttribution/collect.py --replay Benchmarks/ServiceAttribution/slot05.json.gz --sha256 f8bff0ef90f6fea06e4b3ea76680541208b6cca8973b7ecec8c11c6c9320e7d6
~~~

The second command includes every block difference, ratio, order group, CPU and allocation contrast, and the process observations behind each estimate.
