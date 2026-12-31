# Slot 24 · Balance under fixed offered load

[Protocol](../Protocol.md) · [Raw archive](load.jsonl.gz) · [Independent oracle](../oracle.py)

**The median scheduled-arrival p95 fell within 1.20× isolated C# in all four comparisons.** The four exploratory intervals also stayed below 1.20. Four of the 48 individual block ratios exceeded that threshold. The same call mix and fault rate were enforced for every process.

**Queueing and tail variability limit that result.** Every Give process triggered at least one overload warning. So did 44 of 48 matched and 41 of 48 direct processes. With held providers on JIT, seven Give processes had a total of 28 replies after the window. Matched had none. All requests drained. Completed JIT p99 was 1.364× matched and held AOT p99 was 1.497× matched. Held JIT p99 ranged from 0.488× to 4.379×, changing direction by block parity. The result describes this one burst schedule. It offers no production latency guarantee.

**Resource use remained higher.** Held requests consumed about 36% more process CPU than matched on JIT and 23% more on AOT. They allocated about 41% and 40% more managed bytes respectively. Investigate the pending call and settlement path separately from the scheduling delays.

## Paired arrival-to-consumption latency

Each process scheduled 1,024 bursts of 16 requests, one burst per millisecond, with eight in-flight slots. Measure from the original scheduled arrival through actual consumption, including queue wait, late dispatch, continuation scheduling and error handling. Held Asset is released at least 200 µs after issue, with Offset completed and the service pending. This common delay and the local dispatcher's wakeup precision can dominate the tail.

Each entry is a median of 12 same-block Give/reference ratios. Brackets show positions 3 and 10. The paired median may differ from the ratio of the two absolute medians. Only matched C# is the declared 1.20 comparator. Direct omits isolation and some failure semantics. No 1.20 decision applies to p99 or direct.

| Case | Reference | p95 ratio | Range | Pairs >1.20 | p99 ratio | p99 range |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Completed JIT | matched | 1.112 [1.069, 1.153] | 1.030–1.205 | 1/12 | 1.364 [1.232, 1.768] | 1.195–4.270 |
| Completed JIT | direct | 1.195 [1.121, 1.224] | 1.113–1.258 | 6/12 | 1.586 [1.300, 1.735] | 0.869–2.007 |
| Completed AOT | matched | 0.980 [0.963, 1.044] | 0.949–1.088 | 0/12 | 0.985 [0.940, 1.137] | 0.561–1.222 |
| Completed AOT | direct | 1.015 [0.996, 1.049] | 0.960–1.100 | 0/12 | 1.038 [0.966, 1.150] | 0.743–1.218 |
| Held JIT | matched | 1.041 [0.979, 1.169] | 0.555–1.431 | 2/12 | 0.901 [0.690, 1.570] | 0.488–4.379 |
| Held JIT | direct | 1.245 [1.193, 1.310] | 1.066–1.433 | 8/12 | 4.240 [3.129, 5.047] | 0.767–7.200 |
| Held AOT | matched | 1.045 [0.947, 1.087] | 0.537–1.375 | 1/12 | 1.497 [1.019, 1.719] | 0.755–2.045 |
| Held AOT | direct | 1.074 [1.069, 1.147] | 1.057–1.406 | 2/12 | 5.193 [3.393, 5.624] | 2.591–5.736 |

## Absolute latency in µs

Medians of the 12 per-process nearest-rank quantiles, including all designated failures. Service starts at admission and includes any hold. Queue ends at admission. Quantiles of those components do not add. Release lateness starts at the provider's eligibility deadline.

| Case | Arm | Arrival p50 | p95 | p99 | Queue p95 | Service p95 | Service p99 | Success p95 | Error p95 | Release late p95 |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Completed JIT | direct | 341.31 | 459.33 | 549.58 | 457.29 | 0.58 | 10.60 | 457.79 | 529.54 | — |
| Completed JIT | matched | 342.19 | 488.94 | 591.10 | 483.88 | 2.33 | 17.12 | 485.17 | 616.23 | — |
| Completed JIT | give | 341.81 | 543.04 | 827.02 | 516.21 | 2.38 | 16.94 | 520.73 | 759.08 | — |
| Completed AOT | direct | 342.08 | 435.58 | 504.67 | 434.06 | 0.58 | 10.02 | 434.29 | 467.00 | — |
| Completed AOT | matched | 343.31 | 442.23 | 514.56 | 440.54 | 2.04 | 16.25 | 441.77 | 465.23 | — |
| Completed AOT | give | 343.73 | 445.83 | 523.15 | 444.08 | 2.15 | 17.40 | 445.31 | 492.12 | — |
| Held JIT | direct | 637.58 | 801.27 | 896.56 | 480.00 | 321.65 | 410.85 | 798.60 | 891.06 | 118.85 |
| Held JIT | matched | 665.96 | 893.02 | 3919.40 | 536.85 | 326.77 | 490.96 | 887.23 | 1013.77 | 116.73 |
| Held JIT | give | 672.44 | 1004.44 | 3735.67 | 603.44 | 321.29 | 598.46 | 989.58 | 1130.40 | 113.06 |
| Held AOT | direct | 647.58 | 782.75 | 928.77 | 470.44 | 319.31 | 344.12 | 782.44 | 808.12 | 118.13 |
| Held AOT | matched | 689.81 | 802.33 | 3303.29 | 487.33 | 321.35 | 355.75 | 801.81 | 835.96 | 118.38 |
| Held AOT | give | 708.56 | 844.52 | 4808.06 | 524.54 | 323.67 | 382.92 | 843.81 | 881.35 | 118.33 |

## Throughput, CPU and allocation

Offered rate 16,000 requests/s. Throughput uses all completions over the longer of the arrival window and actual drain. Success rate excludes the 128 scheduled failures per process. Values are process medians unless marked minimum. Process user and kernel time include the dispatcher. Managed bytes include work during settlement and exclude preallocated telemetry and result serialization. Peak memory was outside this study.

| Case | Arm | Within window/s | Achieved/s | Min achieved/s | Success/s | CPU µs/request | Managed B/request |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Completed JIT | direct | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 1.950 | 86.438 |
| Completed JIT | matched | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 2.709 | 486.625 |
| Completed JIT | give | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 3.711 | 530.312 |
| Completed AOT | direct | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 1.391 | 83.177 |
| Completed AOT | matched | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 2.012 | 466.927 |
| Completed AOT | give | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 2.266 | 495.615 |
| Held JIT | direct | 16000.000 | 16000.000 | 15996.034 | 15875.000 | 3.220 | 325.312 |
| Held JIT | matched | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 5.523 | 1084.938 |
| Held JIT | give | 15996.094 | 15998.893 | 15997.075 | 15873.902 | 7.480 | 1526.938 |
| Held AOT | direct | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 2.527 | 322.052 |
| Held AOT | matched | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 4.435 | 1065.229 |
| Held AOT | give | 16000.000 | 16000.000 | 16000.000 | 15875.000 | 5.530 | 1492.270 |

## Overload diagnostics

All 2,359,296 requests made exactly two provider attempts in order and produced the expected reply or original designated exception. A total of 18,432 faults gives the same 0.78125% rate in every arm. Across the entire study, 29,110 admissions and 1,015 releases were at least 1 ms late. There were 36 replies beyond the 1.024 s arrival window, including eight direct JIT replies. Every late reply was drained.

A warning is any late admission, late release or window miss. Counts below sum over 12 processes. Peaks and longest drain use maxima. Queued includes an arriving burst before its first admission. Execution time in the host, timer precision and contention all affect these warnings.

| Case | Arm | Warning blocks | Late admissions | Late releases | Window misses | Blocks with misses | Peak queued | Peak active | Longest drain µs |
| --- | --- | --- | ---: | ---: | ---: | --- | ---: | ---: | ---: |
| Completed JIT | direct | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 1122 | 0 | 0 | — | 103 | 1 | 0.00 |
| Completed JIT | matched | 1, 2, 3, 5, 7, 8, 9, 12 | 242 | 0 | 0 | — | 76 | 1 | 0.00 |
| Completed JIT | give | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 1570 | 0 | 0 | — | 134 | 1 | 0.00 |
| Completed AOT | direct | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 830 | 0 | 0 | — | 87 | 1 | 0.00 |
| Completed AOT | matched | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 849 | 0 | 0 | — | 98 | 1 | 0.00 |
| Completed AOT | give | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 660 | 0 | 0 | — | 67 | 1 | 0.00 |
| Held JIT | direct | 1, 3, 4, 7, 10 | 558 | 32 | 8 | 3 | 120 | 8 | 253.92 |
| Held JIT | matched | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 5711 | 202 | 0 | — | 138 | 8 | 0.00 |
| Held JIT | give | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 5253 | 222 | 28 | 2, 3, 4, 6, 7, 8, 10 | 152 | 8 | 187.21 |
| Held AOT | direct | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 1017 | 88 | 0 | — | 58 | 8 | 0.00 |
| Held AOT | matched | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 4878 | 276 | 0 | — | 141 | 8 | 0.00 |
| Held AOT | give | 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 | 6420 | 195 | 0 | — | 127 | 8 | 0.00 |

## Order and secondary contrasts

The p95 comparison with matched stayed below 1.20 for both arm-order groups in every cell. Below, each ratio is Give divided by the stated reference. First and last mean Give ran earlier or later than its reference. Inspect order changes and ranges before drawing conclusions. Throughput shown to six decimal places because the arrival cap limits it.

| Case | Ref | Metric | Ratio [interval] | Range | Odd / even | First / last |
| --- | --- | --- | ---: | ---: | ---: | ---: |
| Completed JIT | matched | arrival_us.p95 | 1.112 [1.069, 1.153] | 1.030–1.205 | 1.127 / 1.089 | 1.127 / 1.091 |
| Completed JIT | matched | arrival_us.p99 | 1.364 [1.232, 1.768] | 1.195–4.270 | 1.590 / 1.309 | 1.469 / 1.327 |
| Completed JIT | matched | service_us.p95 | 1.000 [0.964, 1.056] | 0.906–1.164 | 1.033 / 0.991 | 0.992 / 1.017 |
| Completed JIT | matched | queue_us.p95 | 1.069 [1.034, 1.119] | 1.012–1.182 | 1.080 / 1.051 | 1.091 / 1.054 |
| Completed JIT | matched | cpu_us | 1.372 [1.255, 1.450] | 1.128–1.457 | 1.372 / 1.380 | 1.372 / 1.334 |
| Completed JIT | matched | allocated | 1.090 [1.090, 1.090] | 1.090–1.090 | 1.090 / 1.090 | 1.090 / 1.090 |
| Completed JIT | matched | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed JIT | matched | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed JIT | direct | arrival_us.p95 | 1.195 [1.121, 1.224] | 1.113–1.258 | 1.212 / 1.169 | 1.182 / 1.203 |
| Completed JIT | direct | arrival_us.p99 | 1.586 [1.300, 1.735] | 0.869–2.007 | 1.639 / 1.401 | 1.443 / 1.639 |
| Completed JIT | direct | service_us.p95 | 3.936 [3.534, 4.227] | 3.180–4.575 | 3.936 / 3.928 | 3.936 / 3.902 |
| Completed JIT | direct | queue_us.p95 | 1.155 [1.086, 1.177] | 1.077–1.198 | 1.164 / 1.124 | 1.143 / 1.156 |
| Completed JIT | direct | cpu_us | 1.946 [1.888, 1.992] | 1.562–2.033 | 1.935 / 1.953 | 1.926 / 1.976 |
| Completed JIT | direct | allocated | 6.135 [6.135, 6.135] | 6.135–6.135 | 6.135 / 6.135 | 6.135 / 6.135 |
| Completed JIT | direct | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed JIT | direct | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed AOT | matched | arrival_us.p95 | 0.980 [0.963, 1.044] | 0.949–1.088 | 0.992 / 0.980 | 0.973 / 1.000 |
| Completed AOT | matched | arrival_us.p99 | 0.985 [0.940, 1.137] | 0.561–1.222 | 1.046 / 0.982 | 0.985 / 1.044 |
| Completed AOT | matched | service_us.p95 | 1.042 [0.981, 1.082] | 0.928–1.167 | 1.052 / 1.030 | 1.062 / 1.019 |
| Completed AOT | matched | queue_us.p95 | 0.980 [0.961, 1.041] | 0.949–1.086 | 0.991 / 0.980 | 0.970 / 1.001 |
| Completed AOT | matched | cpu_us | 1.114 [1.077, 1.135] | 1.042–1.257 | 1.133 / 1.095 | 1.114 / 1.116 |
| Completed AOT | matched | allocated | 1.061 [1.061, 1.061] | 1.061–1.061 | 1.061 / 1.061 | 1.061 / 1.061 |
| Completed AOT | matched | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed AOT | matched | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed AOT | direct | arrival_us.p95 | 1.015 [0.996, 1.049] | 0.960–1.100 | 1.011 / 1.017 | 1.009 / 1.015 |
| Completed AOT | direct | arrival_us.p99 | 1.038 [0.966, 1.150] | 0.743–1.218 | 1.095 / 1.006 | 1.062 / 1.038 |
| Completed AOT | direct | service_us.p95 | 3.706 [3.191, 3.921] | 2.772–4.076 | 3.606 / 3.775 | 3.844 / 3.379 |
| Completed AOT | direct | queue_us.p95 | 1.011 [0.994, 1.047] | 0.956–1.095 | 1.008 / 1.013 | 1.007 / 1.011 |
| Completed AOT | direct | cpu_us | 1.583 [1.518, 1.686] | 1.348–1.748 | 1.583 / 1.617 | 1.560 / 1.643 |
| Completed AOT | direct | allocated | 5.959 [5.959, 5.959] | 5.959–5.959 | 5.959 / 5.959 | 5.959 / 5.959 |
| Completed AOT | direct | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Completed AOT | direct | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Held JIT | matched | arrival_us.p95 | 1.041 [0.979, 1.169] | 0.555–1.431 | 1.087 / 1.022 | 1.114 / 1.000 |
| Held JIT | matched | arrival_us.p99 | 0.901 [0.690, 1.570] | 0.488–4.379 | 1.280 / 0.772 | 1.356 / 0.791 |
| Held JIT | matched | service_us.p95 | 0.985 [0.968, 1.009] | 0.965–1.011 | 0.990 / 0.981 | 0.984 / 0.986 |
| Held JIT | matched | queue_us.p95 | 0.995 [0.943, 1.205] | 0.460–1.693 | 1.063 / 0.945 | 1.106 / 0.964 |
| Held JIT | matched | cpu_us | 1.356 [1.319, 1.514] | 1.155–1.793 | 1.356 / 1.406 | 1.430 / 1.348 |
| Held JIT | matched | allocated | 1.407 [1.407, 1.407] | 1.407–1.407 | 1.407 / 1.407 | 1.407 / 1.407 |
| Held JIT | matched | achieved | 0.999931 [0.999879, 1.000000] | 0.999817–1.000000 | 1.000000 / 0.999916 | 0.999927 / 0.999960 |
| Held JIT | matched | success_rate | 0.999931 [0.999879, 1.000000] | 0.999817–1.000000 | 1.000000 / 0.999916 | 0.999927 / 0.999960 |
| Held JIT | direct | arrival_us.p95 | 1.245 [1.193, 1.310] | 1.066–1.433 | 1.220 / 1.276 | 1.215 / 1.263 |
| Held JIT | direct | arrival_us.p99 | 4.240 [3.129, 5.047] | 0.767–7.200 | 4.222 / 4.244 | 3.760 / 4.240 |
| Held JIT | direct | service_us.p95 | 0.996 [0.988, 1.004] | 0.963–1.035 | 0.991 / 1.004 | 0.994 / 0.999 |
| Held JIT | direct | queue_us.p95 | 1.264 [1.125, 1.401] | 1.052–1.712 | 1.177 / 1.312 | 1.189 / 1.311 |
| Held JIT | direct | cpu_us | 2.298 [2.103, 2.519] | 2.020–3.386 | 2.136 / 2.506 | 2.233 / 2.329 |
| Held JIT | direct | allocated | 4.694 [4.694, 4.694] | 4.694–4.694 | 4.694 / 4.694 | 4.694 / 4.694 |
| Held JIT | direct | achieved | 0.999971 [0.999879, 1.000000] | 0.999817–1.000136 | 1.000000 / 0.999916 | 0.999931 / 1.000000 |
| Held JIT | direct | success_rate | 0.999971 [0.999879, 1.000000] | 0.999817–1.000136 | 1.000000 / 0.999916 | 0.999931 / 1.000000 |
| Held AOT | matched | arrival_us.p95 | 1.045 [0.947, 1.087] | 0.537–1.375 | 1.043 / 1.058 | 1.042 / 1.067 |
| Held AOT | matched | arrival_us.p99 | 1.497 [1.019, 1.719] | 0.755–2.045 | 1.497 / 1.413 | 1.530 / 1.380 |
| Held AOT | matched | service_us.p95 | 1.003 [0.994, 1.025] | 0.930–1.043 | 1.008 / 1.001 | 0.999 / 1.014 |
| Held AOT | matched | queue_us.p95 | 1.068 [0.981, 1.090] | 0.467–1.357 | 1.057 / 1.078 | 1.062 / 1.078 |
| Held AOT | matched | cpu_us | 1.232 [1.186, 1.291] | 1.177–1.476 | 1.258 / 1.207 | 1.206 / 1.260 |
| Held AOT | matched | allocated | 1.401 [1.401, 1.401] | 1.401–1.401 | 1.401 / 1.401 | 1.401 / 1.401 |
| Held AOT | matched | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Held AOT | matched | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Held AOT | direct | arrival_us.p95 | 1.074 [1.069, 1.147] | 1.057–1.406 | 1.074 / 1.082 | 1.074 / 1.083 |
| Held AOT | direct | arrival_us.p99 | 5.193 [3.393, 5.624] | 2.591–5.736 | 4.250 / 5.518 | 4.799 / 5.343 |
| Held AOT | direct | service_us.p95 | 1.009 [1.003, 1.029] | 0.999–1.123 | 1.009 / 1.011 | 1.006 / 1.012 |
| Held AOT | direct | queue_us.p95 | 1.108 [1.100, 1.179] | 1.085–1.405 | 1.107 / 1.116 | 1.107 / 1.116 |
| Held AOT | direct | cpu_us | 2.171 [2.047, 2.344] | 1.993–2.935 | 2.184 / 2.157 | 2.092 / 2.220 |
| Held AOT | direct | allocated | 4.634 [4.634, 4.634] | 4.634–4.634 | 4.634 / 4.634 | 4.634 / 4.634 |
| Held AOT | direct | achieved | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |
| Held AOT | direct | success_rate | 1.000000 [1.000000, 1.000000] | 1.000000–1.000000 | 1.000000 / 1.000000 | 1.000000 / 1.000000 |

## Scope and clean replay

From 2026-12-19T05:39:54.009883+00:00 to 2026-12-19T05:44:09.409762+00:00, 144 serial processes ran on Apple M4 Pro arm64, macOS 27.2.1, SDK 10.0.302 and self-contained .NET 10.0.16. One advertised processor, tiering disabled. UTC is for ordering. Latency uses the process clock. Second CPU snapshots around blocks ranged from 78.71% to 88.32% idle, median 82.69%. The first and second half medians were 82.53% and 83.59%. No host process was controlled and no sample was removed.

The scheduler uses actual issue and release times with local nanosleep pacing. Within a burst, arrivals share the same deadline and compete for capacity. Provider readiness, callback completion and OS wakeup can be correlated across bursts. Neither the nominal request count nor this single run proves independence or supports a general p95 or p99 guarantee. Interpret small changes cautiously.

Both deployments passed 120 controls and six virtual traces apiece before measurement. Integrated source manifest bfa4182641572bacaf9af96daa0ca5998be96d9e28b83eba92e3ad8d058baebb. The same Flows and runtime inputs were linked for the new host. The raw archive preserves the preflight pins, process output, complete event rows and host samples. Run from the repository root using Python 3.10+ with the original ServiceLoad files present. No SDK, executable launches, builds or reservation are needed. The JSON output includes all process metrics, order groups and warning blocks.

~~~sh
dir=Benchmarks/ServiceLoad
python3 -B "$dir/Slot24/slot24.py" | cmp - "$dir/Slot24/Slot24.md"
python3 -B "$dir/evidence.py" "$dir/Slot24/load.jsonl.gz" ad4394c2695132bbd3d8ae06ce4f5e7e572b4a2f13f075eaec0f07baf8f3fffe 22bf312cf4d24331da09a69e6627b7c033878f900dab83bc607addb9adfd5a92 > slot24.json
~~~
