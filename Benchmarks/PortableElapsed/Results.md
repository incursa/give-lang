# Slot 26 · Portable elapsed results

**The elapsed study cannot establish a speedup or regression.** Fifteen of 16 comparisons failed the predeclared batch-variation screen. The only unflagged comparison, prepared record Fold at 512 visits, went from 370.333 to 344.562 µs per invocation. Its median paired change was −6.70%. Sorted positions 3 and 10 spanned −9.41% to +0.22%, including parity. No steady pair was more than 10% slower. That observation does not clear noisy cells for a regression verdict.

Prepared Growth.Newest had lower steady medians in both order strata. The paired changes were −38.96% at 17 visits and −38.09% at 512. Both comparisons were noisy. Their first invocations moved the other way (+5.64% and +2.12%). Do not convert the [separately verified allocation reductions](../PortableTransfer/Results.md) into elapsed-time claims.

[Protocol](Protocol.md) · [Raw archive](slot26.json.gz) · [Exact summary](slot26-summary.json)

## Steady time

Every row compares phase29 with stage27 on the same entry bytes and engine. The first two time columns are medians of 12 per-process median batch means in µs per invocation. Percentage columns summarize the 12 paired phase29/stage27 ratios. Negative means less elapsed time. Odd blocks ran stage27 first. Even blocks reversed the whole preceding order. A split means the strata moved in opposite directions. The rerun label withholds a verdict. No launches were dropped or repeated.

Growth.Newest tests newly eligible single-use state. Reuse.Run is a strict two-field Fold. Growth.Size remains eligible throughout and Shared.Newest remains ineligible. The checked engine shares column handling with prepared execution and keeps its own Fold path.

| Case / visits / engine | Stage27 µs | Phase29 µs | Change | 3rd | 10th | Min | Max | Odd | Even | Direction | Status |
|---|---|---|---|---|---|---|---|---|---|---|---|
| Growth.Newest/17/prepared | 30.591 | 18.982 | -38.96% | -40.95% | -36.00% | -42.52% | -33.77% | -39.43% | -37.36% | same | rerun |
| Growth.Newest/512/prepared | 745.729 | 457.562 | -38.09% | -40.33% | -35.19% | -46.65% | -33.07% | -40.23% | -35.64% | same | rerun |
| Reuse.Run/17/prepared | 12.682 | 11.547 | -9.29% | -12.38% | -3.55% | -13.57% | -2.55% | -11.60% | -5.97% | same | rerun |
| Reuse.Run/512/prepared | 370.333 | 344.562 | -6.70% | -9.41% | +0.22% | -12.73% | +1.60% | -7.17% | -4.26% | same | descriptive |
| Growth.Size/17/prepared | 9.898 | 10.078 | +0.17% | -1.88% | +5.22% | -6.54% | +9.01% | +0.17% | +0.24% | same | rerun |
| Growth.Size/512/prepared | 277.416 | 277.313 | -1.09% | -3.26% | +6.01% | -8.25% | +8.97% | +0.98% | -1.09% | split | rerun |
| Shared.Newest/17/prepared | 44.643 | 44.021 | -1.59% | -4.65% | +4.33% | -6.48% | +5.10% | +0.25% | -1.59% | split | rerun |
| Shared.Newest/512/prepared | 1097.438 | 1093.771 | -0.26% | -1.62% | +4.31% | -2.62% | +7.68% | +0.04% | -0.34% | split | rerun |
| Growth.Newest/17/checked | 38.825 | 36.714 | -5.33% | -7.27% | -1.77% | -18.37% | +0.95% | -6.28% | -3.20% | same | rerun |
| Growth.Newest/512/checked | 1086.313 | 689.417 | -36.34% | -36.92% | -35.50% | -37.65% | -35.10% | -36.34% | -36.29% | same | rerun |
| Reuse.Run/17/checked | 25.031 | 24.797 | -0.06% | -3.85% | +1.13% | -7.21% | +4.29% | -0.00% | -1.25% | same | rerun |
| Reuse.Run/512/checked | 512.605 | 520.896 | +0.91% | -1.25% | +2.88% | -10.79% | +9.60% | +0.45% | +2.44% | same | rerun |
| Growth.Size/17/checked | 18.112 | 17.880 | -2.19% | -4.76% | +1.98% | -12.07% | +2.71% | -0.22% | -2.76% | same | rerun |
| Growth.Size/512/checked | 339.292 | 341.834 | +1.14% | -0.47% | +1.41% | -3.05% | +2.01% | +1.14% | +0.82% | same | rerun |
| Shared.Newest/17/checked | 52.023 | 51.378 | -0.53% | -2.48% | +1.12% | -4.86% | +2.78% | +0.31% | -2.00% | split | rerun |
| Shared.Newest/512/checked | 1467.271 | 1475.771 | +0.79% | -0.88% | +1.35% | -2.58% | +3.04% | -0.01% | +0.86% | split | rerun |

## First invocation

Each launch used a fresh process. The first invocation includes lazy execution setup and can include JIT work. It excludes process start, package loading, linking and runner construction. First-call comparisons are diagnostic, separate from the steady screen. Times are medians in milliseconds and percentages use matched block pairs.

| Case / visits / engine | Stage27 ms | Phase29 ms | Change | Min | Max | Odd | Even |
|---|---|---|---|---|---|---|---|
| Growth.Newest/17/prepared | 25.86 | 27.09 | +5.64% | +1.99% | +9.98% | +5.81% | +5.64% |
| Growth.Newest/512/prepared | 27.16 | 27.33 | +2.12% | -3.46% | +6.60% | +2.58% | +1.40% |
| Reuse.Run/17/prepared | 30.14 | 30.00 | -0.57% | -3.63% | +4.07% | -1.02% | +0.39% |
| Reuse.Run/512/prepared | 30.52 | 30.26 | -0.12% | -4.10% | +4.25% | -0.40% | +0.02% |
| Growth.Size/17/prepared | 23.58 | 23.61 | -0.66% | -2.69% | +2.37% | -0.15% | -1.13% |
| Growth.Size/512/prepared | 23.92 | 23.64 | -0.75% | -2.02% | +3.98% | -0.75% | -0.73% |
| Shared.Newest/17/prepared | 26.06 | 25.90 | -0.01% | -4.74% | +4.58% | -0.01% | -0.40% |
| Shared.Newest/512/prepared | 27.22 | 27.41 | +0.67% | -2.69% | +7.29% | +1.38% | -0.22% |
| Growth.Newest/17/checked | 22.76 | 23.45 | +4.15% | -0.48% | +15.08% | +4.59% | +3.95% |
| Growth.Newest/512/checked | 24.27 | 24.55 | +0.52% | -0.86% | +6.31% | +0.99% | +0.17% |
| Reuse.Run/17/checked | 14.31 | 14.57 | +0.59% | -1.08% | +8.87% | +0.37% | +1.03% |
| Reuse.Run/512/checked | 15.08 | 14.88 | +0.04% | -2.51% | +5.10% | -0.22% | +0.37% |
| Growth.Size/17/checked | 20.30 | 20.42 | -0.16% | -6.15% | +4.20% | -0.16% | +0.40% |
| Growth.Size/512/checked | 20.78 | 20.76 | -0.29% | -4.27% | +8.03% | +0.05% | -0.52% |
| Shared.Newest/17/checked | 22.79 | 22.55 | -0.34% | -5.96% | +2.61% | -0.40% | -0.34% |
| Shared.Newest/512/checked | 24.57 | 24.43 | -0.10% | -7.89% | +8.21% | +0.50% | -0.60% |

## Why the screen rejected 15 comparisons

Of 384 processes, 227 had a sample CV above 10% or a range above 25% of the median across their nine steady batches. The twelve process medians on each side and their paired ratios passed those spread checks. The protocol also screens within each process, so the affected comparisons remain excluded. No other rejection reason was triggered.

The slowest batch often recurred at the same position. In 16 of 32 revision/case combinations the maximum was at one position for all twelve launches. For example, in checked Growth.Newest(17) the maximum occurred at steady batch 4 on stage27 and 5 on phase29. Prepared Shared.Newest(17) peaked at batch 9 on both sides. The samples do not identify the cause. Keep the original windows intact. A future diagnostic would need to distinguish runtime initialization and garbage collection from host activity before attributing the peaks.

The block columns list every affected process by block. Peak is the one-based steady batch position when identical across all twelve processes.

| Case / visits / engine | Stage27 noisy blocks | Peak | Phase29 noisy blocks | Peak |
|---|---|---|---|---|
| Growth.Newest/17/prepared | 2, 4 | varies | 3, 4, 9, 10 | varies |
| Growth.Newest/512/prepared | all | 1 | 2, 4, 5, 6, 7, 11, 12 | varies |
| Reuse.Run/17/prepared | 1, 2, 11 | varies | 5 | varies |
| Reuse.Run/512/prepared | none | varies | none | varies |
| Growth.Size/17/prepared | 2 | varies | 6, 7, 11 | varies |
| Growth.Size/512/prepared | 1, 2, 8, 9 | varies | 1, 2, 10 | varies |
| Shared.Newest/17/prepared | all | 9 | all | 9 |
| Shared.Newest/512/prepared | all | 2 | all | 2 |
| Growth.Newest/17/checked | all | 4 | all | 5 |
| Growth.Newest/512/checked | none | varies | all | 1 |
| Reuse.Run/17/checked | all | 6 | all | 6 |
| Reuse.Run/512/checked | all | 1 | all | 1 |
| Growth.Size/17/checked | 6, 8 | varies | 6, 7, 8, 12 | varies |
| Growth.Size/512/checked | all | 1 | all | 1 |
| Shared.Newest/17/checked | all | 2 | all | 2 |
| Shared.Newest/512/checked | 6 | varies | none | varies |

## Coverage and replay

Apple M4 Pro, macOS 27.2.1, SDK 10.0.302, .NET 10.0.16 arm64 JIT. One advertised processor, tiering disabled. All 384 serial processes passed. The archive includes 384 first calls, 1,152 warm-up batches, 3,456 steady batches and 512 clock differences per launch. Each batch used eight invocations at 17 visits or one at 512. Frequency was 1 GHz and the smallest positive sampled clock difference was 41 ns in every process. No clock-limited comparison was detected.

The host recorded UTC labels from 2026-12-19T06:58:31.882888+00:00 through 2026-12-19T07:01:04.109746+00:00. Elapsed values use monotonic counters only. Across 24 block boundaries the second aggregate CPU observations ranged from 66.77% to 92.79% idle. These snapshots cannot establish core isolation or rule out interference.

The archive preserves the host snapshots, work checks, all process outputs, order, source and deployment hashes, and clock diagnostics. The machine summary retains per-launch raw batch means and flags. The report rechecks work, counts, units, balance, ratios and variation from raw counters after verifying the official replay.

- Manifest SHA256 `99a2d7dff917c17f714ae26d0eff478d7ca7674a0f25c31f37da9fbcf29037be`
- Archive SHA256 `852ab9faa68d76e6f144cf355a4aa90ef135ded5c7645650a40c89993bebd925`
- Summary SHA256 `c7b3635863d920d60ff9585867ad70b653876b4254675b735387197086eca7e8`

Use the pinned PortableTransfer and PortableElapsed sources with the approved external GIVE_LAB_HOLD set and absent. From the repository root, set OUT to a fresh private directory. Replay uses only Python and the local archives.

```sh
set -eu
J=Benchmarks/PortableElapsed
test ! -e "${GIVE_LAB_HOLD:?}" || exit 77
python3 -B "$J/series.py" replay --archive "$J/slot26.json.gz" --pin 99a2d7dff917c17f714ae26d0eff478d7ca7674a0f25c31f37da9fbcf29037be --sha256 852ab9faa68d76e6f144cf355a4aa90ef135ded5c7645650a40c89993bebd925 > "$OUT/summary.json"
cmp "$OUT/summary.json" "$J/slot26-summary.json"
test ! -e "$GIVE_LAB_HOLD" || exit 77
python3 -B "$J/report.py" > "$OUT/Results.md"
cmp "$OUT/Results.md" "$J/Results.md"
```
