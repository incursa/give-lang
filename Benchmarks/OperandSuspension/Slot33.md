# Balance with one or two suspended providers

**Each suspended request allocated about 56 fewer managed bytes.** All 48 Give pairs agree on the direction and size within 0.001 byte. Elapsed time remains unresolved. In all four cases the third through tenth sorted time ratios include parity. The largest median increase for Give was 0.83%.

[Protocol](Protocol.md) · [Managed builds](Managed.md) · [Cold archive](cold33.json.gz) · [Measurements](archive33.json.gz) · [Replay](report33.py)

The candidate keeps both operand admissions on the stack. When the join has to wait, the continuation retains the two tasks, the awaiter and its builder. Callers still observe the same admission order, cancellation checks, context restoration and draining of both providers in the tested cases.

Each time below is the median of 12 launch estimates in ns/request. Changes use paired observations within blocks. Asset means that only Asset suspended. Both means that Asset and Offset suspended and the driver released Asset first.

| Held · engine | Base | Candidate | Time | Δ B | Base / matched | Candidate / matched |
|---|---|---|---|---|---|---|
| Asset · JIT | 988.89 | 989.40 | +0.02% | -56.0000 | 1.4347× | 1.4301× |
| Asset · AOT | 744.17 | 748.87 | +0.83% | -55.9994 | 2.1272× | 2.1136× |
| Both · JIT | 1407.80 | 1418.48 | +0.50% | -56.0000 | 1.5279× | 1.5279× |
| Both · AOT | 928.31 | 923.23 | -0.11% | -55.9994 | 2.0332× | 1.9615× |

## Paired changes and possible interference

Base is `base38b`. The candidate is `balance39c`. The screen requires a median change of at least 5% and sorted positions 3–10 wholly on one side of parity. Position 10 at or above +5% also flags a possible slowdown. No comparison between builds met either condition. The positions describe these 12 blocks.

Both-held AOT Give changed direction with order. The odd median increased 0.76% and the even median fell 1.64%. Three JIT control comparisons also changed direction. The largest C# control drift was +3.35% for matched AOT with both providers held. The table retains this drift in full. The signs count lower, equal and higher times in that order.

| Held · engine | Caller | Time | 3rd | 10th | Min | Max | Odd | Even | Signs | CPU | Δ B | Flags |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Asset · JIT | give | +0.02% | -0.32% | +0.32% | -1.60% | +2.56% | +0.02% | +0.02% | 6/0/6 | +0.06% | -56.0000 | spans parity |
| Asset · JIT | matched | +0.24% | -0.53% | +0.57% | -3.27% | +1.48% | +0.25% | -0.05% | 5/0/7 | -0.03% | +0.0000 | spans parity, order split |
| Asset · JIT | direct | -0.15% | -0.40% | +0.71% | -2.20% | +11.73% | -0.38% | -0.03% | 7/0/5 | +0.03% | +0.0000 | spans parity |
| Asset · AOT | give | +0.83% | -0.81% | +1.57% | -3.34% | +5.67% | +0.75% | +0.83% | 4/0/8 | +0.58% | -55.9994 | spans parity |
| Asset · AOT | matched | +1.25% | -0.49% | +3.82% | -2.41% | +7.01% | +0.24% | +2.55% | 3/0/9 | +1.21% | +0.0006 | spans parity |
| Asset · AOT | direct | +1.40% | +0.12% | +4.73% | -1.92% | +8.07% | +1.20% | +3.00% | 2/0/10 | +1.74% | +0.0006 | — |
| Both · JIT | give | +0.50% | -0.06% | +1.78% | -2.05% | +3.46% | +0.64% | +0.37% | 3/0/9 | +0.81% | -56.0000 | spans parity |
| Both · JIT | matched | +0.19% | -0.77% | +0.77% | -1.51% | +1.48% | -0.12% | +0.42% | 5/0/7 | +0.04% | +0.0000 | spans parity, order split |
| Both · JIT | direct | -0.11% | -0.81% | +1.07% | -1.76% | +1.73% | +0.17% | -0.28% | 7/0/5 | +0.12% | +0.0000 | spans parity, order split |
| Both · AOT | give | -0.11% | -2.98% | +1.46% | -5.12% | +4.91% | +0.76% | -1.64% | 6/0/6 | +0.54% | -55.9994 | spans parity, order split |
| Both · AOT | matched | +3.35% | +0.15% | +4.51% | -2.42% | +7.21% | +3.71% | +2.73% | 2/0/10 | +3.22% | +0.0006 | — |
| Both · AOT | direct | +1.33% | +0.15% | +2.93% | -0.60% | +6.16% | +2.78% | +0.26% | 1/0/11 | +1.59% | +0.0006 | — |

## Absolute levels and comparisons within each build

The matched C# caller implements the same admission, cancellation, fault, context and drain policies. Direct C# has weaker exceptional and context behavior. The remaining managed allocation gap to the matched caller is about 216 bytes with one suspended provider and 352 with two. Time ratios use the median of 12 paired Give/control ratios.

Elapsed and CPU are ns/request. CPU includes user and system time. Each launch measured 131,072 requests. Throughput uses their total elapsed time. A launch time estimate uses the median of 16 batch means. Each batch contains 8,192 requests.

| Held · engine | Build | Caller | Elapsed | CPU | Requests/s | Bytes | Give / control |
|---|---|---|---|---|---|---|---|
| Asset · JIT | base38b | give | 988.89 | 993.72 | 1,006,159 | 1304.0034 | — |
| Asset · JIT | base38b | matched | 687.76 | 691.31 | 1,446,880 | 1032.0034 | 1.4347× |
| Asset · JIT | base38b | direct | 205.82 | 215.13 | 4,681,429 | 312.0076 | 4.7996× |
| Asset · JIT | balance39c | give | 989.40 | 994.39 | 1,005,802 | 1248.0034 | — |
| Asset · JIT | balance39c | matched | 690.02 | 693.13 | 1,443,073 | 1032.0034 | 1.4301× |
| Asset · JIT | balance39c | direct | 205.86 | 215.53 | 4,674,211 | 312.0076 | 4.7849× |
| Asset · AOT | base38b | give | 744.17 | 748.67 | 1,335,742 | 1304.0983 | — |
| Asset · AOT | base38b | matched | 348.67 | 355.21 | 2,815,806 | 1032.0983 | 2.1272× |
| Asset · AOT | base38b | direct | 102.40 | 109.24 | 9,170,689 | 312.1048 | 7.2433× |
| Asset · AOT | balance39c | give | 748.87 | 751.10 | 1,330,831 | 1248.0989 | — |
| Asset · AOT | balance39c | matched | 354.61 | 357.93 | 2,794,671 | 1032.0989 | 2.1136× |
| Asset · AOT | balance39c | direct | 104.97 | 112.17 | 8,925,470 | 312.1054 | 7.1143× |
| Both · JIT | base38b | give | 1407.80 | 1412.42 | 708,009 | 1680.0008 | — |
| Both · JIT | base38b | matched | 923.83 | 928.21 | 1,077,487 | 1272.0034 | 1.5279× |
| Both · JIT | base38b | direct | 242.71 | 250.93 | 4,008,660 | 408.0076 | 5.7912× |
| Both · JIT | balance39c | give | 1418.48 | 1423.85 | 702,212 | 1624.0008 | — |
| Both · JIT | balance39c | matched | 924.58 | 928.32 | 1,077,356 | 1272.0034 | 1.5279× |
| Both · JIT | balance39c | direct | 242.48 | 250.54 | 4,014,592 | 408.0076 | 5.8546× |
| Both · AOT | base38b | give | 928.31 | 927.96 | 1,077,268 | 1680.0931 | — |
| Both · AOT | base38b | matched | 454.55 | 458.36 | 2,182,256 | 1272.0983 | 2.0332× |
| Both · AOT | base38b | direct | 127.02 | 132.81 | 7,537,305 | 408.1048 | 7.2642× |
| Both · AOT | balance39c | give | 923.23 | 925.75 | 1,080,241 | 1624.0938 | — |
| Both · AOT | balance39c | matched | 467.40 | 471.52 | 2,116,183 | 1272.0989 | 1.9615× |
| Both · AOT | balance39c | direct | 129.13 | 135.42 | 7,392,944 | 408.1054 | 7.1121× |

## Candidate time divided by base time

| Held · engine | Caller | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Asset · JIT | give | 0.98400 | 0.99961 | 0.99512 | 1.00088 | 1.00322 | 0.99712 | 0.99822 | 1.02565 | 1.00922 | 1.00294 | 1.00209 | 0.99683 |
| Asset · JIT | matched | 1.00047 | 0.98934 | 1.00672 | 0.96729 | 0.99901 | 0.99468 | 0.99884 | 1.00453 | 1.00449 | 1.00435 | 1.01484 | 1.00572 |
| Asset · JIT | direct | 0.99601 | 1.00088 | 1.00714 | 0.99837 | 1.03353 | 0.99853 | 0.99009 | 1.11730 | 0.99639 | 0.97802 | 0.99611 | 1.00481 |
| Asset · AOT | give | 0.97287 | 1.05671 | 1.05595 | 1.01204 | 1.01146 | 1.00764 | 0.99190 | 1.00900 | 1.01573 | 0.99837 | 1.00360 | 0.96664 |
| Asset · AOT | matched | 1.05029 | 1.07010 | 1.03615 | 1.02933 | 0.97722 | 1.02172 | 0.99509 | 1.03824 | 1.00323 | 0.97587 | 1.00154 | 1.00266 |
| Asset · AOT | direct | 1.01521 | 1.06656 | 1.03259 | 1.01269 | 1.03786 | 0.99804 | 1.00836 | 1.00123 | 0.98075 | 1.08067 | 1.00873 | 1.04729 |
| Both · JIT | give | 1.00875 | 0.99828 | 0.97947 | 0.99937 | 1.01779 | 1.00148 | 1.03460 | 1.00594 | 1.00410 | 1.02057 | 1.00146 | 1.00721 |
| Both · JIT | matched | 0.99712 | 1.00990 | 1.01479 | 1.00361 | 1.00040 | 1.00768 | 1.00333 | 0.99185 | 0.99230 | 0.98493 | 0.99589 | 1.00476 |
| Both · JIT | direct | 0.99185 | 0.99581 | 1.01733 | 0.99337 | 1.00419 | 1.01146 | 0.98240 | 0.99166 | 1.01071 | 1.00018 | 0.99912 | 0.99863 |
| Both · AOT | give | 1.02432 | 1.00335 | 1.00066 | 0.96638 | 0.98573 | 1.00922 | 1.04907 | 0.97017 | 1.01464 | 0.99708 | 0.98213 | 0.94879 |
| Both · AOT | matched | 1.00152 | 1.01919 | 0.97585 | 1.04508 | 1.04320 | 1.04532 | 1.03337 | 1.03369 | 1.07207 | 0.98847 | 1.04093 | 1.02094 |
| Both · AOT | direct | 1.02961 | 1.01018 | 1.06159 | 1.00928 | 1.02102 | 1.00371 | 1.01636 | 1.00149 | 1.02634 | 1.00137 | 1.02930 | 0.99403 |

## Candidate bytes minus base bytes per request

| Held · engine | Caller | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Asset · JIT | give | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 |
| Asset · JIT | matched | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 |
| Asset · JIT | direct | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 |
| Asset · AOT | give | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 |
| Asset · AOT | matched | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 |
| Asset · AOT | direct | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 |
| Both · JIT | give | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 | -56.0000 |
| Both · JIT | matched | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 |
| Both · JIT | direct | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 | +0.0000 |
| Both · AOT | give | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 | -55.9994 |
| Both · AOT | matched | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 |
| Both · AOT | direct | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 | +0.0006 |

## First pass and timer resolution

The first pass covers 2,048 requests and excludes process startup. The individual timer for pending work starts after the service returns its task and includes release and completion. Every launch had a zero median empty clock reading. Treat both individual clocks as resolution-limited diagnostics. Only the aggregate batches support comparisons.

| Held · engine | Build | First pass | Individual elapsed | Pending | Empty |
|---|---|---|---|---|---|
| Asset · JIT | base38b | 7283.17 | 958.00 | 459.00 | 0.00 |
| Asset · JIT | balance39c | 7486.69 | 958.50 | 458.00 | 0.00 |
| Asset · AOT | base38b | 852.84 | 709.00 | 500.00 | 0.00 |
| Asset · AOT | balance39c | 850.63 | 709.00 | 500.00 | 0.00 |
| Both · JIT | base38b | 7791.98 | 1375.00 | 708.00 | 0.00 |
| Both · JIT | balance39c | 7965.09 | 1375.00 | 708.00 | 0.00 |
| Both · AOT | base38b | 1062.99 | 875.00 | 625.00 | 0.00 |
| Both · AOT | balance39c | 1065.05 | 875.00 | 625.00 | 0.00 |

## Reproduce the result offline

The 288 observations ran on one Apple silicon host with .NET 10.0.16 and one visible processor. Each even block reversed the order in its preceding block. The first observation was at 2026-12-19T14:06:35.746089+00:00 and the last at 2026-12-19T14:08:26.901984+00:00. Sampled CPU idle ranged from 75.24% to 89.24%, with one-minute load from 2.74 to 3.75. Concurrent system activity remains a possible influence.

The stored approval covers the pinned runtime pair and 148 cold launches. A separate free-running stress test observed both orders of caller cancellation outside the five restoration scopes in both builds. The deterministic controls force both orders. This finite evidence leaves other interleavings open.

Run from the repository root with Python 3.10 or later. Set `GIVE_LAB_HOLD` to the reservation path in an existing directory. These commands validate the archives and rebuild the tables without launching any workload.

```sh
python3 -B Benchmarks/OperandSuspension/report33.py --json > summary33.json
python3 -B Benchmarks/OperandSuspension/report33.py > report33.md
cmp report33.md Benchmarks/OperandSuspension/Slot33.md
python3 -B Benchmarks/OperandSuspension/test_replay33.py
```

The JSON preserves every launch estimate, the paired ratios within and between builds, byte differences, clock flags, sign counts, ranges and odd/even results.

| Evidence | SHA-256 |
|---|---|
| Manifest | `3d386d5ac885b27ea60d02b0ba0ada6edec9a40358f9cc16cddcda821493c697` |
| Formal receipt | `c58f3b1c6dc8353b237a31ab228d77b85ebe901d92e1f8f8fea9eb516883ba1b` |
| Reservation | `f6bc2889bf14ac2ecbb10998f493570f4681de30fd6ba6ee11835adfedf20590` |
| Cold archive | `4bb9c2383c24ba9b513bc48e316e543301ce06600cd65d98d7b9ded379ea6441` |
| Measurement archive | `674f238145f73cd7622fd31ffab73bfa601cdc23d0c085421c6c8c217061548e` |
| Replay JSON | `b2a451c8297caad249e8476d671c92ade206b9f4ca981968e61ef8574bff0235` |
