# Slot 15 · Balance with private ValueTask results

[Protocol](ValueTask.md) · [Arms](Protocol.md) · [Historical pairFive](Slot11.md) · [Evidence](slot15.json.gz)

All 48 paired Give observations improved against seq. All four cells cleared the 5% threshold. Cached JIT is still 2.49× the time of matched C#. This candidate used only 72 managed bytes on cached reads but took 196 ns on JIT and 120 ns on Native AOT. In the separate Slot 11 capture pairFive used 432 bytes and took 91 ns and 99 ns. Held totals also changed from 1,544 to 1,496 bytes across captures, while median time was higher here. These are descriptive observations across slots. Neither experiment directly paired the two implementations.

## Paired results vs seq

Times are medians of 12 process medians of batch means in ns per request. Brackets show positions 3 and 10 in each sorted set of paired estimates. Each held request had both providers admitted and the first provider and export pending before release.

| Case | Mode | Give before → after | Paired change | Direct C# | Matched C# | Give / matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | 254.47 → 196.01 | -22.64% [-23.22%, -22.05%] | 28.57 → 28.48 | 78.52 → 79.32 | 2.488 [2.374, 2.528] |
| Cached | AOT | 254.81 → 120.28 | -53.01% [-53.45%, -52.37%] | 26.06 → 26.41 | 83.32 → 84.98 | 1.417 [1.373, 1.434] |
| Held | JIT | 1293.93 → 1143.57 | -11.72% [-11.76%, -11.08%] | 204.24 → 205.10 | 687.20 → 686.64 | 1.668 [1.660, 1.678] |
| Held | AOT | 935.44 → 796.45 | -14.90% [-15.66%, -13.61%] | 97.68 → 97.80 | 345.93 → 345.91 | 2.311 [2.264, 2.360] |

## Order and control drift

Matched cached controls rose 1.60% JIT and 2.00% AOT. Direct JIT and both held AOT controls changed direction between order groups. Neither C# control changed by 5% in any cell. All Give order groups agreed.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU ns before → after | CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | -0.47% [-2.53%, +2.75%] | +1.60% [+0.01%, +3.99%] | -22.77% / -22.64% | 256.11 → 198.92 | -22.27% [-22.78%, -20.92%] |
| Cached | AOT | +0.40% [-0.85%, +2.98%] | +2.00% [-0.07%, +4.03%] | -52.59% / -53.27% | 256.99 → 121.37 | -52.98% [-53.59%, -52.58%] |
| Held | JIT | -0.19% [-1.14%, +1.22%] | -0.12% [-0.74%, +0.53%] | -11.67% / -11.73% | 1298.31 → 1147.03 | -11.80% [-12.14%, -11.31%] |
| Held | AOT | +0.07% [-2.68%, +2.70%] | -0.71% [-2.92%, +0.72%] | -13.91% / -15.02% | 935.55 → 797.65 | -15.04% [-15.87%, -13.79%] |

## Managed bytes per request

All 12 blocks had identical paired Give byte changes per cell. Held remains about 464 B above matched and 1,184 B above direct. The process counters include the harness.

| Case | Mode | Give before → after | Change | Direct C# | Matched C# | Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | 1536.0034 → 72.0050 | -1463.998352 | 72.0050 → 72.0050 | 432.0076 → 432.0076 | -360.0026 |
| Cached | AOT | 1472.0975 → 72.0995 | -1399.997986 | 72.0989 → 72.0995 | 432.1041 → 432.1047 | -360.0051 |
| Held | JIT | 2496.0008 → 1496.0034 | -999.997437 | 312.0076 → 312.0076 | 1032.0034 → 1032.0034 | +464.0000 |
| Held | AOT | 2432.0924 → 1496.0981 | -935.994263 | 312.1041 → 312.1047 | 1032.0975 → 1032.0981 | +464.0000 |

## Conditions and replay

All 288 serial processes, 4,608 measured batches, first traversals, individual clock observations and block load snapshots were retained. The 480 controls and 24 complete traces matched Slot 11. Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor, tiering disabled. Second readings around the blocks ranged from 73.90% to 92.73% idle with a median of 84.71%. Individual timestamps remain quantized. Intervals are exploratory without adjustment for multiple comparisons.

Base b100aebbecf4087dd3efb3c330590678d808e6d5 plus seq 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. Candidate adds pairFive 2d5519bbd752b2ee74c9a167181230de8370759f52fb058dc178e81d79be5b4e then pair-vt-prod 4180b80f3a95c11f8c7a717646bf712cd7edf80fb6fb7c8e56b2afb85a727041. Manifest 57801dee2be5d5be05f5b9af49e94115963e6b4945b21549aa22715b4c423541. Raw archive abf5e62748293e90a639d80e2ddd3cae08afc692fc74bc19f0b812687b5a3367.

| Image | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |
| baseline | aa68481517405723bffc4f334c20fc92de4eac782d684a4c2e263c9268845fe5 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | e683331203277554e93a90749c68e34bdf9a94c6f933265f1f185827645151a6 | c85aa90b5820fb858ebd965ac4bd5dc8df01440c9c77a30c83cbd653fed61d09 |

~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/slot15.py"
python3 -B "$dir/value_task.py" --replay "$dir/slot15.json.gz" --sha256 abf5e62748293e90a639d80e2ddd3cae08afc692fc74bc19f0b812687b5a3367
~~~
