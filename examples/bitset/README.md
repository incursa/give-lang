# Build and intersect two bitsets in Give

[Bitsets.gv](Bitsets.gv) starts with no arguments. It builds two sets of
10,000,000 bits each, writes their intersection, counts its bits in a second
pass and checks the answer in Give. The fixture follows Anomaly's
[BVR-41](https://github.com/anomalyco/blood/tree/v0.0.19/bench/bvr)
([MIT license](LICENSE-Anomaly.txt)).

## Run the full workload

From the checkout with the .NET 10 SDK, use a fresh directory for the
retained package. The shell only launches the compiler and runner.

```sh
work=$(mktemp -d)
./give package --entry Sets.main examples/bitset/Bitsets.gv \
    Experiments/TypesBcl/Binary/BitOperations.gv > "$work/sets.json"
./give run-columns "$work/sets.json"
```

The command prints `2502005`. The package contains the linked Give operations
and empty column headers. It needs no input files or callbacks at execution.
To check the assertion, make a copy of the source and change `Joint(999)`
to `Joint(1000)`. Repackage that copy. The count changes to 2,503,014, so
the unchanged `Require` fails with `Contract` and no result.

## Check a small input both ways

Keep the same shell open. `PageCount` accepts a starting bit index, a word
count and an offset for the second set. Both commands below print `27` for
the first two words. The second uses the ordinary checked interpreter on
the same retained package.

```sh
./give package --entry Sets.PageCount examples/bitset/Bitsets.gv \
    Experiments/TypesBcl/Binary/BitOperations.gv > "$work/page.json"
./give run-columns "$work/page.json" 0 2 999
./give run-columns --interpret "$work/page.json" 0 2 999
rm "$work/sets.json" "$work/page.json"
rmdir "$work"
```

## How it works

1. `LowProduct` implements multiplication modulo 2⁶⁴ using ordinary checked
   unsigned arithmetic. Each 32-bit limb product fits in 64 bits. Only the
   low halves of the cross terms contribute to the upper word, and the sum
   of those two halves and the carry fits in 34 bits.
2. `Word` sets bit `j` when the low bit of `Mix(start + j)` is zero. The right
   set uses the same procedure starting 999 positions later.
3. `Fill` appends 78,125 words per page. The 1 MiB column limit includes a
   44-byte typed header, leaving room for 131,066 unsigned 64-bit elements.
   One 156,250-word set needs two pages. The split is at bit 5,000,000.
4. The `serial` body of `Joint` finishes all four input pages and writes both
   intersection pages before summing. `Ones` calls the ordinary Give
   [PopCount64](../../Experiments/TypesBcl/Binary/BitOperations.gv) loop.
   The two contributions are 1,249,406 and 1,252,599.

## Execution limits

The experimental [run-columns target](../../Experiments/Library/ColumnProgram.cs)
reads a validated entry package and compiles an in-memory .NET delegate.
The generated CIL handles the loops, array allocation, bounds checks and
arithmetic. No host code supplies words, processes rows or checks the answer.
This path makes no timing, vectorization or hardware instruction claim.

Use one closed pure entry with `int` or `ulong` arguments and result. Supported
operations include checked addition, subtraction, multiplication, integer
casts, unsigned 64-bit shifts and bit access, equality, `Require`, helper
calls and counted loops with a single state and no early exit. A capture
is evaluated on first demand, including inside a nested loop. An empty
loop can leave a failing capture unused. Serial completion edges still apply.

Each fresh array loop must start from the matching empty typed column and
append exactly one element per visit. The builder stays private. Completed
arrays can be read repeatedly. Inspecting a builder inside its own update,
other edits, allocating columns within visits, host calls and general guarded
branches are outside this target. Compilation limits are 32 builder sites,
8,192 expanded demands and 128 levels of nested demand. At runtime a failing
element takes precedence over excess capacity at the same append. On a Give
failure the command prints the failure kind to stderr and exits 1.

The [regression checks](../../Experiments/LanguageChecks/columns/check.py)
cover both set sizes, individual bit positions, changed offsets, page sums,
the checksum and an unrelated [integer array program](../../Experiments/LanguageChecks/columns/Bins.gv).
After running the checkout commands above, run them with

```sh
python3 -B Experiments/LanguageChecks/columns/check.py
```
