# Slot 25 · Balance with one pending provider

**With Asset held and Offset cached, join03 saved about 72 managed bytes per request.** The median paired time fell 4.46% on JIT and 2.76% on Native AOT. All 12 JIT blocks and 11 of 12 AOT blocks favored join03. Neither result met the predeclared 5% screen. In this primary case join03 still took 1.48× and 2.13× the time of policy-matched C# respectively, with about 328 additional managed bytes per request.

**The gain was narrow.** Each of the six single-held cells saved about 72 B. With both providers held, time rose 0.19% on JIT and 0.75% on AOT. Both-held AOT was slower at both interval endpoints. Completed tasks showed mixed small changes. Both-held and completed allocations were effectively unchanged. No Give cell reached the possible-slowdown threshold. This is evidence for an allocation reduction under single suspension. It leaves the main held-service gap open.

**Control noise matters.** No C# control met the drift screen. The matched cached JIT control reached the possible-slowdown screen with a 10th position of +29.12%, despite a median of −0.17%. Its odd/even medians moved in opposite directions. Matched fresh JIT ranged from −21.57% to +28.37%. Preserve the observed spread when assessing small changes. There was no outlier removal.

[Locked protocol](Protocol.md) · [Cold inputs](../ServiceJoinCases/Protocol.md) · [Raw archive](slot25.json.gz)

## Within-block comparisons

Each change compares join03 to stage27 in the same block, case and runtime. Negative values mean less time or allocation. Positions 3 and 10 are the sorted endpoints among 12 paired ratios. The screen requires at least 5% change and endpoints excluding parity. A split means odd and even medians fall on opposite sides of parity. Possible slowdown means the 10th position reaches +5%. Values are rounded after classification. Asset-held-fresh AOT has a high endpoint just above parity. B means process-wide managed bytes per request. AOT byte differences below 0.001 B round to signed zero.

### Generated Give

| Case | Time | 3rd | 10th | Min | Max | Odd | Even | CPU | Δ B | Screens |
|---|---|---|---|---|---|---|---|---|---|---|
| asset-held/jit | -4.46% | -4.83% | -3.92% | -5.77% | -3.08% | -4.55% | -4.21% | -4.27% | -72.000 | — |
| asset-held-fresh/jit | -4.75% | -5.33% | -3.72% | -5.73% | -3.04% | -4.77% | -4.73% | -4.67% | -72.000 | — |
| offset-held/jit | -4.82% | -5.59% | -4.37% | -8.34% | -3.26% | -4.82% | -4.86% | -4.80% | -72.000 | — |
| both-held/jit | +0.19% | -0.10% | +0.81% | -0.27% | +0.88% | +0.15% | +0.19% | +0.22% | +0.000 | crosses 1 |
| cached/jit | -0.32% | -1.60% | +0.98% | -3.27% | +3.25% | -0.32% | -0.78% | +0.37% | +0.000 | crosses 1 |
| fresh/jit | +0.65% | -0.05% | +0.93% | -0.59% | +1.64% | +0.54% | +0.78% | +0.33% | +0.000 | crosses 1 |
| asset-held/aot | -2.76% | -4.98% | -1.02% | -5.52% | +1.19% | -3.81% | -1.37% | -2.18% | -72.000 | — |
| asset-held-fresh/aot | -1.56% | -2.53% | +0.00% | -3.32% | +1.55% | -1.29% | -1.56% | -1.62% | -72.000 | crosses 1 |
| offset-held/aot | -3.01% | -6.27% | -1.77% | -6.59% | -0.03% | -2.69% | -5.45% | -3.40% | -72.000 | — |
| both-held/aot | +0.75% | +0.17% | +2.48% | -0.01% | +3.48% | +0.24% | +1.58% | +1.14% | -0.000 | — |
| cached/aot | -0.19% | -2.28% | +1.77% | -4.14% | +2.59% | -1.30% | +0.92% | -0.32% | -0.000 | split, crosses 1 |
| fresh/aot | +0.03% | -1.74% | +1.00% | -5.28% | +2.23% | +0.37% | -0.11% | +0.09% | -0.000 | split, crosses 1 |

### Policy-matched C# control

| Case | Time | 3rd | 10th | Min | Max | Odd | Even | CPU | Δ B | Screens |
|---|---|---|---|---|---|---|---|---|---|---|
| asset-held/jit | -0.13% | -1.37% | +0.92% | -3.34% | +10.70% | -0.77% | +0.90% | -0.04% | +0.000 | split, crosses 1 |
| asset-held-fresh/jit | -0.11% | -0.57% | +0.81% | -0.92% | +3.82% | -0.30% | -0.08% | -0.30% | +0.000 | crosses 1 |
| offset-held/jit | +0.06% | -0.85% | +0.87% | -1.24% | +4.34% | -0.45% | +0.54% | +0.50% | +0.000 | split, crosses 1 |
| both-held/jit | -0.29% | -0.72% | +1.25% | -1.92% | +2.13% | +0.05% | -0.48% | -0.38% | +0.000 | split, crosses 1 |
| cached/jit | -0.17% | -22.09% | +29.12% | -24.09% | +30.37% | -11.37% | +0.55% | +0.70% | +0.000 | split, crosses 1, possible slowdown |
| fresh/jit | +0.48% | -21.05% | +0.96% | -21.57% | +28.37% | +0.48% | -0.45% | +0.43% | +0.000 | split, crosses 1 |
| asset-held/aot | -0.15% | -2.55% | +0.39% | -4.77% | +3.87% | +0.35% | -1.09% | +0.10% | -0.000 | split, crosses 1 |
| asset-held-fresh/aot | -1.27% | -2.89% | +0.02% | -4.32% | +0.81% | -0.43% | -2.13% | -1.72% | -0.000 | crosses 1 |
| offset-held/aot | -0.87% | -2.93% | +2.53% | -4.21% | +4.07% | +0.03% | -0.93% | +0.30% | -0.000 | split, crosses 1 |
| both-held/aot | +0.81% | -1.08% | +1.90% | -1.72% | +5.09% | +0.81% | +0.90% | +0.31% | -0.000 | crosses 1 |
| cached/aot | -1.57% | -2.26% | +0.70% | -2.44% | +3.48% | -1.89% | +0.27% | -0.91% | -0.000 | split, crosses 1 |
| fresh/aot | -0.68% | -1.62% | +0.94% | -2.23% | +1.81% | +0.36% | -0.92% | -0.97% | -0.000 | split, crosses 1 |

### Direct C# control

| Case | Time | 3rd | 10th | Min | Max | Odd | Even | CPU | Δ B | Screens |
|---|---|---|---|---|---|---|---|---|---|---|
| asset-held/jit | -0.47% | -2.02% | +0.46% | -4.00% | +0.83% | -0.67% | +0.10% | -0.35% | +0.000 | split, crosses 1 |
| asset-held-fresh/jit | +0.33% | -1.05% | +1.13% | -4.31% | +2.17% | +0.24% | +0.33% | +0.65% | +0.000 | crosses 1 |
| offset-held/jit | +0.00% | -1.18% | +0.80% | -2.90% | +3.55% | -0.96% | +0.71% | -0.10% | +0.000 | split, crosses 1 |
| both-held/jit | -0.20% | -1.05% | +1.38% | -3.00% | +9.02% | +0.13% | -0.46% | +0.10% | +0.000 | split, crosses 1 |
| cached/jit | -0.07% | -1.90% | +0.38% | -5.29% | +2.51% | +0.05% | -0.32% | -0.24% | +0.000 | split, crosses 1 |
| fresh/jit | +0.05% | -1.63% | +2.07% | -3.29% | +3.80% | +1.49% | -0.50% | -1.43% | +0.000 | split, crosses 1 |
| asset-held/aot | +0.61% | -1.28% | +3.85% | -5.43% | +5.95% | +1.75% | -0.01% | +0.60% | -0.000 | split, crosses 1 |
| asset-held-fresh/aot | +1.43% | -1.03% | +3.28% | -8.10% | +3.72% | +2.94% | +0.19% | +1.24% | -0.000 | crosses 1 |
| offset-held/aot | -0.68% | -2.68% | +1.51% | -6.44% | +1.89% | -0.68% | -1.41% | -0.07% | -0.000 | crosses 1 |
| both-held/aot | +0.56% | -0.58% | +2.03% | -1.20% | +2.24% | +0.31% | +1.46% | -0.04% | -0.000 | crosses 1 |
| cached/aot | +0.09% | -1.51% | +2.54% | -4.47% | +3.85% | +0.64% | +0.05% | +0.28% | -0.000 | crosses 1 |
| fresh/aot | -0.10% | -0.80% | +2.34% | -1.60% | +2.77% | -0.12% | +0.03% | +0.24% | -0.000 | split, crosses 1 |

## Absolute values and remaining gaps

Time is the median of 12 per-launch median batch means, in ns/request. CPU uses total user and system time across batches in each launch. Throughput is serial requests/s. The two ratios use paired block observations. The direct caller has weaker exceptional and ambient-context semantics. Matched C# is the policy comparator. The C# methods stayed unchanged across deployments.

### stage27

| Case | Give ns / B | Matched ns / B | Direct ns / B | Give / matched | Give / direct | Give CPU ns | Give req/s |
|---|---|---|---|---|---|---|---|
| asset-held/jit | 1064.7 / 1432.0 | 691.4 / 1032.0 | 206.1 / 312.0 | 1.538× | 5.136× | 1069.4 | 935,179 |
| asset-held-fresh/jit | 1069.5 / 1504.0 | 694.9 / 1104.0 | 210.1 / 384.0 | 1.542× | 5.079× | 1073.1 | 931,934 |
| offset-held/jit | 1070.2 / 1432.0 | 694.7 / 1032.0 | 206.6 / 312.0 | 1.540× | 5.188× | 1075.8 | 929,619 |
| both-held/jit | 1444.3 / 1792.0 | 921.1 / 1272.0 | 244.7 / 408.0 | 1.568× | 5.904× | 1448.4 | 690,416 |
| cached/jit | 88.9 / 432.0 | 79.9 / 432.0 | 28.3 / 72.0 | 1.114× | 3.126× | 96.1 | 10,550,722 |
| fresh/jit | 97.8 / 576.0 | 87.6 / 576.0 | 27.8 / 216.0 | 1.121× | 3.517× | 102.2 | 9,933,417 |
| asset-held/aot | 783.8 / 1432.1 | 357.6 / 1032.1 | 101.8 / 312.1 | 2.196× | 7.648× | 782.9 | 1,277,312 |
| asset-held-fresh/aot | 780.6 / 1504.1 | 359.0 / 1104.1 | 105.1 / 384.1 | 2.174× | 7.423× | 784.1 | 1,275,332 |
| offset-held/aot | 785.4 / 1432.1 | 360.4 / 1032.1 | 103.6 / 312.1 | 2.181× | 7.554× | 790.1 | 1,265,795 |
| both-held/aot | 948.6 / 1792.1 | 466.1 / 1272.1 | 125.9 / 408.1 | 2.024× | 7.479× | 946.3 | 1,056,853 |
| cached/aot | 98.9 / 432.1 | 88.3 / 432.1 | 29.0 / 72.1 | 1.125× | 3.403× | 105.4 | 9,503,787 |
| fresh/aot | 106.2 / 576.1 | 96.6 / 576.1 | 30.2 / 216.1 | 1.097× | 3.545× | 110.6 | 9,053,784 |

### join03

| Case | Give ns / B | Matched ns / B | Direct ns / B | Give / matched | Give / direct | Give CPU ns | Give req/s |
|---|---|---|---|---|---|---|---|
| asset-held/jit | 1016.7 / 1360.0 | 690.0 / 1032.0 | 204.8 / 312.0 | 1.476× | 4.955× | 1022.3 | 978,302 |
| asset-held-fresh/jit | 1019.5 / 1432.0 | 694.2 / 1104.0 | 210.2 / 384.0 | 1.472× | 4.863× | 1023.9 | 976,842 |
| offset-held/jit | 1018.9 / 1360.0 | 694.7 / 1032.0 | 206.0 / 312.0 | 1.466× | 4.963× | 1026.0 | 974,706 |
| both-held/jit | 1446.8 / 1792.0 | 919.8 / 1272.0 | 243.1 / 408.0 | 1.570× | 5.942× | 1453.5 | 688,021 |
| cached/jit | 87.8 / 432.0 | 80.7 / 432.0 | 28.3 / 72.0 | 1.103× | 3.130× | 96.4 | 10,496,747 |
| fresh/jit | 98.2 / 576.0 | 87.5 / 576.0 | 27.7 / 216.0 | 1.120× | 3.545× | 102.9 | 9,867,460 |
| asset-held/aot | 762.6 / 1360.1 | 356.4 / 1032.1 | 103.1 / 312.1 | 2.129× | 7.334× | 765.9 | 1,305,838 |
| asset-held-fresh/aot | 770.4 / 1432.1 | 354.0 / 1104.1 | 106.0 / 384.1 | 2.173× | 7.288× | 772.9 | 1,293,896 |
| offset-held/aot | 755.3 / 1360.1 | 357.7 / 1032.1 | 101.9 / 312.1 | 2.112× | 7.349× | 760.8 | 1,314,397 |
| both-held/aot | 955.8 / 1792.1 | 472.7 / 1272.1 | 126.1 / 408.1 | 2.030× | 7.557× | 960.5 | 1,041,099 |
| cached/aot | 99.0 / 432.1 | 87.5 / 432.1 | 29.1 / 72.1 | 1.128× | 3.377× | 105.3 | 9,509,547 |
| fresh/aot | 106.2 / 576.1 | 96.1 / 576.1 | 30.3 / 216.1 | 1.110× | 3.500× | 110.6 | 9,053,327 |

## Pending duration and clock limits

The elapsed diagnostic spans the invocation through the returned result. The pending diagnostic begins after the incomplete task returns and includes release, continuation and retrieval. They use different passes. All 864 elapsed and all 576 pending samples at launch level were flagged for resolution because median empty reads were zero. These rounded diagnostics cannot resolve the small changes above. No ratios or tail claims use them. Completed calls have no pending interval. The primary batch clock covers 8,192 requests per batch.

| Case | stage27 ns / pending ns | join03 ns / pending ns | Matched ns / pending ns | Direct ns / pending ns |
|---|---|---|---|---|
| asset-held/jit | 1042.0 / 500.0 | 1000.0 / 500.0 | 667.0 / 333.0 | 208.0 / 125.0 |
| asset-held-fresh/jit | 1042.0 / 500.0 | 1000.0 / 500.0 | 667.0 / 333.0 | 208.0 / 125.0 |
| offset-held/jit | 1042.0 / 500.0 | 1000.0 / 500.0 | 667.0 / 333.0 | 208.0 / 125.0 |
| both-held/jit | 1417.0 / 750.0 | 1417.0 / 750.0 | 875.0 / 458.0 | 250.0 / 125.0 |
| asset-held/aot | 750.0 / 500.0 | 729.5 / 500.0 | 333.0 / 167.0 | 84.0 / 42.0 |
| asset-held-fresh/aot | 750.0 / 500.0 | 750.0 / 500.0 | 333.0 / 167.0 | 84.0 / 42.0 |
| offset-held/aot | 750.0 / 500.0 | 729.5 / 500.0 | 333.0 / 167.0 | 84.0 / 42.0 |
| both-held/aot | 916.5 / 625.0 | 917.0 / 625.0 | 458.0 / 250.0 | 125.0 / 83.0 |

## Scope and replay

Apple M4 Pro, macOS 27.2.1 arm64, SDK 10.0.302, .NET 10.0.16, one advertised processor and JIT tiering disabled. The raw host UTC labels span 2026-12-19T06:23:36.654222+00:00 through 2026-12-19T06:26:07.911027+00:00. Use only monotonic counters for elapsed time. Across the 24 block boundaries the second CPU snapshots ranged from 82.11% to 92.83% idle. These snapshots do not establish core isolation.

The ordinary Balance plan and compiled service bytes stayed fixed. Both providers were admitted in order before controlled inline release, with no network or offered load. All 864 launch records passed. The archive contains all host snapshots, work hashes, raw timing and allocation records, admission checks, artifact hashes and proof pins. Recompute the full machine summary with the replay command in the protocol. It retains every paired block and first-pass diagnostic. The report additionally rechecks all raw batch metrics and paired screens independently.

- Archive SHA256 `573f783bf3a5116c7567e50c6228974f53924d24d8b61e0f24e04d13864022ec`
- Manifest SHA256 `6e27503651661abb75dbe5f16e9a6c3d64f3df505db61ddec485970818eb6d04`
- Summary SHA256 `aee46870b0fe12d46a7229fb1b8554890f473595c349ede2981f9a362a5d422a`

Reproduce this page offline from the repository root with `python3 -B Benchmarks/ServiceJoinRun/report.py`. No deployment or new service invocation is needed.
