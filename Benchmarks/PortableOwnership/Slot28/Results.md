# Slot 28 · Managed allocations with deferred continuation stacks

**All 18 cells cleared the warm allocation limit in both process orders.** Twelve medians decreased and six were unchanged. Checked EchoChar and EchoBit fell from 296 to 256 B per call (−13.51%). Prepared calls fell from 664 to 272 B (−59.04%). Both scalar snapshots remained enabled. The already detached EchoInt control also decreased, by 88 B checked and 440 B prepared.

[Protocol](Protocol.md) · [Raw evidence](slot28.json.gz) · [Summary](slot28-summary.json) · [Earlier Slot 27 evidence](../Results.md)

## Warm invocation

A is stage35b and B is runtime31AB. Each pair compares fresh processes. Both orders use candidate minus baseline, with baseline as the percentage denominator. The bound allows at most a 10% increase in each pair. The table reports median managed bytes allocated on the caller thread per invocation over nine retained batches. Brackets give the minimum and maximum where they differ. Both repetitions had identical medians and ranges. No arm crossed the variability thresholds. All warm-up batches remain in the archive.

Direct.Run allocated fewer bytes per prepared call at both sizes. Its checked path and the guarded Reuse.Run fallback were unchanged. The Marks.Latest private producer includes the cost of publishing a char. For size-dependent cases the input counts visits.

| Entry and engine | Input | stage35b B/call | runtime31AB B/call | Δ AB | Δ BA | 10% bound |
|---|---|---|---|---|---|---|
| Marks.Latest prepared | 17 | 59,928 | 32,544 | -27,384 (-45.69%) | -27,384 (-45.69%) | within |
| Marks.Latest checked | 17 | 194,872 [194,872–194,921] | 167,488 [167,488–167,537] | -27,384 (-14.05%) | -27,384 (-14.05%) | within |
| Marks.Latest prepared | 512 | 2,612,160 [2,612,160–2,612,552] | 719,536 [719,536–719,928] | -1,892,624 (-72.45%) | -1,892,624 (-72.45%) | within |
| Marks.Latest checked | 512 | 6,410,496 [6,410,104–6,410,496] | 4,517,872 [4,517,480–4,517,872] | -1,892,624 (-29.52%) | -1,892,624 (-29.52%) | within |
| Direct.Run prepared | 17 | 3,736 | 2,840 | -896 (-23.98%) | -896 (-23.98%) | within |
| Direct.Run checked | 17 | 44,264 | 44,264 | 0 (+0.00%) | 0 (+0.00%) | within |
| Direct.Run prepared | 512 | 67,096 | 38,480 | -28,616 (-42.65%) | -28,616 (-42.65%) | within |
| Direct.Run checked | 512 | 1,224,344 | 1,224,344 | 0 (+0.00%) | 0 (+0.00%) | within |
| Reuse.Run prepared | 17 | 4,336 | 4,336 | 0 (+0.00%) | 0 (+0.00%) | within |
| Reuse.Run checked | 17 | 111,384 | 111,384 | 0 (+0.00%) | 0 (+0.00%) | within |
| Reuse.Run prepared | 512 | 77,648 | 77,648 | 0 (+0.00%) | 0 (+0.00%) | within |
| Reuse.Run checked | 512 | 3,249,968 | 3,249,968 | 0 (+0.00%) | 0 (+0.00%) | within |
| Boundary.EchoChar prepared | U+1F686 | 664 | 272 | -392 (-59.04%) | -392 (-59.04%) | within |
| Boundary.EchoChar checked | U+1F686 | 296 | 256 | -40 (-13.51%) | -40 (-13.51%) | within |
| Boundary.EchoBit prepared | 1 | 664 | 272 | -392 (-59.04%) | -392 (-59.04%) | within |
| Boundary.EchoBit checked | 1 | 296 | 256 | -40 (-13.51%) | -40 (-13.51%) | within |
| Boundary.EchoInt prepared | 17 | 712 | 272 | -440 (-61.80%) | -440 (-61.80%) | within |
| Boundary.EchoInt checked | 17 | 344 | 256 | -88 (-25.58%) | -88 (-25.58%) | within |

## Setup and first invocation

Each cell shows baseline → candidate bytes (change). Where the two comparisons differ, AB appears first and BA second, separated by a slash. These are single observations per process in fixed workload order, excluded from the warm decision.

- Prepared Marks.Latest at 17 visits reversed on first use. AB saved 27,384 B and BA added 21,816 B. Package read changed by −128 B and +384 B respectively. All Marks bindings increased by 256 B.
- Prepared Direct.Run at 512 visits added 496 B during package read in both comparisons.
- Both prepared Reuse.Run sizes added 24 B on first use in each comparison. Their warm costs were unchanged.

| Entry and engine | Input | Package read | Binding | First invocation |
|---|---|---|---|---|
| Marks.Latest prepared | 17 | 744,232 → 744,104 (-128) / 743,976 → 744,360 (+384) | 71,320 → 71,576 (+256) | 87,360 → 59,976 (-27,384) / 87,360 → 109,176 (+21,816) |
| Marks.Latest checked | 17 | 225,280 → 225,280 (0) | 68,480 → 68,736 (+256) | 194,968 → 167,584 (-27,384) |
| Marks.Latest prepared | 512 | 225,776 → 225,776 (0) | 68,480 → 68,736 (+256) | 2,619,280 → 726,656 (-1,892,624) |
| Marks.Latest checked | 512 | 225,776 → 225,776 (0) | 68,480 → 68,736 (+256) | 6,410,568 → 4,517,944 (-1,892,624) |
| Direct.Run prepared | 17 | 69,024 → 69,024 (0) | 24,304 → 24,304 (0) | 9,464 → 8,776 (-688) |
| Direct.Run checked | 17 | 68,312 → 68,312 (0) | 24,304 → 24,304 (0) | 44,264 → 44,264 (0) |
| Direct.Run prepared | 512 | 68,312 → 68,808 (+496) | 24,304 → 24,304 (0) | 72,408 → 44,000 (-28,408) |
| Direct.Run checked | 512 | 68,312 → 68,312 (0) | 24,304 → 24,304 (0) | 1,224,344 → 1,224,344 (0) |
| Reuse.Run prepared | 17 | 103,152 → 103,152 (0) | 27,192 → 27,192 (0) | 10,936 → 10,960 (+24) |
| Reuse.Run checked | 17 | 102,656 → 102,656 (0) | 26,928 → 26,928 (0) | 111,384 → 111,384 (0) |
| Reuse.Run prepared | 512 | 103,152 → 103,152 (0) | 26,928 → 26,928 (0) | 84,248 → 84,272 (+24) |
| Reuse.Run checked | 512 | 102,656 → 102,656 (0) | 26,928 → 26,928 (0) | 3,249,968 → 3,249,968 (0) |
| Boundary.EchoChar prepared | U+1F686 | 14,416 → 14,416 (0) | 7,368 → 7,368 (0) | 2,032 → 1,640 (-392) |
| Boundary.EchoChar checked | U+1F686 | 12,952 → 12,952 (0) | 7,288 → 7,288 (0) | 296 → 256 (-40) |
| Boundary.EchoBit prepared | 1 | 12,952 → 12,952 (0) | 7,288 → 7,288 (0) | 2,032 → 1,640 (-392) |
| Boundary.EchoBit checked | 1 | 12,952 → 12,952 (0) | 7,288 → 7,288 (0) | 296 → 256 (-40) |
| Boundary.EchoInt prepared | 17 | 12,952 → 12,952 (0) | 7,552 → 7,552 (0) | 2,928 → 2,488 (-440) |
| Boundary.EchoInt checked | 17 | 12,952 → 12,952 (0) | 7,288 → 7,288 (0) | 344 → 256 (-88) |

## Coverage and limits

Four processes ran 1,242 invocations each, including the initial call, three warm-up batches and nine steady batches per cell. All 4,968 invocations and all 72 rows are retained. The preflight matched 59 checks per arm, eight package wires and the frozen Slot 27 caller. Only Monad.MapExecution.dll changed among 201 deployment files. The candidate selector runtime31A is the original caller's assertion switch. Assembly digests and source trees identify the actual revision.

These results cover synchronous managed allocations on an Apple M4 Pro with self-contained arm64 .NET 10.0.16 JIT, tiering disabled and one logical processor exposed. They do not measure latency, retained memory or Native AOT. This candidate combines multiple runtime changes. This pairing cannot isolate stack costs or separate the two identity crossings. Slot 27 samples are excluded from all Slot 28 deltas.

## Offline replay

Use Python 3.10 or later from the repository root. Set OUT to an empty private directory and GIVE_LAB_HOLD to the designated reservation path. The replay uses the parent Slot 27 archive and source files. No deployment or SDK is needed.

```sh
set -eu
S=Benchmarks/PortableOwnership/Slot28
guard() { test -d "$(dirname "${GIVE_LAB_HOLD:?}")" && test ! -e "$GIVE_LAB_HOLD" || exit 77; }
guard
python3 -B "$S/driver.py" replay "$S/slot28.json.gz" df5bc99121a305258ae31121e5d8854683de56cae4be40dda64abbbe83332f8a 4b334c65762a2492c58da2cfd5729981a77f9eef872049497b19bbb62795046c > "${OUT:?}/summary.json"
guard
cmp "$OUT/summary.json" "$S/slot28-summary.json"
guard
python3 -B "$S/results.py" > "$OUT/Results.md"
guard
cmp "$OUT/Results.md" "$S/Results.md"
```

Summary SHA-256 is `a6431260a130a5578d56240cabbc5a7d750d4c21849d843249c625edbfd367e9`.
