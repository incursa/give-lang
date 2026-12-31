# Slot 26 · Portable preparation and allocation

On this Apple M4 Pro, the warmed prepared Growth.Newest(512) invocation allocated **1,333,616 fewer managed bytes** on phase29. The strict record Fold at 512 visits allocated **331,072 fewer bytes**. The two single-worker pairs agreed on every warmed median. The eligible direct append and ineligible shared-state controls were unchanged. The same value, entry bytes, logical quotas and recording checks passed on both trees. No elapsed time was collected.

[Method, bounds and proposed later timing](Protocol.md) · [Raw observations](slot26.json.gz) · [Audit](audit.py)

## Warm managed allocation per invocation

Amounts in bytes. Columns show stage27 → phase29. The change percentages refer to prepared execution only. No cross-engine ratios are implied.

| Entry | Visits | Prepared | Change | Checked |
| --- | ---: | ---: | ---: | ---: |
| Growth.Newest | 17 | 51,824 → 26,080 | −49.68% | 148,960 → 123,216 |
| Growth.Newest | 512 | 1,866,496 → 532,880 | −71.45% | 4,526,144 → 3,192,136 |
| Reuse.Run | 17 | 14,616 → 4,336 | −70.33% | 111,384 → 111,384 |
| Reuse.Run | 512 | 408,720 → 77,648 | −81.00% | 3,249,968 → 3,249,968 |
| Growth.Size | 17 | 13,976 → 13,976 | 0% | 61,664 → 61,664 |
| Growth.Size | 512 | 291,096 → 291,096 | 0% | 1,665,384 → 1,665,384 |
| Shared.Newest | 17 | 79,272 → 79,272 | 0% | 191,512 → 191,512 |
| Shared.Newest | 512 | 2,697,824 → 2,697,824 | 0% | 5,824,016 → 5,824,016 |

Allocation is thread-local .NET managed traffic. It includes runtime input handling and boxed answers. It excludes package loading, linking, retained runner construction, compiler, outer arrays, logs and oracles. The checked scheduler shares column handling, so it also benefits from eligible Growth transfer. It keeps its own Fold execution.

## Setup and first invocation

Growth.Newest binding increased by 400 B on every row. Shared.Newest binding increased by 64 B. The first prepared Growth.Newest(17) call fell from 78,448 to 52,704 B. The first checked Growth.Newest(17) call changed from 149,056 B to **172,512 B** in pair A and to 123,312 B in pair B. That increase did not reproduce. The first package read in each process rose from 709,248 B to 715,848 or 716,040 B. These single observations are sensitive to initialization and call order. Every per-arm package read, binding, first invocation and warm-up counter is retained separately. A matches stage27 then phase29. B reverses their process order. In machine-readable files src denotes stage27.

## Semantics and limits

| Entry | n | Answer | Slots | Logical iterations | Logical data bytes | Recorded events |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Growth.Newest | 17 | 48 | 356 | 17 | 3,032 | 282 |
| Growth.Newest | 512 | 1,533 | 9,761 | 512 | 1,099,952 | 4,096 capped |
| Reuse.Run | 17 | 817 | 367 | 17 | 0 | 210 |
| Reuse.Run | 512 | 25,865 | 10,762 | 512 | 0 | 4,096 capped |

Each build passed 28 input checks including repeated and zero cases, with 97 exact one-unit-short checked resource refusals. The resource, allowance and debits at failure match. Call and cursor limits were checked separately. All scalar outputs used four logical bytes. Cursor observation retains ordinary loop semantics. Application log digests include method, operation, slot and phase. At 512 visits only the capped prefix is available. The Fold uses logical iterations and step calls without ordinary cursor events. Neither path bypassed logical data charges.

All four v15 entry packages are byte-identical across revisions. The actual package bytes live in the archive under plans. The managed driver SHA256 is `132476209fc929f361a89d10f88b7b9e10a7c4433e4da957e67dc3d1c40c0f38` on both sides. Among 203 deployment files only Compiler, Computation and MapExecution DLLs and symbols differ. Multiple components changed, so attribution to one source edit remains uncertain. Host runtime 10.0.16, SDK 10.0.302, macOS 27.2.1 arm64. No Native AOT, timing, response latency or cross-language claims.

## Exact offline replay

Use the approved external GIVE_LAB_HOLD path when absent. Replay checks pins, values, quotas, recording digests, work equality, warmed medians and setup counters without running .NET.

```sh
J=Benchmarks/PortableTransfer
test ! -e "${GIVE_LAB_HOLD:?}" || exit 77
python3 -B "$J/audit.py" replay "$J/slot26.json.gz" 3170792f9a2a97a3f825ec8654471e534610c96a87970f7640a7efe7d6380833 | shasum -a 256
```

Expected summary SHA256 `7f3fc1ddf450d178b9400d5d5a1c93ab1779a1b499f9e82f1d585566eb34552c`.
