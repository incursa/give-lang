# Manual callback state machine

Keep the [previous candidate](Slot02.md). The extra state machine cost about 16% in Native AOT on both admission mixes. Both AOT passes were slower in each mix. JIT changes were below 0.4% in either direction. Both versions kept the same callback context checks and allocated equal bytes on this workload. This result provides no performance reason to maintain a manual state machine.

[Plan](Repeat.md) · [Inputs and controls](Protocol.md) · [Previous candidate raw](evidence/slot03/baseline.json.gz) · [Manual candidate raw](evidence/slot03/candidate.json.gz) · [Host snapshots](evidence/slot03/load.json)

## Completed providers

Times are ns per request. Each cell shows A and B pass medians. The change compares the two builds' medians of pass medians. Ratios use the median of the two pass ratios.

| Case | Deployment | Give previous A / B | Give manual A / B | Give change | C# previous A / B | C# manual A / B | C# change | Give / C# previous → manual |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Rare | JIT | 59.225 / 58.228 | 58.777 / 58.594 | −0.07% | 15.869 / 15.808 | 15.849 / 15.666 | −0.51% | 3.708 → 3.724 |
| Rare | AOT | 37.252 / 37.272 | 43.233 / 43.498 | +16.38% | 16.663 / 16.785 | 16.479 / 16.744 | −0.67% | 2.228 → 2.611 |
| Dense | JIT | 100.586 / 102.580 | 101.644 / 102.132 | +0.30% | 47.018 / 44.148 | 44.250 / 45.166 | −1.92% | 2.231 → 2.279 |
| Dense | AOT | 79.020 / 80.078 | 92.692 / 92.509 | +16.41% | 42.155 / 42.358 | 42.073 / 42.827 | +0.46% | 1.882 → 2.182 |

All arms allocated 13.5 calling-thread managed bytes per rare request and 202.5 per dense request. Each traversal had 2,048 requests with 128 or 1,920 downstream admissions respectively. All A/B comparisons agreed on exceeding 1.10× C# and none shifted by over 10%. The previous candidate exceeded 2× except dense AOT. The manual candidate exceeded 2× throughout. C# ranges exceeded 10% of their median for previous rare AOT B, previous dense JIT A and B, manual rare JIT B and manual dense JIT A. No Give ranges crossed that threshold.

This is exploratory. Host snapshots reported 80.7% and 88.27% idle, with the coordinator reporting approximately one core occupied by Finder. No system settings were changed. Two passes cannot separate all machine and rebuild effects. These times cover only already-completed providers. They do not establish latency under load, a service tail or a general regression.

## Reproduce the analysis

~~~sh
python3 -B Benchmarks/ServiceFollowup/slot03.py
~~~

The replay verifies the [slot 02 candidate](evidence/slot02/candidate.json.gz) as the exact new baseline, both archived launch streams, checked work and errors, and the recorded chronological order. The [same paired schedule](paired.py) was used with an isolated overlay identity check. Both 36-launch preflights preceded previous A, manual A, manual B and previous B. Each pass reverses its predecessor within the same build. The shared lock covered load checks, validation and all 104 launches. All 288 measured batches, first traversals and warmups were retained without retries. Independent untimed checks also passed the manual candidate's SequenceChecks and QuoteChecks, including held calls and context isolation.

Apple M4 Pro arm64, macOS 27.2.1 build 26B131, SDK 10.0.302, .NET 10.0.16, Release. DOTNET_PROCESSOR_COUNT=1 and DOTNET_TieredCompilation=0. Sources are unsigned overlays on b100aebbecf4087dd3efb3c330590678d808e6d5. Both include seq.patch SHA-256 4386eb4cecfb2908f6214570977e1c2d1c3deba2b0b0f70c8158eb6046f432c3. Only the second includes seq2fixed.patch SHA-256 56851df8bde32e27e44019a94e066687c5f993c14ee3ac5d5c1519c75b02d024. The implementation owner retains the source patches separately.

Both inspections select async-sequence for sequential-int32 and the same Quoting.dll SHA-256 2112202960c0474df402716cc2ff16207519ba33ad62277d68e6792f14743697. The runtime SHA-256 changed from f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 to 65bfdb0cd3554fcca931d377fdba8eccf014c218e07b7b0901811083b8cb8768. The rebuilt JIT driver and AOT image hashes differ. Each build shares its driver between Give and C#.
