# Call a Give component

Use the CLI to try a pure function or run saved tests from the checkout.
Use the .NET API when an application already has typed records in memory. For an all-Give caller, use the [two-library example](../../examples/collections/trivia/README.md).
For a union, use [named alternatives](alternatives/README.md) with `PublishedCase`. The inspector exposes the declared cases and payloads. A payload can contain a [collection of records](parcels/README.md) or a [typed reference](../../examples/collections/assembly/README.md).
For an entire table on the command line, see [Close the day's sales](../../examples/collections/orders/README.md).

## Run and test a function from the checkout

You can ask Give what a function accepts, save a whole result and check
the next function without writing an adapter. Use a shell from the root
of this checkout with the .NET 10 SDK.

```sh
t=examples/collections/trivia
./give inspect --component Highlights.Width --source "$t/Tokens.gv" "$t/Highlights.gv"
./give test --component Highlights.Width --source "$t/Tokens.gv" "$t/Highlights.gv"
tmp=$(mktemp -d)
printf '"3"\n' | ./give run --component Tokens.Sample "$t/Tokens.gv" - > "$tmp/sample.json"
./give run --component Highlights.Width --source "$t/Tokens.gv" "$t/Highlights.gv" "$tmp/sample.json"
```

Expect the input type `Tokens.LexResult`, the output type `int`, three
passing cases and the result `"11"`. The [saved cases](../../examples/collections/trivia/Highlights.gv.tests.json)
include a negative start offset. Its owner rejects the record with
`Contract`, even though `Width` only reads the text.

For a single execution, [Layout.gv](../../examples/collections/trivia/Layout.gv)
calls the functions directly. Its intermediate values stay typed in
memory. You can pass an approved dependency by its exact digest.

```sh
./give pack Tokens "$t/Tokens.gv" > "$tmp/tokens.json"
pin=$(shasum -a 256 "$tmp/tokens.json" | cut -d' ' -f1)
./give test --component Layout.main --source "$t/Highlights.gv" --module "$tmp/tokens.json" "$pin" "$t/Layout.gv"
```

All nine cases should pass. Only the CLI boundary uses JSON. The module
file in this example describes a verified library. It holds no invocation
data.

- Select a public function by its full name. The last source argument must
  declare it. Each source requires an adjacent `give.project.v3` file.
  Supply dependencies explicitly with `--source` or `--module FILE SHA256`.
- For `run`, give a file containing one JSON value or use `-` for stdin.
  Use canonical decimal strings for integers and bits, a single scalar
  for a character, strings for text, JSON booleans, canonical base64 for
  bytes and an array of strings for lines. Collections use JSON arrays.
  A record looks like `{"type":"Tokens.Trivia","fields":{"start":"1","text":" "}}`.
  Its keys are case sensitive. Read `inspect` for the full field and
  element types and the upper bound on rows. A variable-width field can
  reach its storage limit sooner.
- For `test`, the default file is `SOURCE.gv.tests.json`. Use
  `--cases FILE` before the source for another function in the same file.
  Each of 1 to 256 `give.tests.v1` cases has an `input` and either a
  `value` or a named Give `failure`. Both checked and prepared runs have
  to match. A malformed value, host stop or exhausted quota fails the
  command even if the case expects `InvalidValue`.
- `--call-limit N` and `--iteration-limit N` set separate per-execution
  limits for `test` and `run`. Defaults are 65,536 calls and 100,000
  visits. The next execution starts with fresh limits. Command input
  and output documents are bounded to 16 MiB each. Before encoding, a
  result can contain at most 8,388,608 units as counted by `TryRun`
  below. A failed run emits no result.
- This checkout route handles pure programs. For an explicitly approved
  lookup, use the [separate local table workflow](../../examples/collections/inventory/bins/supply/README.md).

## Run saved cases in a folder

The [queue exercise](../Editor/Inventory.md#test-a-function-that-returns-whole-queues)
uses **Give: Test Component** with one caller and editable libraries. Bind
the saved sources and confirm the qualified name in the input box. The
folder command reads `CALLER.gv.tests.json` (up to 1 MiB). A library
can have zero service entries. You can still navigate its declarations.
Selecting a component checks its full signature afresh before reading
the cases. Both commands
compare the typed result in declaration order. An array count difference
points to `.length`. A different alternative points to `.case`. For long
text the report shows an excerpt around the first difference. No custom
host, pin, execution budget or test path is accepted by the folder command.

## Check an interface before upgrading a library

Save the public shape of one operation. Compile it again against a pinned
copy of its dependency and compare the two shapes.

```sh
s=examples/collections/trivia
work=$(mktemp -d)
./give inspect --component Highlights.Width --source "$s/Tokens.gv" "$s/Highlights.gv" > "$work/width.json"
./give pack Tokens "$s/Tokens.gv" > "$work/tokens.json"
pin=$(shasum -a 256 "$work/tokens.json" | cut -d' ' -f1)
./give check --component Highlights.Width --against "$work/width.json" --module "$work/tokens.json" "$pin" "$s/Highlights.gv"
```

The check succeeds. Now rename a field in a temporary copy of the type.
The caller still compiles because it only reads the comment text.

```sh
cp "$s/Tokens.gv.json" "$work/"
sed 's/int start;/int offset;/' "$s/Tokens.gv" > "$work/Tokens.gv"
./give check --component Highlights.Width --source "$work/Tokens.gv" --against "$work/width.json" "$s/Highlights.gv"
```

Expect `GV2140` at `offset` in the copy of Tokens.gv. The first field of
`Tokens.Trivia` was `start`. The diagnostic uses the current declaration.
A source inside a verified module is labeled `Pinned source` with its
virtual file and line. A removed field points to its enclosing declaration.

* `check --component` binds one public operation without invoking it.
  Add `--against FILE` to compare the JSON produced by `inspect --component`.
  The snapshot supplies no source, dependencies, executable code or grants.
* The comparison checks the operation name, input, output, qualified types,
  field names and types, alternatives, array element types and capacities.
  Preserve field and alternative order when saving the snapshot. Positional
  constructors use that order. Indentation and the order of entries in
  the top-level type table don't matter. Ordinary input objects can still
  supply fields in any order.
* A pass establishes the same public data shape. A validator, calculation
  or private representation can change without changing that shape.
  Retest the behavior with `test --component` and review the new dependency
  pins before accepting them. For an intentional change, inspect the new
  interface, review the differences and save the new version.

## Pass a group to another function

[Receiving and Gate](../../examples/collections/receiving/README.md)
accept an array of arrivals. Receiving keeps a private index that maps
dock names to tag lists. Gate calls Receiving and inspects the public
shipments, including an independent `ulong[]` per dock. JSON is confined
to the terminal commands in the lesson. The [typed caller test](../DictionaryExamples/Shipments.cs)
also supplies an array of records directly, receives the groups, and
checks a `PublishedCase` that distinguishes a zero tag from no repeat.

## Bind a function once

Reference [Monad.Compiler](../../Compiler/Monad.Compiler.csproj) from a .NET 10
project in the checkout. The following C# code uses the existing
[Tokens.gv](../../examples/collections/trivia/Tokens.gv) and
[Highlights.gv](../../examples/collections/trivia/Highlights.gv) from the
repository root. Give declares the types and runs the calculations.

```csharp
using Monad.Compiler;
using Monad.MapExecution;

var folder = "examples/collections/trivia/";
var tokens = GiveProject.LoadStandalone(folder + "Tokens.gv").SourceText;
var highlights = GiveProject.LoadStandalone(folder + "Highlights.gv").SourceText;
var sample = GivePackage.BindComponent<int, LexResult>("Tokens.Sample", [tokens]);
var width = GivePackage.BindComponent<LexResult, int>(
    "Highlights.Width", [highlights, tokens]);
var original = sample.Run(3);
Console.WriteLine(original.Tokens[1].Leading.Length);
Console.WriteLine(width.Run(original));

[GiveRecord("Tokens.LexResult")]
public sealed record LexResult(Token[] Tokens);
[GiveRecord("Tokens.Token")]
public sealed record Token(string Text, Trivia[] Leading);
[GiveRecord("Tokens.Trivia")]
public readonly record struct Trivia(int Start, string Text);
```

Expect 3 trivia items and a total width of 11 UTF-16 code units, including
the separate eight-unit comment. The host sees the actual strings, records
and arrays. No delimiter, JSON or column parser is involved in a call.

To keep a previously approved library, load its exact bytes with
`GiveModule.Read(bytes, expectedSha256)` or use `GiveModule.ReadMany` for
a dependency closure. Supply that pin as the third argument to
`BindComponent` and omit the corresponding library from the source array.
The selected function lives in an editable source unit. The bound handle
keeps its original inputs. Bind again to pick up edits.

## Type checks

- Use a public pure function with one ordinary parameter. Records and all
  their fields must be concrete and public. Use the original declaring
  namespace in `GiveRecord`, including on imported children.
- Give each CLR record one public positional constructor. Match property
  and parameter names in Give declaration order. Only the initial letter
  may differ in case. Use exact CLR element types and one-dimensional
  arrays. Keep the public members when trimming. This reflection-based
  binder has no Native AOT publication guarantee.
- The handle's `Input` and `Output` describe the public names, record fields,
  array element types and capacities. For a dynamic caller, a record can
  bind as `PublishedRecord`. Use its full nominal type, exact Give field
  names and values of the declared types. A record array in a dynamic
  product is a `PublishedRecord[]`. Field order on input is immaterial when
  the values are keyed by name. The binder checks the names ordinally.
- A host supplies the entire input value. Give snapshots it and evaluates
  nested validators before the main function, even when the function
  ignores a field. Keep the caller's data stable during the copy. Returned
  arrays are detached. Editing one result cannot alter the next call.
- The boundary settles the whole result. In the [station example](../../examples/collections/batches/README.md)
  a Give caller can count readings while leaving a bad conversion dormant.
  Asking the host to publish the corresponding complete report observes
  the failure. No partial product is returned.

## Nesting and width limits

The [collection checks](CollectionFamily.cs) generate a leaf with a checked
Boolean and a calculated integer. Each parent stores a label and an array
of the next record type. A supplier builds the tree, passes it through a
generic identity and hands it to a second library. The tests run at 1, 2,
3 and 10 levels with empty, single and repeated children. Editable sources,
mixed dependencies and pinned libraries produce the same model per program.

Counting three outer children can skip the division in a leaf. Reading
that leaf or returning the whole product to .NET must observe a zero
divisor. A required validator still runs when its row is constructed.
Replacing a leaf with 17 leaves the original 10 intact. A freshly bound
stricter validator rejects the old value. Stale library combinations fail
before execution.

The [boundary checks](CollectionLimits.cs) change one limit at a time.
These numbers apply to the generated family in this checkout.

| Use | Largest passing case | First refusal |
| --- | --- | --- |
| Give consumer walking one level per local | 32 nested arrays, either declaration order | 33 arrays, `GV2087` |
| One expression beginning with `Build(n)` and ending in `.value` | 32 repetitions of `.children[0]`, either declaration order | The same 33-array layout refusal as the named path |
| Whole result through `BindDataComponent` | 32 containers, counting each record and array separately | 33 containers at host binding |

An array of records carries a separate length column. The checks read
255, 256, 257 and 512 fields, both directly and inside an array. The
compiler measures repeated row layouts before allocating their columns.

For example, 15 parent records, their 15 child arrays, a leaf record and
one outer array fill the host limit. A Give function that returns just an
integer can walk a deeper value internally. The 33-array check binds the
declarations alone. It measures the storage layout, independent of how a
caller writes the projection.

To isolate expression depth, the reader keeps one parent and one child array.
It passes the same record through nested identity calls or names each
intermediate result. Both paths read 23 at index zero and report `Bounds`
at indices −1 and 1, with checked and prepared execution. The number of calls
is a test input. See the [composition requirements](../../docs/specs/composition.md#source-size-and-representation)
for the separate deployment and debugger checks.

## Execution controls

`RunChecked` evaluates the original plan. `RunPrepared` uses the prepared
evaluator. `Run` can also use a [proved CPU reduction](../MetalHost/Grouped.md).
The optional `RunWithDevice` accepts an explicit device delegate and mode.
There is no automatic device lookup in the compiler.

`CreateBatchRunner(device)` keeps a [placement history](../MetalHost/Grouped.md#repeated-typed-batches)
across successive calls to `Run(value, out report)` on one binding. The
owner supplies and disposes the device. Use separate runners for independent
streams. Simultaneous calls on the same runner are refused. A failed device
comparison retires that runner. Inspect `report.Path` for the path that
ran and `report.Placement` for the sampled key distribution. A custom
device must validate the detached columns, including `MaximumRowsPerKey`,
before submitting work.

Supply a cancellation token, iteration policy or call limit for an
invocation. The same quota covers input validators and the selected
function. A visit observer or explicit quota retains ordinary scheduling.
An explicit GPU or comparison request refuses an unsupported policy.
Cancellation and host limits remain distinct from recoverable Give failures.

`GivePackage.BindDataComponent(name, source, helpers, modules)` uses
the same binder when the caller learns the types at runtime. Check
`Input.DataType` and `Output.DataType`. Use `PublishedRecord` for each
record and an array of the corresponding runtime element type.

`TryRun` returns a `ScalarResult<T>` for the ordinary checked or prepared
path. It classifies only Give failures during validation and evaluation.
Bad host data, observer exceptions, cancellation, limits and publication
errors still throw. An optional `outputLimit` charges one per record, array
and scalar plus every byte, line and UTF-16 unit. Repeated children count
once for each appearance in the returned tree.

The API uses the current compiler and matching managed runtime. It does
not change service request formats, grant a host operation, open private
array storage, or extend scalar linking. A dormant hook anywhere in the
bound application prevents component binding.

## Reproduce the checks

```sh
dotnet run -c Release --project Experiments/ArrayChecks
dotnet build Experiments/Library -c Release
python3 -IB Experiments/ArrayChecks/components.py
```

[TypedComponents.cs](TypedComponents.cs) checks source and pins, nested
validators, Unicode, malformed products, cancellation boundaries and
independent copies. [TypedOrders.cs](TypedOrders.cs) and [BatchBounds.cs](BatchBounds.cs)
check the same Give calls across ordinary and optimized execution.
[TypedGroups.fsx](../MetalHost/TypedGroups.fsx) is a separate F# client of
the optional Metal implementation.
