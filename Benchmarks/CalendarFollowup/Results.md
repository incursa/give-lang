# Calendar minutes · Slot 29

**The candidate reduced steady time per query by 26.8% on mixed dates and 27.4% on valid dates.** On mixed input the b43f9c7 baseline took over twice as long as optimized C in all four repeats. The candidate took 1.46–1.49× as long. It cleared the 1.10× C# AOT family limit in all four repeats and missed the 1.25× C limit in all four. The remaining gap to C warrants a closer look at the caller and argument representation.

[Protocol](Protocol.md) · [Build and admission](Admission.md) · [Complete archive](slot29.json.gz) · [Per-process statistics and decisions](slot29-summary.json)

## Steady time

Each cell shows the median of eight fresh process medians in nanoseconds per query. The preloaded rows include all failures. The mixed workload has 1,920 successes and 128 rejected dates or minutes. The ratio analysis below pairs observations before aggregation, so dividing these display medians can give a different answer.

| Input | Give b43f9c7 | Give candidate | C# AOT | Clang C |
|---|---:|---:|---:|---:|
| Valid | 4.861 | 3.527 | 4.344 | 2.546 |
| Mixed | 4.730 | 3.460 | 4.296 | 2.352 |

Each repeat combines a forward block and its reverse. Each family result gives valid and mixed equal weight. Lower ratios are better. A ratio of 0.73 means 27% less elapsed time. All numbers use newly collected controls.

| Time ratio | Input | 1 | 2 | 3 | 4 | Median |
|---|---|---:|---:|---:|---:|---:|
| Candidate / baseline | Valid | 0.72471 | 0.72808 | 0.72693 | 0.72550 | 0.72621 |
| Candidate / baseline | Mixed | 0.73006 | 0.72674 | 0.73345 | 0.73547 | 0.73175 |
| Candidate / baseline | Family | 0.72739 | 0.72741 | 0.73019 | 0.73048 | 0.72880 |
| Baseline / C | Valid | 1.96121 | 1.92732 | 1.94027 | 1.90857 | 1.93380 |
| Baseline / C | Mixed | 2.03176 | 2.01069 | 2.02261 | 2.00788 | 2.01665 |
| Baseline / C | Family | 1.99649 | 1.96901 | 1.98144 | 1.95823 | 1.97523 |
| Candidate / C | Valid | 1.42102 | 1.40339 | 1.41048 | 1.38466 | 1.40693 |
| Candidate / C | Mixed | 1.48333 | 1.46124 | 1.48348 | 1.47673 | 1.48003 |
| Candidate / C | Family | 1.45218 | 1.43231 | 1.44698 | 1.43070 | 1.43965 |
| Baseline / C# AOT | Valid | 1.11337 | 1.11743 | 1.13389 | 1.12552 | 1.12148 |
| Baseline / C# AOT | Mixed | 1.10163 | 1.10366 | 1.10444 | 1.09914 | 1.10264 |
| Baseline / C# AOT | Family | 1.10750 | 1.11055 | 1.11916 | 1.11233 | 1.11144 |
| Candidate / C# AOT | Valid | 0.80687 | 0.81360 | 0.82427 | 0.81656 | 0.81508 |
| Candidate / C# AOT | Mixed | 0.80426 | 0.80206 | 0.81004 | 0.80839 | 0.80632 |
| Candidate / C# AOT | Family | 0.80556 | 0.80783 | 0.81715 | 0.81247 | 0.81015 |

## Variation and scope

All 64 processes completed. Two mixed processes crossed a prespecified variation screen. Both observations remain in every comparison that uses them. Block numbers below are zero-based as in the archive.

| Block | Arm | Min / median / max ns per query | Sample CV | Range / median |
|---|---|---:|---:|---:|
| 4 | Give baseline | 4.72536 / 4.72782 / 6.16227 | 10.75% | 30.39% |
| 7 | C | 2.32315 / 2.35033 / 3.04890 | 9.67% | 30.88% |

No repeat spread exceeded 10%. No candidate/baseline repeat reversed direction or showed a slowdown. The largest max/min ratio across repeats was 1.02758. The 16 recorded host snapshots show one-minute load averages between 3.47 and 3.52 on a 14-core Apple M4 Pro. Load averages cannot exclude shorter interruptions. Host UTC timestamps are preserved verbatim. The kernel uses monotonic elapsed ticks.

The comparison covers one numeric family on macOS arm64 with .NET 10.0.16 Native AOT and a single synchronous worker. C passes four values from contiguous records. Give and C# use managed arrays and an out parameter. The comparison includes these caller differences. The baseline is the archived b43f9c7 executable. The candidate uses the .36 tree plus compiler patch 0b3bba1f. The observed change spans those revisions and cannot isolate that patch alone. This study supplies no portfolio, startup, memory, tail-latency or cross-platform conclusion.

## Verification

The same plan and managed host IL were verified. All 12 prechecks passed on valid, mixed and adversarial data. Each process rechecked its labels and reported all three warm-up and nine retained batches. Every batch performed 2,097,152 queries and matched status totals, failures and payload sums. The managed allocation counter was zero and C used the unavailable marker. The raw archive contains the exact manifest, 64 process records, 16 host snapshots, reservation and completion receipts. Replay checks the archived bytes, schedule, inputs, counters, flags and ratios. The archive documents one local run and does not independently attest to machine state.

From the checkout root with Python 3.10+, use a fresh private OUT and the designated absent reservation path. This reads recorded evidence only.

```sh
set -eu
H=Benchmarks/CalendarFollowup
test ! -e "${GIVE_LAB_HOLD:?}" || exit 96
python3 -B "$H/replay.py" > "${OUT:?}/slot29-summary.json"
test ! -e "$GIVE_LAB_HOLD" || exit 96
cmp "$H/slot29-summary.json" "$OUT/slot29-summary.json"
```

| SHA-256 | Digest |
|---|---|
| Manifest | `012ad43105b324bc9c625d2130c6e77c448603e6410f0a41659da5da955020ff` |
| Capture | `ab934e7b71eaaf1637952f9b1bce171da4eea6731d77b45c66481baeb90d7b9f` |
| Summary | `53a2e6572037f6c0c6771dfd8dcb9984fd019bc1b905db3b765428b5df4e4314` |
