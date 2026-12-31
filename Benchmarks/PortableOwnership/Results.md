# Slot 27 · Managed allocation and value ownership

**The runtime reduced allocation for the supplementary-character producer and the direct Fold.** At 512 visits, prepared Marks.Latest went from 2,612,160 to 719,536 managed bytes per invocation. Prepared Direct.Run fell from 67,096 to 38,480. The guarded Reuse.Run fallback and checked Fold controls were unchanged after warm-up.

**Detached public char and bit values cost 48 additional bytes per identity call.** This occurred in both engines and both pairs. The int control was unchanged. Admission and publication share one measurement window. The data cannot partition the 48 bytes between the two crossings. The producer result also crosses the char boundary. Its reported change includes that cost.

[Protocol and commands](Protocol.md) · [All counters, plans and checks](slot27.json.gz) · [Exact summary](slot27-summary.json)

## Warm invocation

B means managed bytes allocated on the synchronous caller thread per invocation. Both process pairs had identical medians and ranges for all 18 cases. Brackets show the range when it varied. A single value means every retained batch in both repetitions agreed. Each delta is runtime31A minus stage35b. Negative means fewer bytes. No arm exceeded the predeclared variability thresholds.

For size-dependent cases the input is the visit count. Identity cases use the specified scalar. Marks.Latest uses the ordinary imported Series helper with alternating U+1F686 and U+10437. Direct.Run returns both previous-field-dependent results in a single final Record. Its prepared reduction equals 56 × (visits − 1) B at the two observed sizes. That arithmetic alone cannot identify an allocating type.

| Entry and engine | Input | stage35b B | runtime31A B | Δ AB | Δ BA | Change |
|---|---|---|---|---|---|---|
| Marks.Latest prepared | 17 | 59,928 | 32,544 | -27,384 | -27,384 | -45.69% |
| Marks.Latest checked | 17 | 194,872 [194,872–194,921] | 167,488 [167,488–167,537] | -27,384 | -27,384 | -14.05% |
| Marks.Latest prepared | 512 | 2,612,160 [2,612,160–2,612,552] | 719,536 [719,536–719,928] | -1,892,624 | -1,892,624 | -72.45% |
| Marks.Latest checked | 512 | 6,410,496 [6,410,104–6,410,496] | 4,517,872 [4,517,480–4,517,872] | -1,892,624 | -1,892,624 | -29.52% |
| Direct.Run prepared | 17 | 3,736 | 2,840 | -896 | -896 | -23.98% |
| Direct.Run checked | 17 | 44,264 | 44,264 | 0 | 0 | +0.00% |
| Direct.Run prepared | 512 | 67,096 | 38,480 | -28,616 | -28,616 | -42.65% |
| Direct.Run checked | 512 | 1,224,344 | 1,224,344 | 0 | 0 | +0.00% |
| Reuse.Run prepared | 17 | 4,336 | 4,336 | 0 | 0 | +0.00% |
| Reuse.Run checked | 17 | 111,384 | 111,384 | 0 | 0 | +0.00% |
| Reuse.Run prepared | 512 | 77,648 | 77,648 | 0 | 0 | +0.00% |
| Reuse.Run checked | 512 | 3,249,968 | 3,249,968 | 0 | 0 | +0.00% |
| Boundary.EchoChar prepared | U+1F686 | 664 | 712 | +48 | +48 | +7.23% |
| Boundary.EchoChar checked | U+1F686 | 296 | 344 | +48 | +48 | +16.22% |
| Boundary.EchoBit prepared | 1 | 664 | 712 | +48 | +48 | +7.23% |
| Boundary.EchoBit checked | 1 | 296 | 344 | +48 | +48 | +16.22% |
| Boundary.EchoInt prepared | 17 | 712 | 712 | 0 | 0 | +0.00% |
| Boundary.EchoInt checked | 17 | 344 | 344 | 0 | 0 | +0.00% |

## Setup and first-call effects

Each preparation and first call was counted once per cell per process. The first prepared Marks.Latest(17) call went from 87,360 to 59,976 B in AB but from 87,360 to 109,176 B in BA. The increase in BA and the package-read variation make first-use attribution uncertain. Marks binding rose 256 B on all four rows. The guarded prepared Fold added 24 B on first use in both pairs. The first prepared Direct.Run(512) package read added 496 B.

All entries below are signed deltas in bytes. Read covers package deserialization and validation. Bind includes linking and runner construction. First includes lazy initialization. Source compilation, file reading, preboxing, diagnostics and rendering are outside these counters.

| Entry and engine | Input | Read AB | Read BA | Bind AB | Bind BA | First AB | First BA |
|---|---|---|---|---|---|---|---|
| Marks.Latest prepared | 17 | 0 | -7,112 | +256 | +256 | -27,384 | +21,816 |
| Marks.Latest checked | 17 | 0 | 0 | +256 | +256 | -27,384 | -27,384 |
| Marks.Latest prepared | 512 | 0 | 0 | +256 | +256 | -1,892,624 | -1,892,624 |
| Marks.Latest checked | 512 | 0 | 0 | +256 | +256 | -1,892,624 | -1,892,624 |
| Direct.Run prepared | 17 | 0 | 0 | 0 | 0 | -688 | -688 |
| Direct.Run checked | 17 | 0 | 0 | 0 | 0 | 0 | 0 |
| Direct.Run prepared | 512 | +496 | +496 | 0 | 0 | -28,408 | -28,408 |
| Direct.Run checked | 512 | 0 | 0 | 0 | 0 | 0 | 0 |
| Reuse.Run prepared | 17 | 0 | 0 | 0 | 0 | +24 | +24 |
| Reuse.Run checked | 17 | 0 | 0 | 0 | 0 | 0 | 0 |
| Reuse.Run prepared | 512 | 0 | 0 | 0 | 0 | +24 | +24 |
| Reuse.Run checked | 512 | 0 | 0 | 0 | 0 | 0 | 0 |
| Boundary.EchoChar prepared | U+1F686 | 0 | 0 | 0 | 0 | +48 | +48 |
| Boundary.EchoChar checked | U+1F686 | 0 | 0 | 0 | 0 | +48 | +48 |
| Boundary.EchoBit prepared | 1 | 0 | 0 | 0 | 0 | +48 | +48 |
| Boundary.EchoBit checked | 1 | 0 | 0 | 0 | 0 | +48 | +48 |
| Boundary.EchoInt prepared | 17 | 0 | 0 | 0 | 0 | 0 | 0 |
| Boundary.EchoInt checked | 17 | 0 | 0 | 0 | 0 | 0 | 0 |

## Correctness and scope

All eight serialized packages and 200 of 201 deployment files match byte for byte. Only Monad.MapExecution.dll differs. The prior Reuse.Run package retains its Slot 26 pin. Each revision passed 59 correctness cases and 94 short resource refusals, including comparison of debits at refusal. Candidate transfer and carrier eligibility changed only on the expected paths. Public char and bit identity outputs previously shared the input box. On the candidate the input and successive returned boxes were distinct while retaining equal values. Int was already detached.

Both revisions produced U+1F686 after 17 appends and U+10437 after 512. The corresponding logical data charges stayed 3,032 and 1,099,952 B. Direct.Run returned 79,794 and 66,193,641. A divide-by-zero in a second, unselected field still failed on visit four. Work, cursor and application-log digests matched. At 512 visits the logs for Marks.Latest and Reuse.Run cover a capped 4,096-event prefix. The direct Fold log was complete at 3,081 events.

One Apple M4 Pro, macOS 27.2.1, .NET 10.0.16 arm64 JIT, SDK 10.0.302, one advertised processor, tiering off. Four fresh processes ran stage35b, runtime31A, runtime31A, stage35b in order. All 4,968 invocations were checked. The 72 first calls, 216 warm-up batches and 648 retained batches are preserved in order. Only invocation samples after three warm-ups contribute to the steady medians. No elapsed measurements, native target, live heap or peak memory observations. The three changes were evaluated together, so the results describe their combined effect on each case.

## Offline verification

- Admission manifest SHA256 `bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98`
- Raw archive SHA256 `36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21`
- Summary SHA256 `67d5ab094b288158c77d41d5705c70307776f2fcb649fc05896c99121aa0c13f`

Use the original files with the approved external GIVE_LAB_HOLD path set and absent. Set OUT to a fresh private directory. These commands read only the checked-in evidence and sources and require no .NET process.

```sh
set -eu
H=Benchmarks/PortableOwnership
test ! -e "${GIVE_LAB_HOLD:?}" || exit 77
python3 -B "$H/audit.py" replay "$H/slot27.json.gz" 36038883861eddf7dca482a4f9a5809feb0201e67ee42323aed33bd70c2ece21 bf5f1380db55239271fd5681be77c4c16021c5816a0a590acfda5260c3585d98 > "$OUT/summary.json"
cmp "$OUT/summary.json" "$H/slot27-summary.json"
test ! -e "$GIVE_LAB_HOLD" || exit 77
python3 -B "$H/report.py" > "$OUT/Results.md"
cmp "$OUT/Results.md" "$H/Results.md"
```
