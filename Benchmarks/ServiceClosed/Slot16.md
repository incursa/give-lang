# Slot 16 · Quote with a closed arithmetic read

[Protocol](Protocol.md) · [Methods and controls](README.md) · [Archive](slot16.json.gz)

**The bound export helped ready requests and hurt denied requests on both targets.** Holding authorization gave a smaller split result. JIT was 1.65% slower, below the screening threshold, while Native AOT was 6.63% faster. Bound still took more time than closed matched C# in all six cells.

## Primary comparison

Both exports reside in the same DLL. The open arm passes the same pure Rate as a delegate returning a completed task. The bound entry takes only authorization and publication providers. Denied requests execute neither Rate nor publication. Held waits for authorization, unlike earlier Quote runs that held Lookup. Do not pool the two experiments.

Each estimate pairs the two process medians of batch means in each of 12 blocks. Brackets show positions 3 and 10 of the sorted paired estimates. Negative means less time or allocation for bound.

| Case | Target | Bound vs open | Odd / even | CPU change | Managed B delta | 5% flag |
| --- | --- | ---: | ---: | ---: | ---: | --- |
| Denied | JIT | +11.30% [+10.08%, +12.36%] | +11.31% / +11.25% | +11.15% [+8.91%, +12.34%] | +0.000 | slower |
| Denied | AOT | +9.29% [+8.81%, +11.26%] | +9.63% / +9.29% | +9.71% [+8.70%, +11.57%] | +0.000 | slower |
| Ready | JIT | -11.43% [-11.91%, -9.53%] | -10.60% / -11.54% | -11.66% [-12.58%, -11.05%] | -71.930 | faster |
| Ready | AOT | -17.04% [-17.88%, -15.18%] | -17.46% / -15.45% | -16.29% [-17.00%, -14.81%] | -71.930 | faster |
| Held | JIT | +1.65% [+1.34%, +3.44%] | +1.62% / +1.70% | +2.01% [+0.60%, +3.59%] | -79.930 | — |
| Held | AOT | -6.63% [-7.78%, -5.77%] | -7.52% / -5.78% | -6.41% [-7.22%, -4.78%] | -79.930 | faster |

## Batch time in ns per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 51.01 | 47.31 | 52.92 | 12.12 | 44.03 | 38.64 |
| Denied | AOT | 31.50 | 29.57 | 32.22 | 14.27 | 26.63 | 26.60 |
| Ready | JIT | 85.50 | 82.03 | 72.96 | 24.43 | 64.57 | 74.33 |
| Ready | AOT | 63.86 | 60.52 | 50.48 | 24.12 | 47.64 | 62.01 |
| Held | JIT | 321.87 | 309.96 | 315.87 | 136.36 | 284.87 | 293.35 |
| Held | AOT | 177.32 | 170.53 | 159.01 | 76.02 | 149.94 | 167.65 |

## Managed bytes per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 | 0.00 |
| Denied | AOT | 0.10 | 0.10 | 0.10 | 0.10 | 0.10 | 0.10 |
| Ready | JIT | 215.93 | 215.93 | 144.01 | 144.01 | 144.01 | 215.93 |
| Ready | AOT | 216.03 | 216.03 | 144.10 | 144.10 | 144.10 | 216.03 |
| Held | JIT | 591.93 | 519.93 | 440.01 | 296.01 | 448.01 | 535.93 |
| Held | AOT | 592.03 | 520.03 | 440.10 | 296.10 | 448.10 | 536.03 |

## Process CPU ns per request

| Case | Target | seq | open | bound | direct | matched | dynamic |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 51.17 | 47.62 | 53.03 | 12.31 | 44.13 | 38.81 |
| Denied | AOT | 31.57 | 29.64 | 32.35 | 14.34 | 26.78 | 26.69 |
| Ready | JIT | 91.35 | 87.78 | 77.19 | 28.83 | 68.86 | 79.80 |
| Ready | AOT | 67.62 | 64.25 | 53.83 | 27.84 | 50.89 | 65.85 |
| Held | JIT | 323.44 | 314.10 | 320.60 | 145.87 | 291.62 | 297.97 |
| Held | AOT | 177.99 | 172.53 | 161.43 | 79.57 | 152.25 | 168.42 |

## Additional paired time contrasts

Open was faster than seq in every cell. In particular, comparing bound with seq alone would obscure the small adverse held JIT result against open. The held allocation difference also depends on this choice, with approximately 592 B for seq, 520 B for open and 440 B for bound. These estimates include ABI and task differences. They do not assign costs to individual checks.

The two closed C# arms have two dynamic providers. Matched preserves isolation and observer fallback. Direct omits those protections. Dynamic C# has three isolated callbacks. Odd and even time contrasts agreed on direction throughout.

| Case | Target | Contrast | Time change | Odd / even | 5% flag |
| --- | --- | --- | ---: | ---: | --- |
| Denied | JIT | open/seq | -6.75% [-8.50%, -5.06%] | -6.02% / -8.37% | faster |
| Denied | JIT | bound/seq | +3.70% [+1.78%, +4.91%] | +4.10% / +3.20% | — |
| Denied | JIT | matched/dynamic | +14.71% [+11.90%, +15.62%] | +15.06% / +13.46% | slower |
| Denied | JIT | bound/matched | +20.21% [+16.83%, +21.90%] | +19.79% / +20.21% | slower |
| Denied | JIT | bound/direct | +330.07% [+328.62%, +341.06%] | +330.01% / +338.60% | slower |
| Denied | JIT | open/dynamic | +22.37% [+21.63%, +24.02%] | +23.58% / +22.18% | slower |
| Denied | AOT | open/seq | -6.19% [-7.55%, -5.75%] | -6.19% / -6.24% | faster |
| Denied | AOT | bound/seq | +2.59% [+0.77%, +4.75%] | +3.13% / +1.39% | — |
| Denied | AOT | matched/dynamic | +1.14% [-3.54%, +2.34%] | +0.01% / +1.31% | — |
| Denied | AOT | bound/matched | +21.96% [+18.41%, +23.38%] | +23.09% / +20.23% | slower |
| Denied | AOT | bound/direct | +127.80% [+118.08%, +143.51%] | +125.94% / +129.15% | slower |
| Denied | AOT | open/dynamic | +11.03% [+7.90%, +12.71%] | +11.29% / +10.05% | slower |
| Ready | JIT | open/seq | -4.00% [-6.19%, -2.48%] | -4.00% / -4.36% | — |
| Ready | JIT | bound/seq | -14.97% [-16.67%, -11.17%] | -14.97% / -15.46% | faster |
| Ready | JIT | matched/dynamic | -13.57% [-14.55%, -10.31%] | -12.08% / -13.76% | faster |
| Ready | JIT | bound/matched | +13.05% [+10.38%, +14.93%] | +11.89% / +14.46% | slower |
| Ready | JIT | bound/direct | +201.42% [+198.08%, +206.89%] | +198.46% / +202.05% | slower |
| Ready | JIT | open/dynamic | +10.12% [+8.51%, +11.15%] | +9.80% / +10.56% | slower |
| Ready | AOT | open/seq | -5.28% [-6.37%, -3.26%] | -3.91% / -5.76% | faster |
| Ready | AOT | bound/seq | -21.11% [-22.20%, -19.56%] | -21.18% / -21.11% | faster |
| Ready | AOT | matched/dynamic | -22.58% [-24.88%, -20.87%] | -23.48% / -22.58% | faster |
| Ready | AOT | bound/matched | +5.68% [+4.39%, +7.95%] | +4.62% / +6.94% | slower |
| Ready | AOT | bound/direct | +108.14% [+106.53%, +113.45%] | +107.61% / +108.78% | slower |
| Ready | AOT | open/dynamic | -1.84% [-3.60%, -1.23%] | -1.54% / -2.17% | — |
| Held | JIT | open/seq | -3.81% [-4.43%, -2.81%] | -3.72% / -3.81% | — |
| Held | JIT | bound/seq | -1.77% [-2.42%, -0.47%] | -1.39% / -2.03% | — |
| Held | JIT | matched/dynamic | -3.03% [-4.63%, -1.94%] | -3.63% / -3.03% | — |
| Held | JIT | bound/matched | +11.66% [+10.91%, +12.53%] | +12.18% / +11.01% | slower |
| Held | JIT | bound/direct | +131.94% [+130.15%, +133.56%] | +131.85% / +132.42% | slower |
| Held | JIT | open/dynamic | +5.61% [+4.77%, +6.19%] | +5.69% / +5.61% | slower |
| Held | AOT | open/seq | -4.12% [-4.94%, -2.38%] | -3.89% / -4.44% | — |
| Held | AOT | bound/seq | -10.45% [-10.63%, -9.21%] | -10.63% / -9.40% | faster |
| Held | AOT | matched/dynamic | -9.88% [-11.97%, -7.80%] | -10.47% / -9.08% | faster |
| Held | AOT | bound/matched | +5.90% [+3.74%, +8.06%] | +5.66% / +6.55% | slower |
| Held | AOT | bound/direct | +108.46% [+107.27%, +113.01%] | +108.97% / +107.90% | slower |
| Held | AOT | open/dynamic | +1.89% [+1.00%, +2.86%] | +2.36% / +1.25% | — |

## Scope and replay

All 486 controls, 36 traversals and 432 serial launches passed. The 6,912 measured batches include 56,623,104 requests. Each traversal verifies the observable work and result digest. The oracle counts 2,048 potential Rate evaluations when granted and none on denial. Only the extra untimed open probes count actual delegate invocations.

Apple M4 Pro, .NET 10.0.16, SDK 10.0.302, one logical processor and tiering disabled. Second CPU readings around the blocks ranged from 77.45% to 87.90% idle with median 85.80%. No filtering or retries. Intervals are exploratory without correction for multiple comparisons. Empty clocks and individual durations are quantized. No tail or customer workload inference.

Manifest SHA-256 541da3d4a303c91c2d218d8308175e6d6934c50812f2932e38ba674acc20ad5d. Bundle SHA-256 7b11d56dfcc5ff501236761dafe45dcf4b163d71fbd5d5263ed6b895c632290e. Replay retains all per-block estimates, ranges, order groups, first traversals, CPU and allocation contrasts.

~~~sh
dir=Benchmarks/ServiceClosed
python3 -B "$dir/slot16.py"
python3 -B "$dir/campaign.py" --replay "$dir/slot16.json.gz" --sha256 7b11d56dfcc5ff501236761dafe45dcf4b163d71fbd5d5263ed6b895c632290e
~~~
