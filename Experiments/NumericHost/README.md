# Compile a Give application for .NET and WebAssembly

For independent numeric rows on an Apple silicon Mac, [run the same Give program on the CPU and GPU](../MetalHost/README.md).

For a package that takes raw byte files, see [Publish an array program for JIT or Native AOT](../ArrayFusionChecks/README.md#publish-an-array-program-for-jit-or-native-aot).

Use .NET 10, Python 3.10+, Node and a POSIX shell. Native AOT also needs
the SDK's local native linker and platform packs. From the repository root,
run the [period build](../../examples/periods/) to get `tmp/intersection.json`.
Choose new directories for each deployment.

```sh
printf '2,12,5,14\n0,1,1,2\n-1,2,0,1\n' >tmp/periods.csv
./give batch tmp/intersection.json <tmp/periods.csv
./give compile-plan --target cil,wasm tmp/intersection.json tmp/kernel
./give publish tmp/intersection.json jit tmp/jit
./give publish tmp/intersection.json aot tmp/native
./give publish tmp/intersection.json wasm tmp/wasm
tmp/jit/GiveApp <tmp/periods.csv
tmp/native/GiveApp <tmp/periods.csv
node tmp/wasm/run.cjs <tmp/periods.csv
```

All four commands produce the same three rows.

```text
0,7
0,0
4,0
```

The first column is a status. Zero means success. Codes 1 to 5 mean overflow,
division by zero, out-of-bounds shift or index, contract violation and invalid
input or invalid scalar value in order.
The second column is the result on success and zero on failure. Each row is
independent. A fault or malformed row leaves the next one available. CSV here
means unquoted ASCII decimal integers, comma separated in declaration
order, LF or CRLF, up to 2,048 bytes before the line ending. An empty row
supplies zero arguments. The final row may omit the terminator. Boolean cells
are 0 and 1. The period fixture gives start, end, other start and other end.

## Typed record results in .NET

Follow [Move a meeting](../../examples/periods/Reschedule.md#get-all-five-fields-in-c) to call a five-field Give result from C#. Use `./give build-record PLAN.json NEW_DIRECTORY` on a checked scalar plan ending in `PublishRecord`. The [emitter](../Library/Cil.Records.cs) writes a standalone `GiveRecords.dll` and `api.json`. The manifest (`give.record-cil.v1` for numeric inputs, `give.record-cil.v2` for a borrowed byte input) identifies the entry point, input and output descriptors and SHA-256 hashes of the plan and assembly.

- `Give.Generated.Records.Run` takes the declared input followed by an `out` result. A parameterless Give entry takes just the `out` result. The method returns the integer status described above.
- Named structs in `Give.Generated.Values` preserve nested records and expose public readonly fields. Constructor arguments follow declaration order. Use `@` to escape a C# keyword. Each record name must describe one layout and differ from its field names.
- One schedule evaluates prerequisites and fields in declaration order, sharing completed values. Only success writes the constructed record. A fault returns its status with the whole output reset to `default`, including any earlier fields.
- This export accepts a single unguarded record publication. Input and result records use the verified [record layout](../Computation/RecordLayout.cs) with host-sized leaf storage and up to 32 levels. The input can also be a scalar. Supported leaves are `bool` and the eight fixed-width integers from `sbyte` through `ulong`. Guarded field calculations and counted loops use the [numeric schedule](../Library/NumericLoops.cs), including signed ranges, nested loops and numeric loop state. Legacy folds and result wrappers are outside this export.
- Private [fixed-width columns](../Library/NumericTarget.Columns.cs) and embedded byte tables can supply fields and loop captures. A changed row belongs to its own version. The caller sees the declared fields, with no public storage types or extra array arguments. The [column checks](../PipelineChecks/RecordCilChecks.Columns.cs) include an invalid table on a skipped path and an out-of-range lookup after an earlier successful call.
- Use one generated assembly per client reference. The `compile-plan --target cil,wasm` scalar DLL and Wasm interface are unchanged. The typed export targets managed .NET only.

Run `dotnet run -c Release --project Experiments/PipelineChecks -- --records` for [typed record and loop checks](../PipelineChecks/RecordCilChecks.Loops.cs). Run `python3 -B Experiments/PipelineChecks/check.py` to also build the standalone C# clients.

### Read nested collections from a typed C# client

The [fare calculation](../FareConsumer/Fares.gv) selects a route and sums its segments. Each route has its own array length. The [C# caller](../FareConsumer/Program.cs) passes a `Booking` and receives a `Fare` containing a `Trip`. It checks the result after overflow, a missing route and an invalid rate.

```sh
work=$(mktemp -d)
./give plan Experiments/FareConsumer/Fares.gv > "$work/fares.json"
./give build-record "$work/fares.json" "$work/kernel"
dotnet run -c Release --project Experiments/FareConsumer -p:KernelDir="$work/kernel"
```

Route 1 costs 204 cents for 17 miles. Route 0 costs 21 cents for 7 miles on the next successful call. To link the same client with Native AOT, use `dotnet publish Experiments/FareConsumer -c Release -p:PublishAot=true -p:KernelDir="$work/kernel"` with the platform's native toolchain.

The [CIL emitter](../Library/NumericTarget.NestedColumns.cs) can keep nested arrays in private columns for both numeric and record results. It carries a reference to the selected immutable version in a local. An append pays for the full encoded child and its length prefix. A replacement releases only the replaced payload. A malformed inner column fails when an operation first needs its schema. The [tests](../PipelineChecks/RecordCilChecks.Nested.cs) compare reopened models with checked execution.

This path keeps public array fields, loop-carried column edits and text columns outside the export. The compiler checks the complete model and reports unsupported operations before publication. Nested literal indexing and control expansion are bounded separately from runtime row counts. The joint numeric CIL and Wasm export retains its common capability check.

### Borrowed byte input

The [sensor example](../SensorConsumer/README.md) shows a synchronous call on a stack-allocated slice. When the sole Give parameter is `bytes`, `build-record` exports `int Run(ReadOnlySpan<byte> input, out T value)` with the generated result struct in place of `T`. The v2 manifest identifies the input as `bytes`. Keep the memory stable throughout the call. The generated method reads the supplied window directly without copying or retaining it.

- `ByteCount` uses the supplied length. Inputs over 1,048,576 bytes return status 5 before any field evaluation, even for a calculation that ignores the data.
- `Slice` checks the requested range against its immediate parent. An invalid slice or bracket index returns status 3. An invalid explicit `ByteAt` index returns status 5. Only selected branches read bytes.
- Give computes any consumed count as part of the record. Check for status zero before using it. Failure clears every field.
- A counted loop can read the input by index. A `foreach` can scan the whole span or a checked slice. A loop can carry several numbers and stop early. Repeated result fields share the same completed traversal. A failed field clears the entire result.
- In a span-only scan, `for (var i = 0; i < ByteCount(data); i++)` establishes the range for `data[i]` and `ByteAt(data,i)`. The emitter reuses that bound for the same view. A shifted index or a different view still gets its own check.
- A private array row can carry the input as a `bytes` field for the duration of the call. Projecting that field preserves its original length and storage. The emitter rejects using borrowed bytes as a prevalidated column or reading an edited column as raw bytes.
- This path accepts one read-only input with numeric or Boolean result leaves. Buffer fields of type `bytes`, owned copies via `Retain`, writes and byte concatenation are outside this export. The scalar runner keeps its existing owned-input semantics.

### Canonical unsigned varints

For a full encode, decode and checksum in Give, see the [batch codec](../BatchCodec/README.md). Its experimental `build-batch` command can derive independent ranges from one fixed-stride input or check explicitly supplied pages. Both paths retain the ordered reduction.

Link [Give.Binary](../TypesBcl/Binary/VarInt.gv) with an ordinary consumer and use `build-record` or `build-writer`. The [matcher](../Library/VarIntLowering.cs) checks the linked operations, loop state, guards, completion order and constants. Changing the name of a helper has no effect. A different termination rule or field order needs its own proof. The checked plan and public .NET signatures stay unchanged.

```give
namespace Archive;
import Give.Binary;
public record Header { uint count; ulong size; int next; }
public Header main(bytes data) {
    var a = ReadVarUInt32(data, 0);
    var b = ReadVarUInt64(data, a.next);
    return Header(a.value, b.value, b.next);
}
```

The specialized reader accepts a sequence of 32- or 64-bit values at offset zero, optionally preceded by a single tag from `data[0]` with the first word at offset one. Return the tag if present, each value in order and the final absolute offset in a flat record. Read only the selected header. The caller checks whether a declared payload fits the remaining bytes. A missing tag reports Bounds (3). An incomplete, overlong or overflowing word reports Contract (4) and clears the output. A changed decoder uses its own loop and checks when the ordinary record emitter supports them.

The writer recognizes concatenations of `Byte` tags from int inputs, unsigned words from uint or ulong inputs, and an optional final borrowed payload. Its length can be encoded as `WriteVarUInt64((ulong)ByteCount(payload))`. The [emitter](../Library/Cil.VarInt.cs) uses the highest set bit to size each word, including the single byte for zero. It checks the total, capacity and overlap before storing any group. Other writer shapes still use the existing schedule with the same limits.

Run `dotnet run --project Experiments/PipelineChecks -c Release -- --writers` from the checkout to compare with checked evaluation, including [widths and malformed inputs](../PipelineChecks/WriterCilChecks.VarInt.cs) and [payload boundaries](../PipelineChecks/PayloadWriterChecks.Loops.cs).

## Caller-owned byte output

[Write and read a sensor measurement](../SensorWriter/README.md) with `./give build-writer PLAN.json NEW_DIRECTORY`. This managed .NET 10 export produces `GiveWriter.dll` and a `give.writer-cil.v1` manifest with plan and assembly hashes, the output bound and the capacity status. It can be referenced alongside `GiveRecords.dll`.

- Call `Give.Generated.Writer.Run(input, Span<byte> destination, out int written)`. A parameterless Give entry omits `input`. Input records use `Give.Generated.WriterValues`. Keep the count storage disjoint from the destination and give the method exclusive access to the buffer until it returns.
- A successful call returns 0 and replaces only the selected prefix. Any failure returns zero written and leaves every byte unchanged. Give statuses 1 through 5 take priority. Status 6 means the calculation succeeded but the destination was too short.
- Supply a pure checked plan with a numeric or Boolean scalar or record input, or no input, and one computed `bytes` result. Build bytes with `Byte(int)`, `ConcatBytes`, local bindings, `Require` and conditional expressions. `ByteCount` can use the selected length. The existing checked numeric operations and 64-input-leaf limit apply.
- Each bytes value must have a static upper bound of 256 bytes or fewer. Concatenation adds both bounds, even for a shared operand. Selection takes the larger bound. The 4,096 expansion limit includes the final stores and traversal of both alternatives. Version 1 rejects byte inputs. Unsupported operations, byte tables, retained views, columns and loops are rejected before deployment. This export has no in-place input or asynchronous mode.

### Borrowed payloads

[Write a variable-length message](../PayloadWriter/README.md) with the same `build-writer` command. A record with numeric or Boolean metadata and one top-level `bytes` field selects `give.writer-cil.v2`. The metadata struct omits that field. Call `Writer.Run(metadata, ReadOnlySpan<byte> payload, Span<byte> destination, out int written)`. The 64 input leaves include the payload. Keep both spans stable and the count separate for this synchronous call.

Version 2 bounds generated fragments at 256 bytes per value independently of borrowed data. The payload and each demanded result must fit 1,048,576 bytes. After Give checks and capacity, status 7 rejects any intersection of the input slice with the selected output prefix. Adjacent slices are allowed. The writer uses one bulk transfer per selected payload occurrence. Both versions leave the destination untouched on failure.

## macOS Native AOT library search

For `publish` and `publish-frozen`, only the macOS AOT `dotnet publish` child
gets additional `LIBRARY_PATH` entries. Explicit paths stay first. Give appends
existing `opt/openssl@3/lib` and `opt/brotli/lib` directories under
`/opt/homebrew` and `/usr/local`, checking the Intel prefix first on x86_64.
Homebrew is optional. Give leaves the shell environment unchanged.

If the linker cannot find `ssl`, `crypto` or a Brotli library, point the
command at directories containing the libraries for the target architecture.
For example, replace the two paths below with your local directories.

```sh
LIBRARY_PATH="/path/to/openssl/lib:/path/to/brotli/lib${LIBRARY_PATH:+:$LIBRARY_PATH}" \
  ./give publish tmp/intersection.json aot tmp/native
```

Before copying the executable to another Mac, inspect its dynamic dependencies
with `otool -L tmp/native/GiveApp`. The Homebrew .NET 10.0.10 build on Apple
silicon recorded absolute paths to OpenSSL and Brotli. The linker also
reported that the five libraries were built for macOS 26 while the executable
targeted macOS 12. A successful local run establishes neither availability of
those libraries elsewhere nor support for an older system. Verify the paths,
architectures and deployment versions on the destination.

Run `python3 -B Experiments/NumericHost/publish_paths.py` to check the
search order and diagnostics with a simulated publisher on any host.

## Frozen reader deployment

[Lookup](../../examples/tables/README.md#compile-a-numeric-reader) shows
how to compile a program whose data exceeds the ordinary inline limit.
Use `build-frozen`, `explain-frozen` or `publish-frozen` with the exact reader
approval. The manifest describes the dynamic input cells and the two
additional pins. [Pages](examples/Pages.gv) selects between a four-megabyte
table and a single marker. For mode 5, the four bytes it visits are
31, 31, 32 and 32. Stop at 31 for a result of zero, 32 for 62, or another
number for 126. Mode 2 distinguishes an out-of-bounds range from a valid
range too long to copy. Both failures are checked at their point of demand.

Run `python3 -B Experiments/NumericHost/frozen.py --aot` for the [host
checks](frozen.py). They delete the input deployment before exercising the
compiled hosts and compare all status and result cells with an independent
calculation. Omit `--aot` on a host without the required SDK packs.

## give.numeric.v2

The compiler selects v2 when the plan uses [primitive values](../DeveloperPreview/Language.md#integers-bits-and-characters)
or an indexed bit operation, including inside a loop. Check `api.json` for
the actual leaf and result types. The exported method and Wasm signature are
[the same as v1](#givenumericv1). The signed or unsigned meaning belongs to
the declared type.

| Declared type | Decimal row or result | Raw 64-bit cell |
| --- | --- | --- |
| `sbyte`, `short`, `int`, `long` | Signed integer within the stated width | Sign extended |
| `byte`, `ushort`, `uint`, `ulong` | Nonnegative integer within the stated width | Zero extended |
| `bit` or `bool` | 0 or 1 | 0 or 1, with separate model types |
| `char` | Unicode scalar number 0 through 1114111 excluding 55296 through 57343 | Zero extended |

For example, a maximum `ulong` travels as `18446744073709551615` in CSV.
A .NET caller passes the underlying bits with `unchecked((long)word)` and
reads the result with `unchecked((ulong)result)`. A Wasm caller uses
`BigInt.asIntN(64, word)` and `BigInt.asUintN(64, result)` after validating the
unsigned range. This describes transport only. A Give cast always checks
the mathematical value. Converting `-1L` to `ulong` raises overflow.

Try [Toggle](examples/Toggle.gv). A requested edit flips bit zero at the low
end or bit 63 at the high end. The input is unchanged when `toggle` is zero.

```sh
d=$(mktemp -d)
./give test Experiments/NumericHost/examples/Toggle.gv
./give plan Experiments/NumericHost/examples/Toggle.gv >"$d/plan.json"
./give explain-plan "$d/plan.json"
./give publish "$d/plan.json" wasm "$d/wasm"
printf '0,63,1\n18446744073709551615,0,1\n1,64,0\n1,64,1\n' >"$d/input"
./give batch "$d/plan.json" <"$d/input"
node "$d/wasm/run.cjs" <"$d/input"
```

Both programs print the following four rows.

```text
0,9223372036854775808
0,18446744073709551614
0,1
3,0
```

The [shared lowering](../Library/NumericPrimitives.cs) checks the declared
width on entry, on arithmetic and on explicit casts. It validates a bit
position before shifting. Index zero is the least significant bit and `^1`
is the high bit, independent of memory byte order. A replacement is a
demanded operand of the update. An unselected update never reads its index
or replacement. `primitiveChecks` in `explain-plan` identifies a schedule
that retains dynamic checks. Signed range proofs from v1 do not apply to
an unsigned 64-bit cell.

[The deployment tests](primitives.py) use independent integer calculations
for all eight widths, signed limits, dormant faults, Unicode scalar
validation, nested updates and both [FastId shuffles](../../examples/fastid/primitives/README.md).
Only the original shuffle uses v1. Its original plan, CIL and Wasm hashes
are checked on every run. Text and byte buffers still need another target.

## give.numeric.v1

The compiler accepts a verified scalar plan with zero or one parameter
and a scalar result. Inputs may be nested records. Cells are bool, int
or long, flattened in depth-first order, up to 64 leaves. The checked
batch reader enforces the [scalar schema limits](../Computation/ScalarPlan.cs).
Versions 1–8 allow 1 MiB. Current loop documents allow 16 MiB, including
the original file's whitespace. `api.json` contains the complete
input descriptor, leaf types, result type, entry names and SHA-256 digests of
the exact plan, CIL image and Wasm image. The deploy command installs only
the selected target. Choose `compile-plan --target cil,wasm` to retain both images.

- The CIL library exports `int Give.Generated.Numeric.Run(long[] input, out long value)`.
  It has no Give runtime dependency. The normal .NET host references this DLL
  directly. AOT links the same generated CIL ahead of time. JIT publication
  is framework-dependent by default. To reproduce the offline lab use
  `NUGET_PACKAGES` pointing at the populated platform cache,
  `GIVE_RUNTIME_VERSION=10.0.16` and `GIVE_NUGET_SOURCE` pointing at an
  empty local feed directory. Setting the version requests self-contained JIT.
- The Wasm module exports `run(i64, ...) -> (i32, i64)` with one argument per
  leaf. It has no imports or mutable globals. A kernel that reads immutable
  byte tables uses private, fixed-size memory initialized at instantiation.
  Other kernels use no linear memory. The Node host only
  frames rows, checks the signed 64-bit transport and formats results. JS
  callers must check input width before passing BigInt to Wasm.
- The checked batch host interprets the verified scalar plan with all checks
  enabled. The existing JS scalar interpreter reads the same plan independently.

[Lowering](../Library/NumericTarget.cs) supports constants, copies, record
input projections, signed checked arithmetic, bitwise operations, shifts,
rotations, widening, narrowing, comparisons, Boolean conversion, lazy selection,
guards, successful completion and Require. Both emitters use the same
[structured instructions](../Library/NumericInstructions.cs). Every input is
validated first. An unused Boolean with value 2 still fails with status 5.
A completed calculation is available after a join when both paths completed
it. Only a subsequent request on a path with uncertain availability needs
a readiness flag. A failing demand exits immediately.

A [proof](../Computation/ScalarProof.md#checked-numeric-demand) can establish
that a check always succeeds. It cannot discard operand demand or an ordered
prerequisite. A successful constant expression with no completion edges can
supply a bound. [A comparison pair](../Library/NumericComparisons.cs) on one
subject can become one unsigned interval comparison. For example, the upper
bound in `x >= 0 && x <= (Widen(1) << 32) - 1` folds to 4,294,967,295.
A calculation of `x` that might fault is still requested. A dynamic upper
limit runs only if the first comparison succeeds. Source and directly
authored plans use the same decisions.

### Immutable column edits

The numeric CIL and Wasm targets can lower `Append` and `ReplaceAt` for the eight fixed-width integers, `bool`, `bit` and `char`. A selected edit validates the original column and the new element, checks the index or capacity and leaves the old value available. An edited value can be read or counted. It cannot escape as a mutable array. Branches can have different lengths but must start from the same bytes and element type. The planner allows at most 32 edits on one path.

When the index and lengths are known, both emitters remove proven comparisons without skipping checks on the value producer. For 64-bit elements, a separate marker records whether the selected edit supplied the result. Every possible value, including 4,294,967,296, stays available as data. Dynamic indices keep their checks. A captured version may be read inside a compatible loop. Editing the column in a loop step still reports `GV3010`.

For example, `ReplaceAt(Base, 1, 12 / n)[0]` reads the original row zero. When the column is valid and the index is within the original rows, the emitter can decode that value once at build time. The division still runs and can fail. This applies only to a literal index after a linear sequence of appends or replacements at other fixed indices. A dynamic index, chosen version, loop or frozen table retains ordinary loading. See the [constant row checks](../NumericWasmChecks/constant-row.cjs) and [Series application](../PipelineChecks/FixedBaseRowCilChecks.cs).

After building `Experiments/Library` and `Experiments/NumericHost` in Release, run the [fixed edit](fixed_edits.py), [integer](../NumericWasmChecks/integral-edits.cjs), [Boolean](../NumericWasmChecks/boolean-edits.cjs) and [branch](../NumericWasmChecks/edit-joins.cjs) checks. The Node scripts each take a fresh output directory. These controls test exact values, typed failures, bad ABI input and demand across version changes.

### Immutable table reads

Run `./give test Experiments/NumericHost/examples/Fares.gv`. The [example](examples/Fares.gv) has two fare schedules. Query 0 gives the total, 1 counts zones and 2 reads a raw fee by table index. `printf '0,1,2,0\n'` is a batch row for two standard rides in zone 1, returning `0,20`. Express zone 2 is out of bounds. Zero rides leave the zone lookup dormant.

Numeric targets support `ByteCount`, `ByteAt`, bracket reads, slices and retained views backed by immutable table constants. The selected branch supplies the origin and length. The shared planner evaluates guards and prerequisites before access, verifies the range using wide intermediates, and charges branches to the expansion budget. Invalid brackets report status 3. Direct `ByteAt` retains status 5. Unsupported dynamic byte sources fail with `GV3010` before publication. Neither the public numeric signature nor its version selection changes.

`./give explain-build Experiments/NumericHost/examples/Fares.gv` includes `numeric.tableReads`, the number of emitted load sites. Two sites may read the same data. CIL stores one copy of each distinct accessed payload in private initialized data. Wasm uses a single active segment with no exported memory or stores. Both use checked offsets. No empty payload needs a load. The [Wasm controls](../NumericWasmChecks/check.cjs) verify layout, repeated calls and no-table identity. [The deployment check](check.py) exercises 289 rows through each target.

Counted loops can run directly when each step carries a single
`bool`, `int` or `long`. Version 2 also accepts the other integer widths, `bit` and `char`. See [counted loops](#counted-loops) below.
Text, views, byte iterations, historical folds, nonnumeric loop state,
recovery, tagged or record outputs and host hooks need other execution profiles.
GV3010 names the unsupported operation or type before publication. GV3011
reports a structured lowering larger than 4,096 expanded activities. There is
no interpretation fallback. Legacy [PlanWasm](../PlanWasm/) uses a different
integer contract and cannot replace a checked scalar deployment.

Run `python3 -B Experiments/NumericHost/check.py --aot` for deployed CLI
differentials against a host oracle. Each JIT deployment runs the complete
input twice. The first process inherits the host settings. A fresh process
runs the same files with `DOTNET_EnableHWIntrinsic=0`. Both must match every
expected status and value, including valid rows after a fault. Only the
second process gets the override.

On Windows, run `py -3 -B Experiments/NumericHost/check.py --aot` from the
checkout root. Put Git for Windows' `sh.exe` on `PATH` and make sure
`python3` is available on the shell's `PATH`. The checkout's `give` script
uses `python3` for project tests and publishing.

[PipelineChecks](../PipelineChecks/)
also loads generated CIL in process and compares both generated targets,
checked and proof-guided .NET, and independent JS on edge and randomized cases.

## Check the repository projects

The regular architecture check starts with the [manifest inventory](projects.py). To run that step alone, use Python 3.10 or newer at the checkout root.

```sh
python3 -B Experiments/NumericHost/projects.py --check-manifests
```

This checks every manifest against an explicit route and its adjacent source file. It catches unregistered additions even inside an existing lesson, missing projects, conflicting roles and a manifest redirected to a different sibling. It does no compilation or deployment.

Run the full inventory in a [clean copy](../DeveloperPreview/Release.md#reproduce-in-a-clean-local-copy). It publishes each supported numeric example in a temporary directory and compares both JIT runs and standalone Wasm with checked .NET. Add `--aot` to include Native AOT when the native packs are available.

```sh
mkdir -p tmp
python3 -B Experiments/NumericHost/projects.py >tmp/projects.json
```

If you have already built the matching Library and NumericHost projects in Release, add `--no-build` to reuse them. Each deployment still builds its own target in temporary storage.

The report covers every Give v3 manifest under `examples`, `Experiments` and `Benchmarks`. Read `counts` for the number of manifests by route and `rowsPerTarget` for the number of CSV rows checked on each numeric target. Both JIT runs share one deployment and one `jit` entry in `numericTargets`. The separate `legacyProfiles` section lists the older benchmark profiles.

Look up a project by its manifest path in `manifests`. For example, the entry for `examples/fares/Trip.gv.json` gives the route in `kind`, the input count in `rows` and the number of replies per status code in `outcomes`. The status counts add up to `rows`, including rejected inputs.

- `checked-numeric` programs run the same CSV rows on every target. Examples include 263 for [Rental](#close-a-rental-account), 158 for the [billing client](../IncursaCompatibility/Pinned/), and 246 for [Trip](../../examples/fares/Trip.gv). [Label Studio](../../examples/learn/LabelStudio/README.md) adds three 172-row callers that select different fields or require serial completion. The [HTTP checks](../Web/README.md#compare-the-three-label-programs) exercise the same three programs over loopback. The [temperature](../../examples/learn/Temperature/README.md) and [tile packing](../../examples/learn/TileShop/README.md) lessons each contribute two linked programs with 172 rows apiece. The [postage client](../../examples/refinements/Postage/) exercises a weight validator and both rate implementations in 172 rows. The [reading example](../../examples/learn/Readings.gv) accounts for 172 rows, including validation failures and zero samples. Each report records plan, input and output hashes and counts by status. Rows include signed and unsigned limits, malformed input and a valid row after an overlong one. Valid positive loop counts stay at or below 80, including the third field of the `Fare` record. [Focused tests](check.py) exercise long loops and early exits.
- `record-pipeline` and `segment-pipeline` projects have CIL image and runtime hashes matching the build explanation. [Pipeline checks](../PipelineChecks/) cover execution separately.
- `scalar` plans report the numeric target limitation with `GV3010`. The [page reader](../TypesBcl/Binary/Pages.gv) tracks its position and total through a loop over input bytes. Other examples include `Adjustments`, the [text key parser](../TypesBcl/ScalarText/checks/Key.gv) and the [substring client](../TypesBcl/ScalarText/checks/Find.gv). `Find.main` accepts a record argument, so the inventory checks it through the scalar linker.
- `entry` programs require host bindings. Examples include the three [Console clients](../../examples/learn/ConsoleLibrary/README.md).
- `library` manifests contribute to pinned modules. The calendar and [HTTP protocol](../TypesBcl/Http/) checks compile their callers from source and pinned imports. The HTTP check compares five local inspection routes, including header lookup and request construction. It sends no requests.
- `package` clients build identical entry packages from source and pinned imports. [Receiving and Gate](../../examples/collections/receiving/README.md) use a private index of tag lists and a public union result. The [trivia client](../../examples/collections/trivia/README.md) passes variable-length collections inside token rows. The [batch client](../../examples/collections/batches/README.md) uses separate Station and Review libraries to pass a report with two arrays. The [parcel desk](../../examples/collections/growth/README.md) binds both `Give.Sequences` and `Give.Stacks`. The [stock inventory](../../examples/collections/inventory/README.md) imports `Length` and `Give.Collections` to store a `Page<Inches>` in an experimental `give.entries.v19` package. Its [second application](../../examples/collections/inventory/reuse/README.md) imports a forwarder. Both the forwarder and lookup library use `give.module.v37`. The [growing inventory](../../examples/collections/inventory/grow/README.md) uses the original `Series` and `Length` pins. The inventory checks the direct dependency lists, every stale pin and source agreement. Three select `Incursa.FastDigits.Digit` explicitly. Two exercise generic predicates. [SearchText](../TypesBcl/ScalarText/checks/SearchText.gv) checks all three routes for first match, containment and last match. The [meter display](../../examples/collections/readings/README.md) calls a two-file library with a private generic traversal. [Bookshop](../LibraryDesk/README.md), [Museum](../LibraryDesk/Museum/README.md) and [Shipping](../ShippingQuote/README.md) add six clients, including an ordered batch and a record result. Their retained packages require a host. The inventory checks the selected read contracts for these five read-only clients and both bin supplier programs without granting access. It also verifies that editing the tariff changes the quote plan but preserves its carrier contract.
- `proof` inputs round-trip canonical `give.theorems.v1` evidence. Colocated modules must embed those exact bytes. Imported theorems must check against both source and pinned predicates.
- The `rejected` [calendar probes](../IncursaCompatibility/CalendarShift/Probes/) must produce no plan. The floating-point probe requires `GV2003` for `double` and the nullable probe requires `MS1001` for `?`.

### Read the routes

- All 16 [fare callers](../../examples/fares/Loop.md) link against the tariff pin. `Trip` has a numeric input record. The other 15 include byte sequences. The eleven [warehouse callers](../../examples/warehouse/) use three distinct `Handling` pins, starting with the original pick duration function, then adding limits and finally the repair policy. These 26 byte-input callers all link and reject stale pins before the numeric check reports `GV3010`. Run the loop exercises for checked execution and scheduling evidence.
- The [bin inventory](../../examples/collections/inventory/bins/README.md) uses the same Desk against several implementations. The [typed key](../../examples/collections/inventory/bins/typed/README.md) declares equality. The [indexed key](../../examples/collections/inventory/bins/typed/frozen/README.md) also declares an ordinal. Each version builds Desk and Counter from source and pins. Counter’s `indexed` result and the supplier’s `typed` result record the alternative builds without counting the callers twice. The supplier check compares the required read contract without granting a read.
- [Picking](../../examples/collections/sets/README.md) uses `Give.Sets` and the original equality-only bin owner. The inventory compares the source and pinned `Picking.main` packages and checks each stale pin separately. The seven saved cases exercise duplicate picks, new stops and invalid identifiers.
- A numeric CSV refusal can still have a typed C# route. See `typedExport` on [Move](../../examples/periods/Reschedule.md), the [sensor reader](../SensorConsumer/README.md), the [sensor writer](../SensorWriter/README.md) and the [payload writer](../PayloadWriter/README.md). The inventory builds each DLL and verifies the input, output, API version and hashes against the plan. [PipelineChecks](../PipelineChecks/) tests the C# callers.

When adding an example, register its exact manifest in `STANDALONE`, a module group or `SCOPED`. For scoped projects also provide the actual binding and checks in `package_projects`. Use `SOURCE_ALIASES` for intentional filename differences such as the Prices build manifests. The inventory gives source-only `Give.Characters` files temporary manifests without counting them as projects.

The inventory packs `Give.Text` three ways. `Key` keeps its original `Ordinal` and `Fields` pin. `Find` and `SearchText` use those sources plus [Substring](../TypesBcl/ScalarText/Substring.md). The minimal import example stays separate. Each v22 module must record exactly its direct import and digest. The linker receives the full chain. Each supplied pin is also changed individually and must be rejected.

The inventory builds the compiler and checked host once, then reuses those outputs to run the checked program and publish each target. Each program still gets its own deployment and hash checks. The [focused suite](check.py) also exercises the public `give batch` and `give publish` commands.

The inventory checks agreement with the reference and records no timings. The independent expected answers in the [deployment suite](check.py) also catch errors that a reference and target could share.

## Counted loops

From the repository root, use a new publication directory for each command.

```sh
mkdir -p tmp
./give plan examples/learn/Savings.gv >tmp/savings.plan.json
./give publish tmp/savings.plan.json wasm tmp/savings-wasm
printf '0\n65537\n1000000\n' | node tmp/savings-wasm/run.cjs

./give explain-build examples/learn/Orders.gv
./give test Experiments/NumericHost/examples/Restock.gv
./give plan Experiments/NumericHost/examples/Restock.gv >tmp/restock.plan.json
./give publish tmp/restock.plan.json jit tmp/restock-jit
printf '6,4,1,10,3,1\n1,-1,0,17,0,0\n2,-1,0,17,0,0\n' | tmp/restock-jit/GiveApp
```

[Savings](../../examples/learn/Savings.gv) returns `0,0`, `0,327685` and
`0,5000000`. [Orders](../../examples/learn/Orders.gv) uses an inner
subtotal for each row. Its inspection report has two back edges. The
[Freight](../../examples/learn/Freight.gv) plan passes two nested field
references to a step, charging seven for the first parcel and four for
each additional parcel. The [Restock](examples/Restock.gv) input columns are days, closure day, holiday,
initial stock, stores and approval. The step reads closure, holiday and approval directly from `plan`. The first row returns `0,130`. It adds
40 pieces on days 0, 2 and 3, then stops on day 4. In the second row the
only day is a holiday. Even with no stores and no approval it returns
`0,17`. One extra day makes approval mandatory. The contract fails with
`4,0` before the division can fail.

[Dispatch](examples/Dispatch.gv) takes a batch with two nested records.
The five columns are days, enabled, cost, divisor and stamp number.
The rate uses a signed 64-bit cost. The [reader test](examples/dispatch.cjs)
checks the exact visit sequence as well as each result with proofs on and off.
Run `./give test Experiments/NumericHost/examples/Dispatch.gv` for the typed requests.

| Input row | Output | Reason |
| --- | --- | --- |
| `4,1,342,9,1` | `0,152` | Four days at 38 each. |
| `2147483647,0,9,0,3` | `0,0` | One visit, then a break before division. |
| `0,1,9,0,0` | `0,0` | A valid stamp and no visits. |
| `0,0,0,0,-1` | `4,0` | Stamp validation fails before opening the loop. |
| `1,1,9,0,1` | `2,0` | The first visit needs the zero divisor. |

The [shared schedule](../Library/NumericLoops.cs) emits a counted loop at
the call site. It evaluates an explicit start, then the exclusive bound,
then the initial state, even for an empty interval. Step arguments refer
to the prior state, current signed index and original outer producers. A new visit resets its own cached
values while retaining outer completions. Nested steps follow the same rule.
Each admitted visit demands the terminal completion edges, the stop decision
and the next value, in order. A stopping visit commits that next value.
Arithmetic checks remain enabled throughout a loop plan.

This is a deployment capability of the existing [loop](../ModelLanguage/Loops.md)
and [block](../ModelLanguage/Blocks.md) scalar plans. The manifest, public
method and Wasm signature stay unchanged. The compiler verifies even dormant
bodies against the numeric subset. Both the specialized slot count and
control expansion must fit 4,096, and recursive lowering requires sufficient
compiler stack. A failed build reports GV3010 or GV3011 before publication.
The maximum visit count is the positive distance from start to end.
The generated code compares the signed endpoints directly so the distance
can exceed `int.MaxValue`. The legacy `Fold` ceiling of 65,536 has no role here.

[Duty.gv](examples/Duty.gv) charges up to seven days starting on a supplied
date and skips a holiday. Run `./give test Experiments/NumericHost/examples/Duty.gv`.
Starting at 2, ending before 6 and taking day 4 off leaves three billable
days. With opening balance 10 and three workers, the result is
`10 + 3 * (120 / 3) = 130`. An empty week never demands the division.
The [independent calculation](check.py) uses unbounded integer distances.
The [JS reader](examples/duty.cjs) checks the actual visit counts as well.

### Close a rental account

Run `./give test Experiments/NumericHost/examples/Rental.gv`. The
[function](examples/Rental.gv) returns a
[bounded call](../DeveloperPreview/Language.md#finish-with-a-bounded-call)
on each day. An opening balance of 1,000 and a daily fee of 120 shared
by three people give balances of 1,050, 1,100 and 1,151. Each day uses
the preceding balance. Only the daily share can be reused.

The [reference calculation](check.py) checks intermediate integer
operations before accepting the final balance. In particular, adding
interest to `2147483647` fails before a zero divisor in that day's fee.
The [JS driver](examples/rental.cjs) checks visit accounting separately.

### Carry several numbers through a loop

[Packing](examples/Packing.gv) advances a position by one or two stations
and counts crates separately. It skips a gap, stops at eight crates and
uses the worker count only if there is something to charge. Run
`./give test Experiments/NumericHost/examples/Packing.gv`. With stations
0 through 4, a gap at 2, an opening balance of 10 and three workers, the
two pairs cost 80. With only the gap and no workers the answer stays 10.

The [state analysis](../Library/NumericState.cs) starts from the stop test,
required completions and visible projections. It follows the next values
back to earlier fields until no new fields are needed. A field the loop
can't use needs no storage. All live fields read the previous snapshot
before any staged value replaces it. This also works for a swap.

The generated code may calculate a pure numeric field early and keep a
failure private with that value. Overwriting it discards that failure.
Reading it delivers the failure at the point of use. An earlier mandatory
operation can still fail first.

A field can depend on another loop. The [demand check](../Library/NumericState.Demand.cs)
can follow a chain of required first operands back to the same field in
the prior visit. Without an early exit or ordering edge, the first
request for that field then needs every update in order. That allows a
nested calculation inside the update. When every live field instead
starts from a projection of one earlier loop, the compiler can request
that producer once and keep its individual field failures deferred.

A choice between fields of the same loop can share its producer. The
compiler evaluates the selector first. It can look through nested tests
only if those tests are total and consume no loop visits. A failed
calculation in a field stays private until a read selects that field.
The [projection checks](../PipelineChecks/NumericProjectionChecks.cs)
cover an unused field, a failing selector, a skipped loop, two producers
with different input contracts and the number of emitted loop sites.

A replacement that drops the old value can make earlier work unnecessary.
The compiler still refuses a nested traversal with `GV3010` if it can't
prove the traversal is needed at that point. See the
[failure-order checks](../PipelineChecks/NumericStateChecks.cs) and
[packing checks](examples/packing.cjs).

The generated method is synchronous. It has no callback for cancellation,
per-visit observations or host quotas. Use the [interpreter](../MapExecution/IterationCursor.cs)
when a request needs these controls. Publishing a numeric kernel never
authorizes any entry or provider.

[Model checks](../PipelineChecks/NumericLoopChecks.cs) exercise explicit stop
and next pairs, guarded prerequisites, repeated calls, delayed failures,
flag lifetime, 64-bit arithmetic, expansion rejection and overflow immediately
after visit 65,536. A direct step counts visits and fails if it sees a
surplus one. [Deployment checks](check.py) compare pre-existing lesson plan
hashes, inspection and all published targets against independent results.

## Explain the generated code

```sh
mkdir -p tmp
./give explain-build examples/print/Booklet.gv
./give plan examples/print/Booklet.gv >tmp/booklet.plan.json
./give explain-plan tmp/booklet.plan.json
```

Both commands validate and emit in memory. They print a `give.lowering.v1`
report without installing a deployment or invoking the program. The `api`
object matches the deployment manifest, including hashes of the exact
input bytes and generated images. Changing JSON whitespace can change
the plan hash. Assembly and module sizes are file sizes before linking.

For a numeric build the `numeric` section gives the following details.

- `wrappingWords` lists [unsigned modular operations](../TypesBcl/Binary/README.md#schedule-a-pulse-across-counter-rollover)
  selected for emission. Each item gives the output `slot`, `operation`,
  `width` in bits and the ordered operand slots `left` and `right`.
  A site inside a branch may execute zero times.
- `inputCells` counts the validated scalar snapshot. `scratchCells` counts
  other 64-bit locals, including any readiness flags. `readySlots` names
  the schedule slots that need these flags. Main keeps the original numbering.
- For counted plans, `iteration` reports specialized slots, static back
  edges and a row per lowered call. Its `stepSlots` maps the step's one-based
  local slots to schedule slots in order. The first two are state and
  index. An explicit range also reports `start`, with `bound` as its
  exclusive end in step slot 3. Captured parameters map back to outer producers. `reset` lists the
  visit-local flags cleared at each entry. Neither the site count nor
  `backEdges` reports the number of visits at runtime.
- `expandedActivities` uses the same budget counter as GV3011. It counts
  lowering visits including control splits. `instructions` and `branches`
  count the shared instructions and structured conditions before target
  encoding. `directComparisons` counts two-operand comparisons feeding
  conditions directly. `intervalTests` counts combined bounds.
- `checks` identifies proofs for arithmetic, narrowing and contracts.
  `closedExpressions` lists successfully evaluated constant expressions
  at analysis time, including any dormant ones. Decimal strings preserve
  exact 64-bit values. These facts describe the verified graph.
- `failureExits` counts emitted failure sites by status in the shared body,
  including input cell checks. The CIL array null and length tests run
  before that body. A status may have several sites. A trace is needed
  to identify what actually ran for a particular input.

Record and segment pipelines show their CIL deployment and runtime
dependency. Unsupported features give the same error as a build. The
[wrapping library emitter](../Library/Cil.md#inspect-the-emitted-method)
has its own inspection format and arithmetic contract.

## Check a failure at the deployment boundary

[Quote.gv](examples/Quote.gv) is a numeric probe based on the fee and denial cases in the [independently authored model](../ModelLanguage/). Approval is a Boolean input here. There are no host callbacks. The fee is added in signed 32-bit arithmetic. Widening after that operation preserves any overflow. An approved request first requires a nonnegative amount, then divides the widened price by a signed 64-bit divisor and shifts the signed quotient right. A denial returns −1 without demanding any of those calculations.

```sh
mkdir -p tmp
q=$(mktemp -d "$PWD/tmp/quote.XXXXXX")
src=Experiments/NumericHost/examples/Quote.gv
./give test "$src"
./give plan "$src" >"$q/quote.json"
printf '%s\n' '1,100,1,0' '0,2147483647,0,64' '1,2147483647,0,64' \
    '1,100,0,64' '1,100,1,64' '1,-1,0,-1' '2,100,1,0' '1,100,-2,1' >"$q/input"
./give batch "$q/quote.json" <"$q/input"
./give publish "$q/quote.json" wasm "$q/wasm"
node "$q/wasm/run.cjs" <"$q/input"
```

Both readers must give the following statuses and payloads in order.

```text
0,105
0,-1
1,0
2,0
3,0
4,0
5,0
0,-26
```

The third row detects overflow before division by zero. The next two rows isolate the divisor and shift checks. The sixth fails the contract before division. The seventh is an invalid Boolean, rejected at the transport boundary. The last valid row still completes. The [deployment check](check.py) exercises these cases and more with JIT, Wasm, checked .NET and, with `--aot`, Native AOT. It checks actual installed image hashes and the complete API. The [independent JS reader](examples/check.cjs) also exercises the typed rows with proofs on and off. CSV framing, including UTF-8 bytes outside the ASCII decimal grammar and recovery from overlong rows, belongs to the hosts.
