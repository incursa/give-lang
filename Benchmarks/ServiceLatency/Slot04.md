# Slot 04 · Sequential and independent reads

The sequence change cut median paired batch time on all ten sequential cells. Completed calls fell 11.9–27.4% and held calls fell 6.5–8.8%. The four independent Balance cells used the frame route. All four intervals included no change, with candidate point estimates from −0.17% to +1.34%. Every C# control interval included no change. No cell showed a resolved slowdown. Small changes remain possible.

[Protocol and boundaries](README.md) · [Launch archive](slot04.json.gz) · [Offline replay](slot04.py)

## Batch time

Give and C# columns show ns per request, the median across 12 fresh processes of each process's median batch mean. The changes are medians of within-block ratios, so they can differ from ratios of the displayed times. Brackets give sorted paired ratios 3 and 10 expressed as changes. The final column pairs candidate Give with candidate C#.

| Case | Mode | Give before → after | Give change [interval] | C# before → after | C# change | Give / C# |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 60.01 → 51.71 | -11.94% [-16.19%, -10.33%] | 12.45 → 12.42 | -0.07% | 4.18× |
| quote-skip | AOT | 39.56 → 31.82 | -19.30% [-20.64%, -18.53%] | 14.66 → 14.78 | +0.04% | 2.15× |
| quote-ready | JIT | 121.81 → 91.50 | -24.68% [-26.07%, -22.60%] | 32.75 → 33.08 | +0.95% | 2.78× |
| quote-ready | AOT | 92.82 → 70.10 | -24.81% [-25.25%, -23.90%] | 33.11 → 33.16 | -0.25% | 2.12× |
| quote-held | JIT | 372.89 → 344.61 | -7.65% [-8.37%, -7.11%] | 163.01 → 163.73 | +0.23% | 2.11× |
| quote-held | AOT | 197.43 → 183.39 | -7.39% [-8.69%, -6.19%] | 85.65 → 85.42 | +0.59% | 2.15× |
| directory-cached | JIT | 119.95 → 86.78 | -27.42% [-28.00%, -26.55%] | 34.74 → 34.71 | +0.01% | 2.49× |
| directory-cached | AOT | 88.68 → 70.80 | -20.15% [-20.65%, -19.86%] | 31.78 → 32.16 | +0.82% | 2.21× |
| directory-held | JIT | 355.36 → 323.58 | -8.80% [-9.13%, -8.14%] | 149.35 → 150.10 | +0.42% | 2.16× |
| directory-held | AOT | 190.38 → 178.37 | -6.48% [-7.14%, -5.83%] | 81.86 → 81.79 | -0.96% | 2.19× |
| balance-cached | JIT | 264.94 → 265.65 | +0.12% [-2.82%, +3.52%] | 28.28 → 27.90 | -0.36% | 9.52× |
| balance-cached | AOT | 262.07 → 265.10 | +1.34% [-1.41%, +3.00%] | 27.87 → 27.70 | +0.92% | 9.42× |
| balance-held | JIT | 1309.95 → 1303.69 | -0.17% [-1.15%, +0.83%] | 204.03 → 205.01 | +0.64% | 6.37× |
| balance-held | AOT | 940.48 → 947.18 | +1.25% [-0.20%, +2.26%] | 99.76 → 101.00 | +0.68% | 9.42× |

## Suspension and allocation

Quote skip suppressed all downstream work. Quote held checked the pending lookup before publication. Directory held admitted only the first read. Balance held admitted both independent reads and completed the second before release. The driver checked a pending export and a pending provider, released it once and consumed the result before the next request. These are genuine suspensions with inline release, without a required thread switch. Balance measures independent admissions, with no claim of parallel CPU speedup.

Process-wide managed bytes per request stayed effectively constant across revisions. Small fractions include harness and runtime allocations. On the candidate, held Quote allocated about 216 bytes more than C# and held Directory about 208 more. Balance allocated roughly 1,400–2,184 extra bytes even with the same providers. Its remaining 6.37–9.52× time gap warrants a separate investigation of independent admissions. The data cannot isolate the cost of an individual allocation or dispatch.

The next table shows candidate medians, with both builds' allocation for comparison. CPU change uses the 12 paired Give CPU ratios. Throughput is millions of completed requests per second in this serial loop. The last two columns show how the paired time estimate changes with block order.

| Case | Mode | Give B before → after | C# B before → after | CPU ns Give / C# | Give CPU change | M/s Give / C# | Give time change odd / even |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.00 → 0.00 | 0.00 → 0.00 | 52.15 / 12.55 | -12.15% | 19.21 / 80.10 | -11.94% / -12.59% |
| quote-skip | AOT | 0.10 → 0.10 | 0.10 → 0.10 | 31.89 / 14.92 | -19.35% | 31.42 / 67.32 | -20.10% / -19.06% |
| quote-ready | JIT | 216.01 → 216.01 | 216.01 → 216.01 | 97.19 / 38.40 | -23.67% | 10.45 / 26.57 | -25.14% / -24.35% |
| quote-ready | AOT | 216.10 → 216.10 | 216.10 → 216.10 | 73.52 / 36.90 | -23.91% | 13.62 / 27.20 | -24.17% / -24.94% |
| quote-held | JIT | 520.01 → 520.01 | 304.01 → 304.01 | 348.47 / 169.12 | -7.53% | 2.88 / 5.96 | -7.84% / -7.58% |
| quote-held | AOT | 520.10 → 520.10 | 304.10 → 304.10 | 185.34 / 88.94 | -7.30% | 5.40 / 11.26 | -7.12% / -8.29% |
| directory-cached | JIT | 72.01 → 72.01 | 72.01 → 72.01 | 89.34 / 36.71 | -26.54% | 11.41 / 28.16 | -27.47% / -27.10% |
| directory-cached | AOT | 72.10 → 72.10 | 72.10 → 72.10 | 71.55 / 32.87 | -19.97% | 14.00 / 30.55 | -20.40% / -19.99% |
| directory-held | JIT | 440.01 → 440.01 | 232.01 → 232.01 | 331.04 / 157.49 | -8.69% | 3.04 / 6.41 | -8.38% / -8.90% |
| directory-held | AOT | 440.11 → 440.11 | 232.11 → 232.11 | 183.66 / 89.02 | -6.77% | 5.45 / 11.26 | -6.54% / -6.48% |
| balance-cached | JIT | 1536.00 → 1536.00 | 72.01 → 72.01 | 268.06 / 30.00 | +0.85% | 3.73 / 34.49 | +1.34% / -0.04% |
| balance-cached | AOT | 1472.10 → 1472.10 | 72.10 → 72.10 | 268.10 / 28.69 | +1.32% | 3.73 / 34.98 | +0.62% / +2.56% |
| balance-held | JIT | 2496.00 → 2496.00 | 312.01 → 312.01 | 1307.54 / 213.94 | -0.14% | 0.76 / 4.71 | -0.31% / -0.17% |
| balance-held | AOT | 2432.09 → 2432.09 | 312.11 → 312.11 | 951.31 / 108.10 | +1.42% | 1.05 / 9.26 | +0.92% / +1.25% |

## Clocks and replay

There were 672 fresh launches, 10,752 measured batches and 88,080,384 measured requests, with no discarded launches. The second CPU snapshots before and after each block ranged from 82.36% to 88.20% idle, median 86.33%. All CPU totals cleared the 100-microsecond reporting threshold. The paired intervals are exploratory per cell, without adjustment for multiple comparisons. Shared host activity and adjacent blocks can introduce dependence.

**Short individual timings are resolution-limited.** Of 1,376,256 empty timestamp pairs, 1,071,352 returned zero and 304,621 returned 41 or 42 ns. The median empty pair was zero in every arm summary. This makes the planned ten-times-median check insensitive. A zero reading does not imply zero work. Retain the complete observations and use batch time for comparisons. No subtraction, request-level speedup ratios or tail estimates.

The following is an additional diagnostic after reviewing the timestamps. The original clock flag is unchanged. Flag any arm whose median empty pair is zero and whose median individual request duration falls below ten observed 42 ns steps. This deliberately conservative flag has no effect on inclusion or on the primary statistic. Values are medians of process medians in ns. An asterisk marks coarse resolution. In particular, the reported zero for C# denial in both deployments is a quantized reading.

| Case | Mode | Previous Give | Candidate Give | Previous C# | Candidate C# |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 42&#42; | 42&#42; | 0&#42; | 0&#42; |
| quote-skip | AOT | 42&#42; | 42&#42; | 0&#42; | 0&#42; |
| quote-ready | JIT | 125&#42; | 83&#42; | 41&#42; | 41&#42; |
| quote-ready | AOT | 83&#42; | 83&#42; | 41&#42; | 41&#42; |
| quote-held | JIT | 375&#42; | 333&#42; | 167&#42; | 166.5&#42; |
| quote-held | AOT | 208&#42; | 167&#42; | 83&#42; | 83&#42; |
| directory-cached | JIT | 125&#42; | 83&#42; | 41&#42; | 41&#42; |
| directory-cached | AOT | 83&#42; | 83&#42; | 41&#42; | 41&#42; |
| directory-held | JIT | 334&#42; | 333&#42; | 125&#42; | 125&#42; |
| directory-held | AOT | 167&#42; | 167&#42; | 83&#42; | 83&#42; |
| balance-cached | JIT | 209&#42; | 209&#42; | 41&#42; | 41&#42; |
| balance-cached | AOT | 250&#42; | 250&#42; | 41&#42; | 41&#42; |
| balance-held | JIT | 1250 | 1250 | 208&#42; | 208&#42; |
| balance-held | AOT | 875 | 916 | 84&#42; | 84&#42; |

Both builds used Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor and JIT tiering disabled. The baseline archive is b100aebbecf4087dd3efb3c330590678d808e6d5. The second adds only the unsigned overlay 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. The build manifest SHA-256 is e12d4e11388ed475572dbacaa8e2ee8673ba06ae049916fac64ddbae1ff445b7. The original compressed archive SHA-256 is 51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e.

~~~sh
python3 -B Benchmarks/ServiceLatency/slot04.py
python3 -B Benchmarks/ServiceLatency/lab.py --replay Benchmarks/ServiceLatency/slot04.json.gz --sha256 51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e
~~~

The second command includes raw paired ratios, process ranges, order groups, first traversals, CPU seconds per wall second, closed-loop request medians and empty timestamp observations. All per-request samples, raw CPU and batch counters are in the compressed launch archive.
