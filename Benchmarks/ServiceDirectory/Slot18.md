# Slot 18 · Directory with direct provider results

[Protocol](Protocol.md) · [Controls](README.md) · [Evidence](slot18.json.gz)

**Cached JIT slowed 44.20% in the median and all 12 process pairs were slower.** Cached Native AOT improved 4.59%, below the flag threshold. All arms allocated about 72 bytes per cached request. The three callbacks are mandatory and sequential. This reproduces the concern about completed JIT work on a second service without Quote's conditional branch.

**Held requests improved 11.66% JIT and 20.19% Native AOT.** Give used 232 managed bytes per request, down 208 B from seq. This matches the direct C# allocation and is 160 B below matched C#. Give took 0.963× the matched JIT time and 0.856× the matched Native AOT time. Direct C# remained faster and has weaker isolation and error semantics.

All 672 controls and 24 complete traces passed. Each held request required Resolve and the service to remain pending, with Fetch and Badge absent before release. The same production stack as [Slot 17](../ServiceVariants/Direct17.md) ran against the common seq baseline. No median C# change exceeded 2%. Matched cached JIT and direct held AOT changed direction with launch order. Both order groups agreed on direction for all Give cells.

## Time per request

Each arrow gives the median of 12 process medians of batch means, seq → candidate, in ns. Each change is the median of 12 paired ratios. Brackets show sorted positions 3 and 10. The flag requires a change of at least 5% and an exploratory interval excluding zero change.

| Case | Mode | Give | Give change | Faster pairs | Flag | Direct C# | Matched C# |
| --- | --- | ---: | ---: | ---: | --- | ---: | ---: |
| Cached | JIT | 85.44 → 123.16 | +44.20% [+43.62%, +46.47%] | 0/12 | slower | 33.65 → 33.60 | 76.27 → 76.02 |
| Cached | AOT | 71.22 → 68.38 | -4.59% [-5.52%, -2.22%] | 12/12 | — | 30.25 → 30.74 | 66.32 → 65.87 |
| Held | JIT | 321.90 → 283.26 | -11.66% [-12.64%, -10.61%] | 12/12 | faster | 149.17 → 148.56 | 294.08 → 294.95 |
| Held | AOT | 179.28 → 144.64 | -20.19% [-21.24%, -17.26%] | 12/12 | faster | 78.77 → 79.47 | 170.83 → 167.61 |

## Control drift, order and CPU

Odd blocks start with the baseline. Even blocks reverse the preceding launch order. CPU is process user plus system time, measured separately from elapsed time.

| Case | Mode | Direct change | Matched change | Give odd / even | Give CPU ns | Give CPU change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | +0.50% [-1.57%, +1.90%] | +0.31% [-1.73%, +1.50%] | +44.72% / +44.18% | 87.76 → 126.07 | +43.44% [+42.23%, +44.87%] |
| Cached | AOT | +1.52% [-0.91%, +3.10%] | -0.76% [-1.41%, -0.07%] | -5.32% / -3.15% | 72.08 → 69.02 | -4.49% [-5.36%, -1.80%] |
| Held | JIT | -0.34% [-1.42%, +0.37%] | +0.23% [-0.27%, +1.40%] | -12.10% / -11.27% | 329.30 → 292.39 | -11.01% [-12.30%, -10.41%] |
| Held | AOT | +0.32% [-0.61%, +1.78%] | -0.99% [-4.11%, +0.41%] | -18.93% / -20.78% | 184.79 → 151.64 | -18.97% [-20.00%, -15.93%] |

## Paired residuals

Each ratio compares Give with C# within the candidate block. Negative differences mean Give took less time. The range spans all candidate process medians.

| Case | Mode | Give / direct | Give / matched | Give − matched ns before → after | Give range after, ns |
| --- | --- | ---: | ---: | ---: | ---: |
| Cached | JIT | 3.657 [3.630, 3.688] | 1.625 [1.586, 1.640] | 9.03 → 47.53 | 121.96–126.34 |
| Cached | AOT | 2.220 [2.172, 2.256] | 1.038 [1.025, 1.052] | 4.65 → 2.47 | 67.07–70.05 |
| Held | JIT | 1.912 [1.888, 1.929] | 0.963 [0.956, 0.966] | 27.09 → -10.80 | 279.98–288.37 |
| Held | AOT | 1.825 [1.809, 1.845] | 0.856 [0.851, 0.877] | 9.47 → -24.20 | 141.63–148.23 |

## Managed bytes per request

Process-wide counters include the harness. Each paired Give change was constant across its 12 blocks. No live object inspection was used.

| Case | Mode | Give | Give change | Direct C# | Matched C# | Candidate Give − matched |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Cached | JIT | 72.0050 → 72.0050 | +0.000000 | 72.0050 → 72.0050 | 72.0050 → 72.0050 | +0.0000 |
| Cached | AOT | 72.1006 → 72.1015 | +0.000916 | 72.1006 → 72.1015 | 72.1006 → 72.1015 | +0.0000 |
| Held | JIT | 440.0076 → 232.0076 | -208.000000 | 232.0076 → 232.0076 | 392.0076 → 392.0076 | -160.0000 |
| Held | AOT | 440.1057 → 232.1066 | -207.999084 | 232.1057 → 232.1066 | 392.1057 → 392.1066 | -160.0000 |

## Identity and replay

Apple M4 Pro arm64, .NET 10.0.16, SDK 10.0.302, one logical processor with tiering off. Second CPU snapshots around the 12 blocks ranged from 78.90% to 90.46% idle with median 86.28%. Each capture retains 288 serial launches and 4,608 measured batches covering 37,748,736 requests. First traversals and warmups are separate. No retries or filtering. Individual clocks are quantized. The intervals do not account for dependence across blocks or multiple comparisons.

Source b100aebbecf4087dd3efb3c330590678d808e6d5. Both arms use seq. Only the candidate adds the remaining overlays in order. The first checksum in the following list is seq.

4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3 → 6253eccca4c95e51523fe96ae5bf065e05078d96f2f77dd4c55dc0b9b257eda0 → d70a279725629ec999c858f9af0e44b9547760e4bd814059c6ec9677bb150e3d → 734785cdeeb710d12eced57ec3c34795293352806e796d58f413bad10cd3ac92

| Build | MatchedFlows.dll | Monad.Runtime.dll |
| --- | --- | --- |
| baseline | aa68481517405723bffc4f334c20fc92de4eac782d684a4c2e263c9268845fe5 | f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 |
| candidate | 838bd7a7c63dbde60ca96445bbe935f2b5be606e4830a2232e1d64fdfd30c2e3 | 2101c747458a91c64dbafaa3fc1d54a7238c0206aa55dcfd2b05f60189570aa1 |

Manifest SHA-256 e96dcba5ebf62e611929288f60c8b4636153e456b968d1a6e18912d381f50fd3. Bundle SHA-256 d38d5a46c4b261645a4506271d18b7f8be84b7c5304a3c787d90f2657ef3a087.

~~~sh
dir=Benchmarks/ServiceDirectory
python3 -B "$dir/slot18.py"
python3 -B "$dir/campaign.py" --replay "$dir/slot18.json.gz" --sha256 d38d5a46c4b261645a4506271d18b7f8be84b7c5304a3c787d90f2657ef3a087
~~~

The second command reconstructs the full summary, including all paired ratios, raw block estimates, first traversals, allocation and CPU contrasts.
