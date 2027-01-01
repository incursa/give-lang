# Slot 19 · Balance with a shared emitter descriptor

[Protocol and IL check](Descriptor.md) · [Controls](README.md) · [Evidence](slot19.json.gz)

**All 48 Give pairs improved over seq.** Cached time fell 65.81% on JIT and 62.07% on Native AOT. The resulting service took about 1.12× matched C# time, with the same 432 managed bytes per request.

**Held work still costs more than matched C#.** Paired times fell 17.78% JIT and 17.76% Native AOT against seq. Give took 1.542× and 2.232× matched C# time respectively and used 1,464 B, about 432 B above matched and 1,152 B above direct. The [earlier pairFive capture](Slot11.md) recorded 1,544 B held. These comparisons used separate reservations and do not identify the incremental effect of the descriptor.

All 480 probes and 24 full traversals matched the original pair controls. Both providers were admitted, Offset had settled and Asset and the service were pending before release. Direct AOT drifted upward 2.31% cached and 2.02% held. Matched held AOT changed direction with order. Give agreed across order groups. Direct lacks the additional isolation and error handling of the other arms.

## Time per request

Each arrow gives the median of 12 process medians of batch means, seq → candidate, in ns. Each change is the median of 12 paired ratios. Brackets show sorted positions 3 and 10. The flag requires a change of at least 5% and an exploratory interval excluding zero change.

| Case | Mode | Give | Give change | Faster pairs | Flag | Direct C# | Matched C# |
| --- | --- | ---: | ---: | ---: | --- | ---: | ---: |
| Cached | JIT | 253.44 → 86.95 | -65.81% [-66.03%, -65.32%] | 12/12 | faster | 28.12 → 28.59 | 77.40 → 77.64 |
| Cached | AOT | 253.73 → 96.22 | -62.07% [-62.39%, -61.73%] | 12/12 | faster | 26.20 → 26.95 | 83.79 → 85.23 |
| Held | JIT | 1290.64 → 1059.50 | -17.78% [-18.33%, -17.52%] | 12/12 | faster | 204.41 → 203.73 | 685.42 → 686.88 |
| Held | AOT | 939.73 → 769.96 | -17.76% [-19.01%, -17.05%] | 12/12 | faster | 97.72 → 99.62 | 345.74 → 345.52 |

## Control drift, order and CPU

Odd blocks start with the baseline. Even blocks reverse the preceding launch order. CPU is process user plus system time, measured separately from elapsed time.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU ns | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | +0.34% [-1.09%, +4.46%] | +0.70% [-0.36%, +1.87%] | -65.73% / -65.85% | 254.39 → 95.26 | -62.61% [-62.89%, -62.10%] |
| Cached | AOT | +2.31% [+0.39%, +4.47%] | +1.43% [-0.74%, +3.21%] | -62.07% / -62.17% | 256.35 → 102.25 | -60.21% [-60.36%, -59.64%] |
| Held | JIT | -0.70% [-1.31%, +0.26%] | +0.38% [-0.29%, +1.24%] | -17.65% / -18.06% | 1294.23 → 1064.41 | -17.69% [-18.60%, -17.21%] |
| Held | AOT | +2.02% [+0.16%, +4.35%] | +0.09% [-0.75%, +1.66%] | -18.72% / -17.33% | 939.00 → 773.00 | -17.59% [-18.33%, -16.70%] |

## Paired residuals

Each ratio compares Give with C# within the candidate block. Negative differences mean Give took less time. The range spans all candidate process medians.

| Case | Mode | Give / direct | Give / matched | Give − matched ns before → after | Give range after, ns |
| --- | --- | ---: | ---: | ---: | ---: |
| Cached | JIT | 3.040 [3.018, 3.104] | 1.125 [1.106, 1.144] | 176.30 → 9.63 | 85.01–93.22 |
| Cached | AOT | 3.574 [3.501, 3.659] | 1.124 [1.115, 1.141] | 169.35 → 10.50 | 94.40–97.64 |
| Held | JIT | 5.190 [5.162, 5.245] | 1.542 [1.529, 1.552] | 606.26 → 371.04 | 1046.29–1072.50 |
| Held | AOT | 7.737 [7.617, 7.830] | 2.232 [2.205, 2.271] | 593.48 → 428.47 | 749.88–783.56 |

## Managed bytes per request

Process-wide counters include the harness. Each paired Give change was constant across its 12 blocks. No live object inspection was used.

| Case | Mode | Give | Give change | Direct C# | Matched C# | Candidate Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | 1536.0034 → 432.0076 | -1103.995789 | 72.0050 → 72.0050 | 432.0076 → 432.0076 | +0.0000 |
| Cached | AOT | 1472.0975 → 432.1047 | -1039.992859 | 72.0989 → 72.0995 | 432.1041 → 432.1047 | +0.0000 |
| Held | JIT | 2496.0008 → 1464.0034 | -1031.997437 | 312.0076 → 312.0076 | 1032.0034 → 1032.0034 | +432.0000 |
| Held | AOT | 2432.0924 → 1464.0981 | -967.994263 | 312.1041 → 312.1047 | 1032.0975 → 1032.0981 | +432.0000 |

## Identity and replay

Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor with tiering off. Second CPU snapshots around the 12 blocks ranged from 82.79% to 94.13% idle with median 86.69%. Each capture retains 288 serial launches and 4,608 measured batches covering 37,748,736 requests. First traversals and warmups are separate. No retries or filtering. Individual clocks are quantized. The intervals do not account for dependence across blocks or multiple comparisons.

Source b100aebbecf4087dd3efb3c330590678d808e6d5. Both arms use seq. Only the candidate adds the remaining overlays in order. The first checksum in the following list is seq.

4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 2d5519bbd752b2ee74c9a167181230de8370759f52fb058dc178e81d79be5b4e → e413c1470a80b01fd2abb293cd21df3d3b90c5f4eb252f1e96b9e5cd2bb3214e

| Build | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |
| baseline | aa68481517405723bffc4f334c20fc92de4eac782d684a4c2e263c9268845fe5 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 5b8bf683036e10965013c116d3f7495f1f8e2404c2df1cad4ccbd7408f514c75 | 0e8f40f4baec9967c44f0f1d9409c4807b777344153b798daadae9453f642bb4 |

Manifest SHA-256 9132b610d679a0a0435a914a67ab5acb753abad3cbe6d0784bf6694e53f01755. Bundle SHA-256 6803bcc8f531d9bb5f449158230b3ce73019576835b6f633e6f549bbfb745329.

~~~sh
dir=Benchmarks/ServiceBalance
python3 -B "$dir/slot19.py"
python3 -B "$dir/descriptor.py" --replay "$dir/slot19.json.gz" --sha256 6803bcc8f531d9bb5f449158230b3ce73019576835b6f633e6f549bbfb745329
~~~

The second command reconstructs the full summary, including all paired ratios, raw block estimates, first traversals, allocation and CPU contrasts.
