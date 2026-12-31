# Slot 06 · Smaller async boundaries for untraced calls

**The change saves about 40 managed bytes per held Quote request. Completed three-provider JIT got slower.** None of the six Give cells crossed the predeclared 5% median-change flag. The completed JIT interval reached +5.33%, so the experiment cannot exclude a material slowdown. Both launch orders show a slowdown, with a +3.70% paired CPU change. Treat the candidate as an allocation tradeoff. These results do not establish a general speedup.

[Decision protocol](Decision.md) · [Parent experiment](README.md) · [Full evidence](slot06.json.gz) · [Offline replay](slot06.py)

## Paired batch times

Each time in ns per request is the median across 12 fresh process medians of 16 batch means. The change compares within-block ratios, with sorted positions 3 and 10 in brackets. Medians of ratios need not equal ratios of medians. Skip denied after one call. Ready and held approved all three calls. A held lookup had to suspend the export and defer publication until release.

| Case | Mode | Give before → after | Paired change [interval] | C# before → after | Control change [interval] |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 52.34 → 51.99 | -1.49% [-2.83%, +2.68%] | 12.42 → 12.45 | +0.29% [-0.04%, +1.26%] |
| quote-skip | AOT | 31.32 → 31.05 | -1.44% [-3.75%, +0.83%] | 14.91 → 14.93 | +0.87% [-3.72%, +6.33%] |
| quote-ready | JIT | 92.02 → 96.05 | +3.86% [+2.32%, +5.33%] | 32.70 → 32.84 | +0.50% [-1.05%, +5.05%] |
| quote-ready | AOT | 70.07 → 68.43 | -1.54% [-3.64%, -0.65%] | 33.10 → 34.31 | +3.03% [+2.19%, +5.30%] |
| quote-held | JIT | 347.83 → 345.74 | -0.66% [-1.30%, +0.85%] | 163.28 → 164.98 | +0.46% [-1.16%, +2.61%] |
| quote-held | AOT | 182.71 → 180.17 | -1.22% [-3.36%, +0.50%] | 86.86 → 87.23 | +0.08% [-2.13%, +3.64%] |

Completed AOT showed a small improvement while its C# control moved in the opposite direction. Avoid attributing the entire ratio shift to the provider change. Both held intervals span no change. The opposite order directions on skip AOT and held JIT also suggest caution. No C# median drift reached 5%.

| Case | Mode | Give odd / even | C# odd / even | Give CPU change | C# CPU change | Give / C# before → after |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| quote-skip | JIT | -1.88% / -1.49% | +0.50% / +0.28% | -1.77% | +0.46% | 4.217 → 4.132 |
| quote-skip | AOT | -1.96% / +0.41% | -1.63% / +1.83% | -1.64% | +0.68% | 2.123 → 2.084 |
| quote-ready | JIT | +3.55% / +4.45% | -0.44% / +1.30% | +3.70% | +1.17% | 2.815 → 2.918 |
| quote-ready | AOT | -1.45% / -1.91% | +3.03% / +3.37% | -1.52% | +3.72% | 2.132 → 2.015 |
| quote-held | JIT | -0.70% / +0.01% | +0.55% / -0.05% | -0.26% | +1.62% | 2.126 → 2.103 |
| quote-held | AOT | -0.01% / -2.30% | +0.46% / -0.41% | -0.92% | -0.25% | 2.102 → 2.072 |

## Allocation, separate from timing

Process-wide managed bytes per request include the harness. Each row's paired change was identical in all 12 blocks at the recorded precision. The extra AOT fraction is 24 bytes across 131,072 requests in each measured process, also observed on the control. No overhead was subtracted. On the held path, the within-build Give excess over C# went from 216 to 176 bytes on both deployments. The completed paths have no comparable saving. No layout probe ran for this candidate, so these counters cannot establish an individual object's size.

| Case | Mode | Give B before → after | Give change | C# B before → after | C# change |
| --- | --- | ---: | ---: | ---: | ---: |
| quote-skip | JIT | 0.000793 → 0.000793 | +0.000000 | 0.000793 → 0.000793 | +0.000000 |
| quote-skip | AOT | 0.098755 → 0.098938 | +0.000183 | 0.098755 → 0.098938 | +0.000183 |
| quote-ready | JIT | 216.005005 → 216.005005 | +0.000000 | 216.005005 → 216.005005 | +0.000000 |
| quote-ready | AOT | 216.102722 → 216.102905 | +0.000183 | 216.102722 → 216.102905 | +0.000183 |
| quote-held | JIT | 520.005005 → 480.005005 | -40.000000 | 304.005005 → 304.005005 | +0.000000 |
| quote-held | AOT | 520.102722 → 480.102905 | -39.999817 | 304.102722 → 304.102905 | +0.000183 |

## Controls and limits

All 56 full untimed controls passed. The two builds had identical generated Quoting.dll and MatchedFlows.dll, route inspections, C# references and inputs. SequenceChecks and QuoteChecks passed separately against the candidate DLLs, including binary-provider checks. The measured Quote calls were unary and untraced. No timing result applies to binary providers, active tracing or other service mixes.

All 288 fresh serial launches and 4,608 measured batches were retained. Second pre- and post-block host samples ranged from 62.17% to 92.99% idle, median 82.56%. The experiment used Apple M4 Pro arm64, SDK 10.0.302, .NET 10.0.16, a logical processor count of one and JIT tiering off. Individual timestamps remain quantized. The paired intervals are exploratory with no multiple-comparison adjustment and possible host dependence. No retries, pooling, tail claims or preference for a favorable order.

The prior candidate is exactly the Slot 04 after build. The new candidate changes the runtime SHA-256 from f2922366cc64515401ba51f125a1cbaddcecd57720bdac6fe368aa8cea852c16 to d3c8caf9094c982e79fdf6f113d24dcb15ab227b3a01634f324a93266d36e119. The [decision protocol](Decision.md) records the base and both ordered overlay pins. Manifest SHA-256 dfb1c658a6efc1fc46da536548d0fb2684a04a7365627199473bd1159a41b02d. Archive SHA-256 cd92217ee240482b6234c0a182a2c03559a10ece7f12b63b9fec2f63f74f3d9c.

~~~sh
python3 -B Benchmarks/ServiceLatency/slot06.py
python3 -B Benchmarks/ServiceLatency/decision.py --replay Benchmarks/ServiceLatency/slot06.json.gz --sha256 cd92217ee240482b6234c0a182a2c03559a10ece7f12b63b9fec2f63f74f3d9c
~~~

The second command reports every change, individual paired ratios, first traversal, CPU, allocation and process observations. For independent preflight with the exact Slot 04 candidate directory, use decision.py --baseline "$SEQ_WORK" --candidate "$SPLIT_WORK" --common "$SEQ_PATCH" --edit "$SPLIT_PATCH" --pins "$NEW_PINS". Use the [parent build instructions](README.md) in an isolated copy of each overlay. Rebuilding on another machine can change artifact hashes. The frozen comparison intentionally refuses changes to the earlier baseline. Capturing requires a separate exclusive reservation and fresh destination.
