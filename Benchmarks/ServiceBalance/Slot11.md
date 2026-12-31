# Slot 11 · Balance with independent reads

**The pairFive candidate reduced cached time by 61–64% and held time by 17–18%.** Every Give process pair moved in the same direction, in both launch orders. All four cells met the 5% screening criterion. The large remaining cost is the held join. Give allocated 512 more bytes per suspended request than the five-scope C# implementation and took 1.55× its JIT time and 2.22× its Native AOT time.

[Predeclared protocol](Protocol.md) · [What the controls cover](README.md) · [Raw observations](slot11.json.gz) · [Offline replay](slot11.py)

## Paired service time

The providers received the same account. Cached means both tasks were complete. Held means the caller observed the first read and the export pending, with the second read already admitted and completed, before releasing the first exactly once. The control gate also exercised two pending providers in either release order. This establishes concurrent admission. The workload has one top-level request in flight with local providers.

Times are ns per request, the median of 12 fresh process medians of batch means. The changes are medians of 12 within-block ratios. Brackets give sorted positions 3 and 10. The paired changes can differ from ratios of displayed medians. Direct C# uses the original MatchedMore method. Matched C# uses five asynchronous scopes and the tested CLR callback protections. Neither arm calls the generated service.

| Providers | Mode | Give before → after | Give change [interval] | Direct C# | Matched C# |
| --- | --- | ---: | ---: | ---: | ---: |
| Cached | JIT | 253.90 → 91.48 | -64.07% [-65.10%, -62.97%] | 28.03 → 28.67 | 79.18 → 78.43 |
| Cached | AOT | 254.20 → 98.92 | -61.23% [-61.39%, -60.46%] | 26.26 → 26.84 | 84.94 → 86.54 |
| Held | JIT | 1294.08 → 1068.68 | -17.29% [-17.68%, -17.05%] | 204.47 → 205.27 | 687.75 → 686.24 |
| Held | AOT | 936.98 → 772.55 | -17.65% [-18.22%, -16.92%] | 98.76 → 100.49 | 345.78 → 348.83 |

## Control drift, order and CPU

Both cached AOT controls moved upward, by 2.38% direct and 2.62% matched. Direct held AOT also rose 1.58%. No C# median changed by 5%. Some control changes reverse direction with order. The original general frame and candidate differed in compiler and runtime code. These comparisons do not isolate the cost of any single operation.

| Providers | Mode | Direct change | Matched change | Give odd / even | Give CPU ns before → after | CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | +1.71% [-0.91%, +3.93%] | +0.14% [-2.10%, +0.86%] | -63.88% / -64.24% | 255.60 → 99.32 | -61.23% [-62.37%, -60.34%] |
| Cached | AOT | +2.38% [+0.92%, +3.98%] | +2.62% [+0.23%, +4.29%] | -61.11% / -61.29% | 257.66 → 106.20 | -58.86% [-59.04%, -58.37%] |
| Held | JIT | +0.49% [-0.39%, +1.36%] | -0.03% [-0.68%, +1.23%] | -17.49% / -17.27% | 1294.98 → 1071.98 | -17.11% [-17.41%, -16.92%] |
| Held | AOT | +1.76% [+0.59%, +3.60%] | +1.06% [-0.71%, +2.95%] | -17.89% / -17.25% | 937.61 → 776.83 | -17.21% [-18.15%, -16.51%] |

Within the candidate, direct C# remains a lower-work reference. It has no per-provider isolation or trace handling and skips the second provider after a synchronous first throw. Matched C# keeps the five application-specific async scopes and the tested error and context behavior. It uses a fixed addition and an ordinary conditional join. Give also supports general slot failure handling. The remaining time differences include all of these implementation choices.

| Providers | Mode | Give / direct [interval] | Give / matched [interval] | Give − matched ns before → after | Give range after, ns |
| --- | --- | ---: | ---: | ---: | ---: |
| Cached | JIT | 3.209 [3.166, 3.273] | 1.170 [1.152, 1.179] | 176.35 → 13.18 | 89.54–95.24 |
| Cached | AOT | 3.677 [3.659, 3.785] | 1.140 [1.128, 1.156] | 169.53 → 12.11 | 97.89–104.26 |
| Held | JIT | 5.202 [5.129, 5.241] | 1.554 [1.540, 1.566] | 606.34 → 380.82 | 1051.85–1169.75 |
| Held | AOT | 7.676 [7.594, 7.806] | 2.218 [2.187, 2.240] | 594.25 → 425.08 | 753.43–784.49 |

## Managed allocation

Process-wide managed bytes per request include all measured work and small harness fractions. Changes are paired candidate minus baseline. All 12 blocks had identical Give byte differences per cell. No background subtraction, object layout probe or instrumentation was added to the timed path.

| Providers | Mode | Give before → after | Paired change | Direct C# | Matched C# | Candidate Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | 1536.0034 → 432.0076 | -1103.995789 | 72.0050 → 72.0050 | 432.0076 → 432.0076 | +0.0000 |
| Cached | AOT | 1472.0975 → 432.1047 | -1039.992859 | 72.0989 → 72.0995 | 432.1041 → 432.1047 | +0.0000 |
| Held | JIT | 2496.0008 → 1544.0034 | -951.997437 | 312.0076 → 312.0076 | 1032.0034 → 1032.0034 | +512.0000 |
| Held | AOT | 2432.0924 → 1544.0981 | -887.994263 | 312.1041 → 312.1047 | 1032.0975 → 1032.0981 | +512.0000 |

The candidate's approximate totals were 432 bytes cached and 1,544 bytes held. Those are about 360 and 1,232 bytes above direct C# respectively. Matched C# allocated the same as Give in the cached cases. The 512-byte held excess warrants separate investigation. These counters alone cannot identify the allocated types.

## Route, conditions and replay

The same verified plan b7bd5882dd14ef85e35eada2d9b9617978307a3feaeaced67e8282a5b2b8d5b2 ran before and after. The baseline selected async-frame for independent-admissions. The candidate selected async-independent for independent-int-pair. Both inspections show two callback sites and one join. The reported object-array, slot-array and lazy-cell counts changed from 3, 5 and 4 to zero. Those structural counts are distinct from measured bytes.

The host was an Apple M4 Pro arm64 with .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. The coordinator reported Finder and mediaanalysisd using roughly one core each at grant. They were left running. Second host snapshots before and after each block ranged from 69.49% to 84.19% idle with a median of 75.07%. These results are exploratory. Shared background activity, order and dependence across neighboring processes may affect intervals. No correction for multiple comparisons or extrapolation to tail latency or parallel CPU scaling.

All 480 adversarial checks and 24 complete traces passed. There were 288 fresh serial launches, 4,608 measured batches and 37,748,736 measured requests. The same lock covered the host snapshots and all launches. No retries or omitted launches. The raw archive retains the separate first traversal, every batch, CPU and allocation counters, and individual durations with empty timestamp pairs. Individual durations are quantized. No individual latency ratios are inferred.

The signed archive is b100aebbecf4087dd3efb3c330590678d808e6d5. Both builds include seq.patch 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. The candidate adds pairFive.patch 2d5519bbd752b2ee74c9a167181230de8370759f52fb058dc178e81d79be5b4e. Both are unsigned overlays. Manifest SHA-256 63663707f225c8624d4b0332b2f114a36b356c592e641c312864b89ecf256dbb. Bundle SHA-256 77d81dd8a4ba2fcf1cf6230af2d01d54d4bf09e8261172b2a2eb97038b8602d5.

| Build | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |
| baseline | aa68481517405723bffc4f334c20fc92de4eac782d684a4c2e263c9268845fe5 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | e683331203277554e93a90749c68e34bdf9a94c6f933265f1f185827645151a6 | f5e3aa92126d80fa43cd634d34f698ae1a993d6aaeac40ba90aec886e6d91718 |

~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/slot11.py"
python3 -B "$dir/campaign.py" --replay "$dir/slot11.json.gz" --sha256 77d81dd8a4ba2fcf1cf6230af2d01d54d4bf09e8261172b2a2eb97038b8602d5
~~~

The second command exposes all paired ratios, individual block estimates, order groups, CPU observations, allocation deltas and controls.
