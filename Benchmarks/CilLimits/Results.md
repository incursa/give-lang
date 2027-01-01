# Scalar CIL boundaries on Arm64

The [paired experiment](README.md) compares `82371e06f5bf3cbec84e5749ab8cd8cee6db2c8d`
with `324ab827b2affbd22e13cbdd081b362c1d2faa2a` on macOS 27.2.1,
.NET SDK 10.0.302 and runtime 10.0.16. This is a local result for
the wrapping integer library profile. The [checked application study](../Matched/)
uses a separate emitter.

In this sample the 33-slot conditional went from 57.215 to 3.009 ns per pair
under JIT. The 32-slot conditional with 66 expanded occurrences went from
31.217 to 2.828 ns. The real [Count8](../Discovery/BlackFrame.gv) body shrank
from 2,048 to 80 bytes of IL across its methods. Its companion Detect
retained the live division and the same IL size. These are warm calls with
the harness work listed in the protocol. Whole frame scans include other costs.

## Measurements

Times are medians of six process medians in ns per pair. Each process
warmed up four batches and measured twenty. A factor above one means the
candidate took less time. IL bytes include the entry and private methods.

| Function | IL bytes | JIT before → after | Factor | AOT before → after | Factor |
| --- | ---: | ---: | ---: | ---: | ---: |
| Linear32 | 93 → 93 | 3.010 → 3.010 | 1.00× | 3.273 → 3.393 | 0.96× |
| Linear33 | 96 → 96 | 3.080 → 3.077 | 1.00× | 3.362 → 3.500 | 0.96× |
| Branch32 | 100 → 100 | 2.848 → 2.824 | 1.01× | 3.159 → 3.320 | 0.95× |
| Branch33 | 1438 → 103 | 57.215 → 3.009 | 19.01× | 53.811 → 3.448 | 15.60× |
| Fan64 | 101 → 101 | 2.852 → 2.823 | 1.01× | 3.163 → 3.321 | 0.95× |
| Fan66 | 1394 → 101 | 31.217 → 2.828 | 11.04× | 51.563 → 3.318 | 15.54× |
| Shared64 | 37 → 37 | 1.733 → 1.732 | 1.00× | 1.731 → 1.732 | 1.00× |
| Shared66 | 470 → 36 | 1.732 → 1.732 | 1.00× | 12.478 → 1.732 | 7.21× |
| Base31 | 90 → 90 | 2.875 → 2.853 | 1.01× | 3.140 → 3.205 | 0.98× |
| Dead32 | 1383 → 90 | 29.071 → 2.854 | 10.18× | 34.115 → 3.205 | 10.65× |
| UnusedDivision | 1427 → 93 | 57.782 → 3.010 | 19.20× | 35.357 → 3.399 | 10.40× |
| Cross | 1482 → 323 | 54.891 → 4.273 | 12.85× | 56.000 → 5.145 | 10.88× |
| Nested | 1640 → 344 | 54.511 → 3.625 | 15.04× | 58.027 → 4.700 | 12.35× |
| Serial | 1829 → 1829 | 53.479 → 54.550 | 0.98× | 76.581 → 76.996 | 0.99× |
| Count8 | 2048 → 80 | 9.621 → 2.005 | 4.80× | 38.253 → 1.765 | 21.68× |
| Detect | 452 → 452 | 7.254 → 6.825 | 1.06× | 14.819 → 14.633 | 1.01× |

None of the 16 functions showed a median increase over 10% in both launch
orders on either engine. The unchanged short controls include some slower
AOT results. Shared66 changed shape on both engines and only improved on
AOT. All measured batches reported zero managed bytes allocated on the
calling thread. This does not measure peak process memory or compilation.

Cross and Nested share calculations across conditional regions. They still
need one or more local completion flags. Serial prerequisites, callback
access and potentially failing integer operations keep the general path.
The 256-slot limit and the compact inlining hint stay in place. See
[emission decisions](../../Experiments/Library/Cil.md#inspect-the-emitted-method).

## Replay

```sh
python3 -B Benchmarks/CilLimits/test_evidence.py
python3 -B Benchmarks/CilLimits/run.py --verify Benchmarks/CilLimits/evidence.json.gz
```

The [archive](evidence.json.gz) preserves all 24 process records including
warmups, per-function validation counts, output digests, model and binary
identities, inspection output and emitted shapes. Every process checked
65,536 pairs plus 25 signed corners per export, all 256 pixel threshold
masks and a required zero-pixel failure. The JIT deployments differed only
in `Limits.dll`. Each AOT binary was linked separately. The common plan
hash was `2a64ddf4bcd981e0e4591560644815eb259bddaa6ba1455a11758ee7d59036d4`.
The raw uncompressed evidence SHA-256 was
`f8ef1973aba7785b2e2821bb2767bf333e494d4476fa8ff21cde27b9134e7950`.
