# Calendar minutes · controlled follow-up proposal

The [paired comparison](../MatchedDelta/Protocol.md) recorded mixed Give AOT/C ratios of 2.04956 and 2.01164. Its valid ratios were 1.96902 and 1.87072. Civil family medians were 2.00929 and 1.94118. The **mixed case** triggered the repeatable 2× investigation rule. The [caller diagnostic](../CivilControls/Protocol.md) then found 2.03491, 2.03447, 2.02875 and 2.01993 on mixed. The same Give executable divided by C called with a pinned array from an AOT host gave 1.44301 across those four pairs. The caller boundary matters. These controls cannot assign a time cost to any instruction.

## Offline reconstruction

From the repository root with Python 3.10 or later, run the following with an absent designated HOLD and a new private output path.

```sh
test ! -e "${GIVE_LAB_HOLD:?}" || exit 96
python3 -B Benchmarks/CalendarFollowup/reconstruct.py > "$OUT/calendar.json"
```

The script uses the archived validators, checks candidate and reference pins and recomputes both paired repeat ratios from integer ticks. Add `--lab "$LAB"` to check the 21 original files under a private mirror of the paths listed in the output. Both modes produce the same JSON. Neither runs compiled code. The original 82371e0 campaign and its MatchedDelta relink have different executable hashes. The latter lives under tmp/matched-delta/old. Keep both distinct from the b43f9c7 baseline below.

## Proposed admission

This schedule needs a distinct reviewed candidate and explicit authorization. Freeze candidate sources, plan, generated DLL, executable, build settings, checks, host and schedule before asking for a measurement slot. If the executable is identical to the baseline, report identity and stop. The reconstruction alone grants no admission.

- Compare the exact b43f9c77455ed04cdb80e77116e45f7b960ef5ac Native AOT program to one reviewed candidate, the same optimized C executable and the same C# AOT control. Four fresh arms in every block. No archived sample enters a new ratio. Leave other caller variants outside the score.
- Use the [same Give source](../Matched/Give/civil.gv), host IL, give.scalar.v7 plan and give.numeric.v1 ABI. Require plan SHA-256 `84472d40f50e319781c5c61e332e5d5c720b1237eb2b59a7f989b308de46febf`. Confirm the compiler accepts it, emitted assembly equals the AOT input, and host assembly SHA-256 is `edd412a2cf1a0e5ccc44c7649d5dbf23af85dc3deba68008c9c998328342bfd6`. Any necessary plan or host change requires separate review. Require verified semantic and proof checks before native admission.
- Apple M4 Pro, arm64 macOS 27.2.1, SDK 10.0.302, .NET 10.0.16 Release self-contained osx-arm64 Native AOT, no debug symbols, original Measure.csproj. Set LC_ALL=C, DOTNET_PROCESSOR_COUNT=1 and DOTNET_TieredCompilation=0 for launches. One synchronous worker, no CPU affinity guarantee. C uses Apple Clang 21.0.0, separate translation units at -O3 without LTO. C passes four values from contiguous records and returns a struct. Give and C# use preloaded jagged arrays, status return and an out parameter.
- Gregorian years 1–9999, months 1–12, real day of month and minute 0–1439. Return status 0 and (Python date ordinal − 1) × 1440 + minute, or status 4 and zero. Four signed i64 inputs, i32 status and i64 payload. Use [the frozen fixtures](../Matched/fixtures.py). Mixed replaces every sixteenth valid row with a cyclic contract failure. Both corpora contain 2,048 rows. The separate 2,048 adversarial labels include 953 faults.
- Before timing verify order, hashes and all labels on valid, mixed and boundary in each arm, 12 serial checks with 1,024 passes and zero trials. Require successful exit, empty stderr and exact runtime header. Each later process also verifies all ordered labels before warming. Stop on any failure, preserve partial evidence and stderr. No retries or substitutions.

## Proposed schedule and analysis

One explicitly reserved slot and a single nonblocking exclusive flock on the shared measurement lock for all eight blocks. Confirm reservation and pins, record UTC and load around each block, recheck pins and release immediately after capture or failure. Log every command, process status, stdout, stderr and enclosing duration. No pilot, concurrent builds or interactive work.

1. Project the two original paired seeds 1409 and 5921 onto civil Native AOT. Map old to b43f9c7 and new to the candidate. Repeat the two forward orders with roles swapped within both pairs. Follow each forward order with the exact reverse. Each arm occupies each within-case position twice, with the Give versions adjacent. This gives four opposite-order pairs, eight blocks, two cases and four arms, 64 fresh processes. Use the serialized schedule from reconstruct.py.
2. Each process makes three warm-up batches and nine measured batches. Preserve all twelve. Every batch visits 1,024 × 2,048 queries. Check trial index, positive elapsed ticks at 1 GHz, batch envelope, zero managed allocation or C marker −1. Require (status sum, failures, payload sum) of (0, 0, 5500721694729216) on valid or (524288, 131072, 5132217062854656) on mixed. No fault discount. Startup and validation stay outside the kernel clock.
3. Divide elapsed nanoseconds by 2,097,152. For each retained set of nine show median, min, max and sample CV. Within each block divide candidate and baseline medians separately by C and C# and candidate by baseline. For each case take the median of the two opposite-order ratios per repeat. Report all four repeats. The family ratio per repeat is the median across valid and mixed. Show median across repeats for display. Flag sample CV above 10%, range above 25% of median, or repeat max/min above 1.10. Preserve flagged cases.
4. Require all four family repeats at or below 1.25× C or 1.10× C# for their respective provisional passes. Show each repeat over 2× C and investigate any case over 2× in two or more repeats. Report any candidate/baseline slowdown over 10% and flag recurrence in two or more repeats. Keep direction changes visible. This is one numeric family. [North Star](../../NORTH_STAR.md) requires five independent eligible families and 80% passing for a portfolio claim. No claim on startup, tail latency, other machines or whole-program speed.
