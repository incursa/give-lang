# Balance · two kinds of suspension

**The async03 candidate allocated about 56 fewer managed bytes per request when only Asset suspended and 112 fewer when both reads suspended.** Its median elapsed time fell 2.6–3.3% across the four comparisons with .36. None reached the predeclared 5% change screen. Treat this as an allocation improvement. The remaining gap to policy-matched C# is largest on Native AOT.

[Protocol](Protocol.md) · [Deployment and cold controls](Admission.md) · [Raw capture](slot30.json.gz) · [Replay](replay30.py)

Asset means a pending Asset and a previously cached successful Offset. Both means two distinct pending tasks. Both reads started before release. In the second scenario the service stayed pending after Asset settled and until Offset was released. The caller settled tasks inline, one request at a time. The scenario changes the number of suspended providers and the join path.

## Give relative to .36

Each change uses 12 within-block ratios of median batch means. Absolute times are medians of 12 process estimates in ns/request. Each byte difference is the median of 12 paired differences in process-wide managed bytes per request. The last columns show the measured gap to policy-matched C# on each build.


| Pending · runtime | .36 | async03 | Time | Δ B | .36 / matched | async03 / matched |
|---|---|---|---|---|---|---|
| Asset · JIT | 1017.07 | 988.98 | -3.18% | -56.0000 | 1.4780× | 1.4254× |
| Asset · AOT | 758.36 | 734.18 | -3.09% | -55.9998 | 2.1246× | 2.1247× |
| Both · JIT | 1446.09 | 1408.47 | -2.64% | -112.0000 | 1.5663× | 1.5245× |
| Both · AOT | 951.34 | 925.82 | -3.26% | -111.9998 | 2.0249× | 2.0159× |

All 24 JIT Give pairs were faster. The AOT candidate was slower on Asset in blocks 6 and 8, and on Both in block 8. Allocation differences were constant within each case and runtime. The small +0.000183 B/request AOT difference in both C# controls also appears in the rounded Give differences. No control cost was subtracted. These counters cannot identify allocating types.

## Changes by caller

Each row compares async03 with .36 for the same caller. Sorted positions 3 and 10 form a descriptive interval. The change screen needs a median at least 5% away from parity and an interval excluding parity. The possible-slowdown screen requires position 10 at least 5% above parity. Signs count faster/equal/slower blocks. CPU changes use total process user plus system time. All 288 launches cleared the 100 μs CPU floor.

Neither C# control met the drift screen. There were three order splits. For Asset on matched AOT the even median was just above parity (1.000038×). Direct C# on Both had individual increases above 5% in JIT block 10 and AOT blocks 1 and 2. No build-to-build comparison met the possible-slowdown screen. Small shifts in the unchanged controls limit attribution of small time changes.

| Pending · runtime | Caller | Time | 3rd | 10th | Min | Max | Odd | Even | Signs | CPU | Δ B | Flags |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Asset · JIT | give | -3.18% | -3.44% | -2.26% | -5.22% | -1.63% | -3.25% | -2.98% | 12/0/0 | -3.26% | -56.0000 | — |
| Asset · JIT | matched | +0.75% | +0.16% | +1.30% | -0.62% | +1.91% | +0.57% | +0.75% | 2/0/10 | +0.98% | +0.0000 | — |
| Asset · JIT | direct | -0.18% | -1.09% | +0.96% | -3.77% | +4.82% | -0.18% | +0.23% | 7/0/5 | -0.07% | +0.0000 | spans parity, order split |
| Asset · AOT | give | -3.09% | -4.95% | -1.17% | -8.12% | +2.81% | -3.56% | -2.82% | 10/0/2 | -2.58% | -55.9998 | — |
| Asset · AOT | matched | -1.26% | -4.99% | +0.02% | -6.76% | +1.48% | -3.74% | +0.00% | 9/0/3 | -1.12% | +0.0002 | spans parity, order split |
| Asset · AOT | direct | -0.80% | -3.02% | +1.00% | -3.70% | +2.74% | -0.80% | -1.03% | 6/0/6 | -0.76% | +0.0002 | spans parity |
| Both · JIT | give | -2.64% | -2.87% | -2.33% | -3.32% | -1.42% | -2.53% | -2.75% | 12/0/0 | -2.72% | -112.0000 | — |
| Both · JIT | matched | +0.17% | -0.29% | +0.70% | -1.74% | +2.44% | +0.20% | +0.17% | 4/0/8 | -0.02% | +0.0000 | spans parity |
| Both · JIT | direct | +0.19% | -1.22% | +1.50% | -5.16% | +5.78% | -0.37% | +0.91% | 5/0/7 | +0.15% | +0.0000 | spans parity, order split |
| Both · AOT | give | -3.26% | -3.86% | -2.34% | -6.16% | +1.38% | -2.95% | -3.81% | 11/0/1 | -3.04% | -111.9998 | — |
| Both · AOT | matched | -2.09% | -4.98% | -0.53% | -6.87% | +2.57% | -2.09% | -2.12% | 11/0/1 | -1.59% | +0.0002 | — |
| Both · AOT | direct | +1.08% | -2.47% | +2.39% | -3.87% | +5.88% | +1.08% | +1.50% | 3/0/9 | +1.28% | +0.0002 | spans parity |

## Absolute results and C# comparisons

The matched caller preserves admission, cancellation, isolation, fault and drain policies. Direct C# has weaker exceptional and ambient-context behavior. Treat it as a diagnostic. All 16 Give/control comparisons exceeded the 5% slower screen, including both matched and direct on both builds. No order split occurred in these comparisons. The last column divides Give time by the indicated control within each block before taking the median.

Wall and CPU are ns/request. Throughput is serial requests per second. Bytes are managed allocations per request. The archive retains all 16 batches per process, each containing 8,192 requests. The first pass and four checked warm passes are excluded.

| Pending · runtime | Build | Caller | Wall | CPU | Requests/s | Bytes | Give / control |
|---|---|---|---|---|---|---|---|
| Asset · JIT | base36 | give | 1017.07 | 1022.41 | 978,211 | 1360.0034 | — |
| Asset · JIT | base36 | matched | 689.24 | 693.13 | 1,443,093 | 1032.0034 | 1.4780× |
| Asset · JIT | base36 | direct | 204.97 | 213.91 | 4,710,101 | 312.0076 | 4.9697× |
| Asset · JIT | async03 | give | 988.98 | 994.30 | 1,005,842 | 1304.0034 | — |
| Asset · JIT | async03 | matched | 693.19 | 698.21 | 1,431,936 | 1032.0034 | 1.4254× |
| Asset · JIT | async03 | direct | 204.57 | 214.42 | 4,698,486 | 312.0076 | 4.8155× |
| Asset · AOT | base36 | give | 758.36 | 759.65 | 1,316,477 | 1360.0990 | — |
| Asset · AOT | base36 | matched | 355.09 | 358.09 | 2,793,541 | 1032.0990 | 2.1246× |
| Asset · AOT | base36 | direct | 103.46 | 110.62 | 9,054,423 | 312.1055 | 7.2944× |
| Asset · AOT | async03 | give | 734.18 | 739.11 | 1,353,145 | 1304.0992 | — |
| Asset · AOT | async03 | matched | 348.81 | 352.06 | 2,841,119 | 1032.0992 | 2.1247× |
| Asset · AOT | async03 | direct | 103.01 | 109.77 | 9,121,411 | 312.1057 | 7.1284× |
| Both · JIT | base36 | give | 1446.09 | 1451.28 | 689,046 | 1792.0008 | — |
| Both · JIT | base36 | matched | 922.27 | 927.75 | 1,077,522 | 1272.0034 | 1.5663× |
| Both · JIT | base36 | direct | 242.08 | 250.62 | 4,016,348 | 408.0076 | 5.9745× |
| Both · JIT | async03 | give | 1408.47 | 1410.29 | 709,046 | 1680.0008 | — |
| Both · JIT | async03 | matched | 923.19 | 926.68 | 1,079,270 | 1272.0034 | 1.5245× |
| Both · JIT | async03 | direct | 243.12 | 251.34 | 4,004,398 | 408.0076 | 5.8012× |
| Both · AOT | base36 | give | 951.34 | 953.97 | 1,048,245 | 1792.0939 | — |
| Both · AOT | base36 | matched | 471.63 | 474.73 | 2,106,725 | 1272.0990 | 2.0249× |
| Both · AOT | base36 | direct | 126.85 | 133.03 | 7,520,810 | 408.1055 | 7.5410× |
| Both · AOT | async03 | give | 925.82 | 924.79 | 1,081,377 | 1680.0941 | — |
| Both · AOT | async03 | matched | 459.15 | 464.73 | 2,152,290 | 1272.0992 | 2.0159× |
| Both · AOT | async03 | direct | 126.57 | 133.90 | 7,475,785 | 408.1057 | 7.2506× |

## All paired time ratios

Each cell below is async03 / .36 for one block. Values above one are slower. Every even block reversed the order of its predecessor. No observation was removed or replaced.

| Pending · runtime | Caller | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Asset · JIT | give | 0.96197 | 0.98372 | 0.96559 | 0.96834 | 0.97461 | 0.96632 | 0.96813 | 0.94776 | 0.96689 | 0.97738 | 0.98273 | 0.97211 |
| Asset · JIT | matched | 1.00910 | 1.00258 | 1.00907 | 1.01699 | 0.99383 | 1.00165 | 0.99602 | 1.00760 | 1.01303 | 1.00735 | 1.00238 | 1.01912 |
| Asset · JIT | direct | 0.96229 | 0.99647 | 0.99961 | 0.98914 | 1.00962 | 1.04821 | 0.99685 | 1.01002 | 1.00303 | 0.99297 | 0.96845 | 1.00807 |
| Asset · AOT | give | 0.96761 | 0.97050 | 0.96128 | 0.95047 | 0.91878 | 1.02812 | 0.98829 | 1.02347 | 0.98139 | 0.95093 | 0.93603 | 0.97317 |
| Asset · AOT | matched | 0.97146 | 1.00480 | 0.95006 | 0.99987 | 0.98269 | 0.99203 | 0.95381 | 1.00020 | 0.94356 | 1.01476 | 0.99888 | 0.93237 |
| Asset · AOT | direct | 0.96305 | 1.01919 | 1.00455 | 0.96883 | 1.00147 | 1.00331 | 1.02740 | 0.96981 | 0.98259 | 1.01001 | 0.97299 | 0.97616 |
| Both · JIT | give | 0.97555 | 0.97127 | 0.97955 | 0.97159 | 0.97286 | 0.98584 | 0.97394 | 0.97440 | 0.97674 | 0.96679 | 0.97083 | 0.97336 |
| Both · JIT | matched | 0.98260 | 0.98397 | 1.00820 | 1.00169 | 0.99716 | 1.00703 | 1.00664 | 1.00165 | 1.00158 | 0.99710 | 1.00238 | 1.02438 |
| Both · JIT | direct | 0.98784 | 0.98254 | 0.94839 | 1.00310 | 0.99187 | 1.01504 | 1.00952 | 0.99686 | 1.00890 | 1.05781 | 1.00077 | 1.02181 |
| Both · AOT | give | 0.96147 | 0.97656 | 0.97500 | 0.93836 | 0.96951 | 0.96244 | 0.99464 | 1.01379 | 0.97150 | 0.96140 | 0.96525 | 0.95084 |
| Both · AOT | matched | 0.95022 | 0.93126 | 0.98524 | 0.99060 | 0.98707 | 0.95375 | 1.02565 | 0.96701 | 0.97303 | 0.99660 | 0.94815 | 0.99472 |
| Both · AOT | direct | 1.05875 | 1.05026 | 1.00888 | 0.97100 | 1.00118 | 0.96128 | 1.01279 | 1.02355 | 0.97529 | 1.00650 | 1.02341 | 1.02391 |

## First pass and clock diagnostics

The first column of numbers covers the initial 2,048-request pass in ns/request, excluding process startup. Individual elapsed and pending readings come from separate diagnostic passes, shown in ns. Pending begins after the incomplete service task returns and includes controlled release, settlement and result retrieval. Every process reported a zero empty-clock median. All individual series are resolution-limited. No individual-time ratios, timing subtraction, offered-load inference or percentile claim follows.

| Pending · runtime | Build | First pass | Individual elapsed | Pending | Empty |
|---|---|---|---|---|---|
| Asset · JIT | base36 | 7505.72 | 1000.0 | 500.0 | 0.0 |
| Asset · JIT | async03 | 7287.96 | 958.0 | 458.5 | 0.0 |
| Asset · AOT | base36 | 872.41 | 750.0 | 500.0 | 0.0 |
| Asset · AOT | async03 | 854.77 | 709.0 | 500.0 | 0.0 |
| Both · JIT | base36 | 7926.78 | 1417.0 | 729.5 | 0.0 |
| Both · JIT | async03 | 7807.60 | 1375.0 | 708.0 | 0.0 |
| Both · AOT | base36 | 1096.05 | 916.5 | 625.0 | 0.0 |
| Both · AOT | async03 | 1066.29 | 875.0 | 625.0 | 0.0 |

## Evidence and replay

The four deployments used .NET 10.0.16 on an Apple M4 Pro with one visible processor and JIT tiering off. The same managed caller and service IL were verified. The 24 host snapshots bracket 12 blocks. One-minute load ranged from 2.23 to 2.78 and observed idle CPU from 78.6% to 89.4%. These snapshots cannot exclude shorter interruptions. The host recorded first and last process starts as `2026-12-19T11:50:45.561180+00:00` and `2026-12-19T11:52:36.222667+00:00`. UTC records order only.

The frozen deployment manifest and separate formal receipt are embedded with the 314 capture files. The receipt binds independent checks to the same callers, runtime and service binaries. Replay validates the receipt and the original cold records. It cannot reproduce formal execution from hashes alone. The results describe the two fixed CLR scenarios. They do not estimate arbitrary application behavior.

From an integrated checkout with Python 3.10+ and an empty private OUT, run these offline commands. The reservation path must be absent. No deployment directories, .36 runtime checkout, .NET SDK or timer are required.

```sh
set -eu
H=Benchmarks/BalanceSuspension
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 96; }
guard
python3 -B "$H/replay30.py" > "${OUT:?}/summary30.json"
guard
python3 -B "$H/report30.py" > "$OUT/Slot30.md"
guard
cmp "$OUT/Slot30.md" "$H/Slot30.md"
guard
python3 -B "$H/test_replay30.py"
```

The replay JSON includes all individual launch estimates, raw paired ratios, byte differences, sign counts, dispersion, orders and flags for both builds and both control comparisons.

| SHA-256 | Digest |
|---|---|
| Deployment | `27484e6c3d544fbaf3dc57c7d997290067644abe1b7b2dd5b61ab884b923bac0` |
| Formal receipt | `920f5c3d160dd95ddf3c484f008fbe8345e4bbec0af9f0723b94ae76300809f0` |
| Raw archive | `0cc1c5c7961a2c08243f1890f8eadf3da989da5fbadbfd36f64bde10c191135d` |
| Replay JSON | `dee010b4c3fbc1daed8e973d5ae4d24cd50f847fe1d33e3bbaebe3150fe6416b` |
