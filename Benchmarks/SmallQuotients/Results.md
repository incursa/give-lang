# Slot 31 · Calendar and Alpha

**Recommend promoting the .38 quotient change on performance grounds, subject to independent semantic clearance.** Calendar took 11.46% less steady time per query. Alpha stayed near parity and showed no reliable improvement. Both retained their C# Native AOT passes. Both still missed the optimized C target.

[Decision protocol](Protocol.md) · [Build and admission](README.md) · [Full capture](slot31.json.gz)

## Paired results

Each repeat combines opposite orders. Values are .38 time divided by .37 time in the same block, then paired by median. Each family weights valid and mixed equally. Lower is better.

| Family and input | Repeat 1 | Repeat 2 | Repeat 3 | Repeat 4 | Median |
|---|---:|---:|---:|---:|---:|
| Calendar valid | 0.88021 | 0.83984 | 0.87734 | 0.88001 | 0.87868 |
| Calendar mixed | 0.89684 | 0.88844 | 0.89389 | 0.89053 | 0.89221 |
| **Calendar** | **0.88853** | **0.86414** | **0.88562** | **0.88527** | **0.88544** |
| Alpha valid | 0.99025 | 1.00747 | 0.95644 | 0.99032 | 0.99029 |
| Alpha mixed | 0.98899 | 0.99876 | 1.00691 | 1.00330 | 1.00103 |
| **Alpha** | **0.98962** | **1.00312** | **0.98168** | **0.99681** | **0.99321** |

Calendar cleared the 0.95 materiality threshold with both inputs faster in every repeat. Its family ratios were 0.88723 with .37 first and 0.88370 with .38 first. Alpha reversed direction on both inputs and at family level. Its mixed median was 0.10% slower. The worst case repeat across either family was 1.00747, below the 1.05 protection limit. No repeat showed a 10% slowdown.

## Concurrent reference gates

Each column shows the median of four paired ratios to the same fresh control.

| Family and input | .37 / C# AOT | .38 / C# AOT | .37 / C | .38 / C |
|---|---:|---:|---:|---:|
| Calendar valid | 0.81154 | 0.71313 | 1.40761 | 1.23166 |
| Calendar mixed | 0.80465 | 0.71888 | 1.44999 | 1.29537 |
| **Calendar** | **0.80830** | **0.71535** | **1.43441** | **1.26222** |
| Alpha valid | 0.64047 | 0.63332 | 1.50012 | 1.48650 |
| Alpha mixed | 0.70248 | 0.70342 | 1.41064 | 1.40767 |
| **Alpha** | **0.67147** | **0.66592** | **1.45832** | **1.44480** |

All four family repeats on each revision met the 1.10× C# limit and missed the 1.25× C limit. Calendar's .38 / C family repeats were 1.25549, 1.25042, 1.26895 and 1.27154. Even the closest exceeded 1.25 before rounding. The valid median alone would obscure the mixed gap. No case reached 2× C. This preserves [Slot 29's Calendar classification](../CalendarFollowup/Results.md). The [historical five-family results](../MatchedDelta/README.md) stand separately. Two retested families cannot update a portfolio vote.

## Variation and limits

All 128 processes and 16 host snapshots were retained. The largest nine-batch sample CV was 5.78%, the largest range relative to median was 15.78%, and the largest .38 / .37 repeat max/min was 1.053. No prespecified dispersion flag fired. One-minute host load ranged from 3.94 to 4.20.

Absolute times moved substantially between blocks. Calendar valid .37 ranged from 3.515 to 5.385 ns/query. C and C# also slowed by about 54% from block 0 to block 3. The cause is unknown. The paired conclusion holds across the variation. All 16 Calendar input-by-block comparisons favored .38, with ratios from 0.80070 to 0.90749. There is no observed reversal by order or evidence that the gain depends on a single slow block. Use the within-block comparisons only.

The 24 admission checks and every timed launch validated ordered answers. All 1,536 batches, including warm-ups, matched work and failure totals. Managed thread allocation was zero and C reported its −1 marker. The scope is one worker on Apple M4 Pro with .NET 10.0.16 Native AOT. C uses contiguous records and a different call boundary. The .37 arms reuse archived links with verified matching CIL. These results do not isolate instruction costs or cover startup, JIT, Wasm or tail latency.

## Binary-free verification

Run from the repository root with Python 3.10 or later. The report includes each process range, CV, order, host snapshots and all reference repeats. Independent arithmetic on the raw integer ticks reproduced all 120 repeat ratios and 30 medians.

```sh
H=Benchmarks/SmallQuotients
python3 -B "$H/review.py" "$H/slot31.json.gz" \
  7bc526aeedad986c362df88cc1d2ee7e53fd2609e24d4564da2717d7ff29e129 \
  e7e6f0691ad2640ef9b3bc9c85e5a213a8d7a2f95939c16111e14b2117ee64e3 \
  --sha256 10ea4bfe01fd9e08b534e36b0cc5b438e501d9c419f0b00a758df950c9cc3f52
```

The reviewed JSON output including its final newline has SHA-256 `bab3f140363cee8bf3b89f9b6b98b1797e03e3fa9741e4bd13fa7fb848fc24de`.
