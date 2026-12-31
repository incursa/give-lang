# Give source modules

`give pack` validates a library and any supplied dependencies using the v3 binder. For pure programs, `give link` reads a
caller-pinned library, verifies its declarations, binds the consumer and emits
the same executable plan as an ordinary v3 project. Record values can travel
between exported helpers and the consumer. The outer process entry still needs
a result the selected runner can publish.

From the checkout root with .NET 10 and Python 3, run the following example.
The last command prints `"42"`.

```sh
set -eu
d=$(mktemp -d)
cat >"$d/Amounts.gv" <<'GV'
interface Money { long units; }
record Dollars implements Money { long units; }
Dollars New(int n) { return Dollars(n); }
long Get(Money m) { return m.units; }
GV
echo '{"schema":"give.project.v3","source":"Amounts.gv"}' >"$d/Amounts.gv.json"
echo 'long main(int n) { return Get(New(n)); }' >"$d/Use.gv"
echo '{"schema":"give.project.v3","source":"Use.gv"}' >"$d/Use.gv.json"

./give pack Amounts "$d/Amounts.gv" >"$d/module.json"
pin=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(sys.stdin.buffer.read()).hexdigest())' <"$d/module.json")
./give link "$d/module.json" "$pin" "$d/Use.gv" >"$d/plan.json"
echo 42 | ./give run-plan "$d/plan.json" -
```

A consumer declaring `record Hash { long units; }` and calling
`Get(Hash(42))` fails with MS3058. A matching field suffices for a shape,
an interface requires a declared implementation, and a parameter declared
as `Dollars` accepts only that record. An inherited requirement still applies
when a consumer projects its own record into a library contract.

## Record a linked scalar

Select one self-contained pure scoped library and a saved v3 caller with its adjacent manifest.

- With a saved helper, use `./give trace --source LIBRARY.gv CALLER.gv INPUT`. The helper's adjacent project is optional and must match if present.
- With a sealed library, use `./give trace --module FILE SHA256 CALLER.gv INPUT`. The supplied bytes must match the digest.

`INPUT` is a file containing one signed decimal integer. Use `-` for standard input. The [temperature example](../../examples/learn/Temperature/README.md#replay-two-calls-into-a-pinned-library) records two calls to a single operation. For the [editor command](../Editor/README.md#replay-a-pinned-scalar), bind the same source files or select the caller and the same pinned module.

The command recompiles the ordinary link and records a single `int main(int)` body. A program failure still produces a recording with `failure` set and `output` null. Check those fields even when the command succeeded. Invalid projects, incomplete recordings and unsupported signatures fail the command. Libraries with other module dependencies, template libraries and read-bearing libraries are outside this profile.

In both recording formats, `events` follows demand order. `origins[slot - 1]` lists the source expressions for that slot, outermost call first and operation last. Document zero is the caller. Document one is the editable helper for source replay. For a pinned library the remaining documents follow the verified module's `sources` order starting at one. Offsets and lengths count UTF-16 code units starting at zero. Lines and columns start at one and ends are exclusive. A result may already have been evaluated. Use `resultSlot` and `output` for the answer. A skipped call has no value to inspect.

The header identifies the saved caller and adjacent manifest by raw file digest. `planSha256` identifies the ordinary serialized scalar plan. The pinned format `give.linked-trace.v1` includes `moduleSha256`. The editable format `give.linked-trace.v2` has `moduleSha256: null`, a raw `librarySha256` and a raw `libraryManifestSha256` or null when the project was absent.

`sources` lists the SHA-256 of each decoded source text encoded as UTF-8. Moving a comment can change a span without changing the plan. Two directories can also contain byte-identical callers. A recording carries no file selection or launch authority. The editor retains the original document and session separately.

For tools, `GiveModule.LinkForReplay(consumer, cancellation)` returns the scalar plan, ordered source texts and lexical origins without running it. Use `ScalarRunner.TraceWithActivations` to record that plan. Ordinary `give link` output and older plan readers are unchanged.

## Boundary

* Both `give.module.v1` and `give.module.v2` include full source, module name, ordered fields, parameters,
  results, declaration kinds, explicit claims, base types and validator names.
  Names resolve in one shared declaration space. All declarations are public.
  The library can supply up to 64 exports and 64 aggregate declarations. A contract-only library can export typed operations without helper bodies.
  The consumer supplies `main`. Duplicate declarations and names shadowing
  functions are errors. Borrowed views cannot cross exports.
* V2 adds a `contracts` object. Its `receivers` list names the operations
  declared by each contract. Its `functions` list includes the source text
  of each precondition and postcondition, using null for an absent clause.
  Named operations, type tests, function clauses and records extending or
  explicitly implementing a shape require v2. Modules using only existing
  v1 features keep their original wire bytes, including shape validators.
  A changed schema or altered metadata is rejected even after recomputing
  the pin. All module formats use the same checked Give binder.
* V3 records typed operation declarations, default providers, overrides and shared conditions. The linker resolves the available implementations and emits the [guarded dispatch graph](Dispatch.md). An explicit claim without a required implementation fails. A module pin identifies the complete source and metadata, including provider bodies. A matching public signature alone cannot establish equal behavior.
* Pin the exact UTF-8 document bytes with lowercase SHA-256. Pack adds no
  final newline. Store an independently reviewed pin for future links. A pin
  computed on the fly as above demonstrates the interface only. It does
  not authenticate a publisher. Even a source comment changes the pin.
* The reader limits modules to 4 MiB and each source to 1 MiB. It rechecks
  the source, regenerates metadata and rejects inconsistencies, unknown fields
  and duplicate keys. The linker resolves types before field projection.
  The resulting plan is self-contained and carries the demanded checks.
* Legacy v1–v3 link one source library at a time. It does not provide
  multi-package namespacing, private helpers, binary compatibility, native
  record marshaling or a stable ABI. A target capability failure can still
  occur after successful type checking.

Run `ModuleChecks.Test()` through the normal LanguageChecks executable.
For CLI reproducibility and malformed module checks, run

```sh
dotnet build Experiments/Library -c Release -m:2
python3 -B Experiments/LanguageChecks/modules.py Experiments/Library/bin/Release/net10.0/Monad.Library.dll
```

## Explicit namespaces in give.module.v4

The [period library](../../examples/periods/) is a two-file example. A source
starting with `namespace A.B;` opts in. All files supplied to `give pack A.B`
must declare that namespace. The compiler groups declarations before binding.
Use up to 64 files totaling 1 MiB. The module contains the ordinally sorted
source texts and the signatures of up to 64 public declarations, including
record fields, validator names and member signatures. Renaming files or
changing argument order preserves the artifact. Editing source changes the pin.
Validation rebinds the entire module and compares regenerated metadata.

Declarations default to private. `private` is explicit and `public` exports
a declaration. Public fields and signatures may only name visible types.
A record owns operations written as `operation long Size() { return self.end - self.start; }`.
An operation has an implicit first parameter `self`. It is called through a
receiver, and different records can own the same name. `requires Valid;`
attaches a pure predicate over the fields in order. A demanded construction
checks that predicate. A member observes its receiver even for a constant body.

Consumers declare their own namespace, import the library by its declared
namespace and supply a `public` main. The CLI takes a primary library and
permits additional explicit dependencies. `GiveModule.Link(tree, modules)`
accepts up to 63 distinct scoped libraries.
Ambiguous public names are rejected. Private names are resolved in the
defining namespace. Sources remain readable, so privacy is a binding rule.
These pure, closed libraries support concrete records, nested fields and
functions. Use v1–v3 for open shape and interface contracts. Source linking
lowers the selected main with the scalar or collection limits. For separately
budgeted bodies see [application boundaries](../Computation/ApplicationBoundaries.md).

## Serial call compatibility

In a serial statement, a helper call completes when its result and its own mandatory work succeed. The caller still owes every required argument expression. A helper that handles division by zero with `Recover` can therefore deliver its fallback. A division in an earlier serial statement will still fail the caller.

A statement can have observable effects before it finishes. Suppose a pure library defines `Get(n)` as `Pair(42, 8 / n)`. With `n = 0`, compare these uses inside a Console caller.

| Use | Ordinary caller | Serial caller |
| --- | --- | --- |
| `Console.WriteLine("First " + Get(n).first);` | Prints `First 42` and succeeds | Prints `First 42`, then fails with `DivisionByZero` |
| `int a = Get(n).first;` followed by `Console.WriteLine("First " + a);` | Prints `First 42` and succeeds | Fails before printing |
| `var r = Get(n);` followed by `Console.WriteLine("First " + r.first);` | Prints `First 42` and succeeds | Fails before printing |
| `Console.WriteLine("First " + Get(n).second);` | Fails before printing | Fails before printing |

The ordinary caller needs only the selected field. In the serial caller the record-producing call must also finish. Its first field can supply the write in the same statement while the second field still has work to do. Put the calculation in an earlier serial statement when its failure must prevent a write. Earlier output remains visible. [Console checks](console_imports.py) exercise the four forms from source and a pinned module.

The [two-bin order](../../examples/collections/inventory/bins/supply/order/README.md#wait-for-the-first-quote) shows how this affects reads. In a serial caller, `var first = Quote(number);` waits for the quote. Inside the ordinary `Quote` helper, a stocked bin needs no supplier. Moving `Supplier(number)` directly into a serial statement as an argument to `WithDelivery` requires the read even on a hit.

The older scalar compiler also waited for intermediate steps inside the helper. This could expose a handled fault or a field the helper never selected. New source that relies on serial calls uses `give.module.v21` or the dependency format `give.module.v22`. Bundled programs use `give.bundle.v27`. The caller owns this behavior. A fresh client of an older helper uses the current rule for its own serial statement. An archived client keeps the older expansion when its source is replayed. The retained path already waited for the result.

The [compatibility test](../ExpressionChecks/serial_boundaries.py) checks the original scalar bytes from a v4 and a v20 module, re-verifies a v1 and a v26 bundle, and runs current callers. Previously emitted plans keep their original edges.

## Pin an imported library

The packer selects a format from the library’s own syntax and verified dependencies.
A library that imports another library has a dependency list even when the
imported name appears only in a private helper.

| Most recent feature required by this library | No imports | With imports |
| --- | --- | --- |
| Earlier syntax | Original feature version | `give.module.v22` |
| [Multiline trailing comma](../DeveloperPreview/Language.md#multiline-lists) or generic loop over an array parameter or its alias | `give.module.v23` | `give.module.v24` |
| [Generic loop over a field or helper result](../GenericForeachChecks/README.md), or a computed return using the final accumulator | `give.module.v25` | `give.module.v26` |
| [Private generic helper call across files](../../examples/collections/readings/README.md) in one namespace | `give.module.v27` | `give.module.v28` |
| [Guarded generic loop, fixed storage or private fields on a unary record, or an integer array or checked index arithmetic in a unary helper](../GenericForeachChecks/README.md#collections-with-private-storage-and-guarded-updates) | `give.module.v29` | `give.module.v30` |
| [A call with inferred type arguments](../DeveloperPreview/Language.md#when-type-arguments-can-be-omitted) | `give.module.v31` | `give.module.v32` |
| [Nested generic record fields, fixed arguments and private record declarations](../GenericForeachChecks/README.md) requiring a newer reader | `give.module.v33` | `give.module.v34` |
| [Read declarations](#libraries-with-read-declarations) in the library or its dependency closure | `give.module.v35` | `give.module.v36` |
| [Imported record elements](#imported-record-elements) in private fields or generic calls, including a dependency that uses them | Requires an import | `give.module.v37` |
| [Imported record elements with array storage](#imported-record-elements), including a dependency requiring this version | Requires an import | `give.module.v38` |
| [Record equality declaration](#record-equality-declarations) in this namespace | `give.module.v39` | `give.module.v40` |
| [Ordinal declaration](#lossless-record-codes) in this namespace | `give.module.v41` | `give.module.v42` |
| [Flat record array arguments and results](#record-arrays-between-modules) or a dependency with that requirement | `give.module.v43` | `give.module.v44` |
| [Array fields and nested record elements](#pass-a-record-containing-arrays) or a dependency with that requirement | `give.module.v45` | `give.module.v46` |
| [Collections inside array elements](#collections-inside-array-elements) or a dependency with that requirement | `give.module.v47` | `give.module.v48` |

A [one-parameter helper with general statements](../DeveloperPreview/Language.md#statements-in-a-generic-helper)
adds `genericStatements` to the source features. Its module uses
`give.module.v49`. The separate `profile` records the version from the
table, so the dependency and storage rules still apply. For example,
a library using a counted loop over a private array can have profile
`give.module.v29`. Its source bundle uses `give.bundle.v34`. A missing,
extra or repeated feature fails verification (`GV2133`). Existing
programs with the earlier supported bodies keep their original bytes.

A [counted loop with an explicit start](../DeveloperPreview/Language.md#finite-loops)
adds `countedStart` to the same feature list. If both features apply, list
`genericStatements` first. A source bundle with an explicit start uses
`give.bundle.v35`. The original literal `for (var i = 0; ...)` keeps its
old encoding. Even an expression that happens to evaluate to zero has
an operand and needs the new feature.

A [closed union declaration or switch](../ArrayChecks/alternatives/README.md)
adds `closedUnions` after any generic statement and counted start flags. Its source bundle requires
`give.bundle.v36`. A public union's surface lists alternatives and their
named payloads in declaration order. Rebuild dependent pins after a change.
A client must cover all alternatives, even ones it has never received.
The retained executable still depends on the operations actually emitted.

A [bounded `while` loop](../DeveloperPreview/Language.md#advance-a-cursor)
adds `cursorLoops` after `closedUnions`. Its source bundle uses `give.bundle.v37`. A
program that emits the loop uses the existing signed range driver and
preserves the cursor as an ordinary mutable local. The driver's index and
the program's cursor can differ after a step of two or more.

A template library can use private generic helpers alongside its public
operations. Only public names enter the consumer's scope. The module adds
`privateTemplates` after any loop flags. The
[generic import checks](../GenericImports/README.md) include two libraries
and a caller that each define their own `Bucket`. Type parameters, fields
and helper references keep their declaring owner.

A pure library declaring both field equality and a public record collection
adds `collectionKeys` after any `privateTemplates` flag. Its storage profile comes from the
collection layout, including any dependent modules. For example,
[Inventory](../../examples/collections/inventory/movements/README.md)
declares a validated key and returns an array of balances with that key as
a nested record. The pinned source uses v49 with profile v46. An ordinal
still needs equality on the same field. A scalar library with no public
collection keeps the existing rules for key owners.

A template library can also define ordinary private functions over
`int`, `bool`, `string` (`text`) and fixed-width integer types. These helpers can call each other.
Give checks the private functions in their original file, including
unused bodies, and checks arity and argument types in open callers.
The helpers cannot instantiate templates, take writable arguments,
declare an entry, introduce a hook, or export a scalar function.
Only public generic operations and records enter the imported surface.
The source declares `privateTemplates` and adds `scalarHelpers`.
For example, [Indexes](../../examples/collections/IndexedDictionary.gv)
keeps the text code and bucket calculations private. A consumer can
define its own `TextCode` without changing a lookup. See the
[scalar helper tests](../GenericPairModules/Program.cs).

A generic operation can fix a scalar position to `bit`, `char`, `sbyte`,
`byte`, `short`, `ushort`, `uint`, `long` or `ulong`. A private scalar helper
can take or return these types. The source module then adds `fixedWords`
after the other features. For example, `GetWordOr<V>` fixes the first
position of `IndexedDictionary<ulong,V>` and infers only `V`. The
[parcel example](../../examples/collections/ids/README.md) preserves all
64 bits. A mismatched position fails binding. Ordinary applications that
supply a concrete type to an existing open template keep their original
format. The generic operation that converts an ordinal to `int` still
requires a lossless conversion and rejects `ulong` with `GV2091`.

An array of records can also store a collection privately, including
a row introduced by an imported dictionary template. The compiler
derives the `privateCollections` feature from a nested open declaration
or a closed row layout and puts it last. A [bucket library](../../examples/collections/buckets/README.md)
can declare `Bucket<T>[]` where each `Bucket<T>` owns a `T[]`. A signature
or an empty constructor is enough to require that feature, even without
a call. The template is checked again with the consumer's actual type. For example, the [receiving library](../../examples/collections/receiving/README.md)
uses a private `Load` with a `ulong[]` and a public `Shipment` with the
same field. Its profile is v48 for the public collection and its module
uses v49 for the private storage. The consumer does not inherit a
private feature by importing the library. A standalone source bundle
with private nested rows uses `give.bundle.v38`. Separate arrays and
an array field in a record never stored in an array do not need it.

A [bounded tail call](../DeveloperPreview/Language.md#finish-with-a-bounded-call)
adds `boundedTailCalls` after any earlier source features. A standalone
source bundle containing one uses `give.bundle.v39`. A consumer of a
pinned function needs only its usual import and the exact pin. The
resulting executable uses an ordinary finite range with typed state.

Each feature must be present even if it occurs only in an unused function.
Readers check the source against its declared format. A recomputed digest
cannot make an older format accept new syntax. A module version is separate
from a bundle or executable plan version. An ordinary wrapper of the
[bin labels library](../CollectionContracts/LabelBatch.gv) can keep v22.
Adding a guarded open helper to one of its other files selects v30.
A mismatched collection label yields `GV2126`, including when the module
has a recomputed pin. The [CLI checks](../ExpressionChecks/collection_sources.py)
exercise both module orders and the v31 source bundle.

An inferred call anywhere in the library selects v31, or v32 with imports.
The [inference checks](../ExpressionChecks/inference_sources.py) also exercise
`give.bundle.v32` for source bundles. A legacy reader mode or mismatched
source label gives `GV2127`. Replacing `Id<int>(n)` with `Id(n)` changes
the source pin, even when both produce identical executable plans.
The rule also applies to a private helper in another file of the same namespace.
[Inventory](../CollectionContracts/reservations.py) verifies the old v27 pin,
the inferred v31 source and identical plans in either file order. A consumer
can call `Reserve`. The private helpers remain inside Inventory.

A caller
can use a pinned [template through a wrapper](../GenericForeachChecks/README.md#link-through-a-wrapper)
without importing the hidden declarations. A pinned wrapper’s `dependencies` list
contains one namespace and SHA-256 digest per direct import in ordinal
name order. Even an unused import needs its pin. The digest covers the
exact supplied bytes, including any final newline. When a dependency
changes, repack its importers and approve their new digests. Import-free
libraries retain the versions selected by their own features.

Follow [the text library example](../TypesBcl/ScalarText/README.md#build-with-independent-pins)
for a complete build. The application imports only `Give.Text`, which
imports `Give.Characters`. These are the three command forms, with
`chars` and `text` holding the approved digests.

```sh
./give pack --module chars.json "$chars" Give.Text Ordinal.gv Fields.gv > text.json
./give link --module chars.json "$chars" text.json "$text" Key.gv > key.json
./give package --module text.json "$text" --module chars.json "$chars" \
  --record-entry Labels.Parse Labels.gv > labels.json
```

Supply the whole graph, each module once. Pack accepts up to 62 dependencies.
Link allows up to 63 modules including the primary library, which the
consumer must import. Both reject unrelated modules. A package can include
additional checked libraries within its limits. Their presence alone grants
no access to any name. A client needing a character helper must explicitly
import `Give.Characters` too. The reader checks every digest and edge before
binding and rejects missing, stale, duplicate or cyclic dependencies. There
is no search path or registry lookup.

The [dependency checks](../ExpressionChecks/dependency_modules.py) compare a
source build with the same package built from pinned modules in both orders.
They cover a shared dependency, private names reused across libraries, the
contextual type names `string` and `byte`, and stale metadata after a
private edit. For applications that call host operations use [source
packages and explicit grants](../DeveloperPreview/Language.md#applications-effects-and-deployment).

## Use two libraries for private storage

[Stock](../../examples/collections/inventory/README.md) takes existing `give.module.v4` and `give.module.v12` pins. One declares a concrete unit, the other a page template. The first lesson keeps `Stock.main` in source. Use `give package --entry Stock.main` for a retained program or `give test --package` with both pins for saved cases. When a nested field changes unit, the [entry package](../Computation/ApplicationBoundaries.md#private-fields-in-giveentriesv19) carries the extra type information. Neither library needs a new module version.

## Imported record elements

[Share the lookup](../../examples/collections/inventory/reuse/README.md) moves the same body into `Stock.Cut`. In this example, the module for `Stock` names the exact `Length` and `Give.Collections` pins. `Desk` names only the `Stock` pin. `Counter.main` imports only `Desk`. Supply all four files when building the app. A changed `Stock` must be repacked before rebuilding `Desk`. A digest that matches each individual file cannot repair an outdated edge between them.

Two experimental versions keep the same source, scalar public surface and sorted direct dependencies. The reader checks every declaration and computes the minimum required version again. This includes unused code. A changed version label and matching file digest cannot grant broader permissions.

* `give.module.v37` supports using a public record from a direct import as a private field or a type argument. For example, `Page<Inches>` stores eight lengths. An ordinary call to `ToTenths(Inches(n))` alone keeps the earlier format.
* `give.module.v38` allows such a library to declare private arrays or import an array template. In the [growing inventory](../../examples/collections/inventory/grow/README.md#share-the-growing-inventory), `Series<Inches>` brings the array from the template. The library never needs to spell `Inches[]`. The same binding rules apply if the imported element and the array template appear in separate functions.

Every library that imports an affected module requires at least its version. A `Desk` library that calls a v37 lookup and separately uses `Series<int>` keeps its v37 bytes. It uses only integers in the template. If `Desk` declares an `int[]` itself, it needs v38. Passing either library to another module carries the requirement along that dependency.

Use a [retained package](../GenericScopeChecks/README.md) with scalar entries. Libraries, whether supplied as source or as pins, must stay pure. Only the editable application can declare plain reads. A single-file application namespace with one explicitly selected scalar entry can also declare plain ordered hooks required by that entry. Each operation still needs its own binding. See [two cuts and one ledger](../WorkerChecks/Dispatch.md). Grouped or unused ordered declarations, scalar linking, Console, legacy modes and exporting the private layout are unsupported here. `GV2130` reports an incompatible route or imported record profile.

The [supplier desk](../../examples/collections/inventory/bins/supply/README.md) passes a conditional read to a pure library. The application can span files in one namespace. No other unit can import that namespace, and the reader cannot itself use the private imported-element feature. Select entries from the reader with `--entry`. For automatic entry selection the reader must be the sole unimported editable unit and expose a runnable scalar entry. A reachable conditional read needs an explicit matching grant before execution. An unused declaration alone adds no operation.

The executable has its own version. An identity helper for `Inches` may need a v37 library while its application fits `give.entries.v3`. The growing inventory uses v38 libraries and `give.entries.v17`. [Tests](../GenericForeachChecks/InventoryChecks.ArrayModules.cs) compare source and pins, check changes to a dependency, and preserve earlier version choices.

Reading a batch of modules under one build budget checks each dependency and keeps independent branches separate. Two libraries can import the same `Length` while only one declares a read. A batch check grants no authority. The [tests](../GenericForeachChecks/InventoryChecks.Modules.cs) exercise both applications separately and reject importing a read-bearing library alongside the typed inventory. A caller-owned read adds no authority to either pin.

## Record arrays between modules

In a pure retained package, a top-level public function can take or return
`T[]` when `T` is a public concrete record with owned scalar leaves. The
declaring module must expose that array on a function or record. Import it
directly in each namespace that needs the array signature. A consumer can
pass the result directly to another function. For example, these three files
form a package with one scalar entry.

```give
namespace Measures;
public record Reading { int value; string label; }
public Reading[] From(int n) {
    return Append(Reading[](), Reading(n, "mm"));
}
```

```give
namespace Report;
import Measures;
public int First(Reading[] rows) { return rows[0].value; }
```

```give
namespace Office;
import Measures;
import Report;
public int main(int n) { return First(From(n)); }
```

Save the files as `Measures.gv`, `Report.gv` and `Office.gv`. Run
`./give package --entry Office.main Measures.gv Report.gv Office.gv`
from the checkout. To seal each library separately, use the
[ordinary pin workflow](#pin-an-imported-library). Measures uses v43 and
Report uses v44. Dependent libraries inherit the v44 requirement. The
reader checks the declaration, public signature and exact dependency hashes.
An older pin that only uses private storage keeps its original profile.

The array retains the declaring record's identity and constructor checks.
The implementation uses the existing immutable columns and an independent
length. Counting entries can skip an unused failing field. Updating one
row through `ReplaceAt` leaves the original array unchanged. An importer
cannot read the backing columns or pass a different record with identical
fields. See the [measurement tests](../ArrayChecks/ModuleArrays.cs) and
[typed token example](../SelfHosting/README.md).

### Pass a record containing arrays

A public record can have several array fields. Another public record can
hold that record. In the [batch example](../../examples/collections/batches/README.md),
`Station.Sample` returns a `Report`. The caller passes it to `Review.Correct`
and can still read the original report.

```give
public int Duration(Report report) {
    return report.batch.rows[1].period.end - report.batch.rows[0].period.start;
}
```

Declare the public record types together in the owning namespace. Import
that namespace directly wherever its collection records appear in function
signatures, including a caller using another library's functions. An element
can contain nested public records from that owner. A field can also hold
an array of owned scalars such as `int[]` or `string[]`. Bare scalar arrays
remain private to a namespace. The binder rejects conflicting owners for
the same array layout.

A count can skip an unused reading. A validator on the enclosing report
still runs when a consumer selects the count. A `serial` statement that
binds the whole report demands every field before the next statement.

The compiler chooses v45 for an array field or a nested record element
when the element itself has no array fields, including unused declarations. With dependencies it chooses v46 and carries
that requirement through dependent modules. A flat array signature alone
keeps v43 or v44. The version describes the library. The executable uses
the existing record and immutable column representation. No code in the
application encodes the report or parses it at the receiving end.

### Collections inside array elements

A record in a public array can carry its own variable-length array.
The [trivia example](../../examples/collections/trivia/README.md) puts
`Trivia[] leading` on each `Token`, then passes a `LexResult` holding
`Token[] tokens` to a second library. You can pass the token array directly
as well. The consumer can use ordinary indexing, nested loops and immutable
updates. Each child keeps its own count, including zero.

Declare the complete family of concrete public records in one namespace.
The compiler checks every child layout, including dormant declarations,
and rejects recursion or excessive depth with `GV2087`. The v47 module
profile covers a collection inside an element, including a field reached
through another record. Dependent libraries use v48. A report containing
two sibling arrays of flat records still uses v45 or v46. See the
[separate limits for nesting, width, expression size and host calls](../ArrayChecks/Components.md#nesting-and-width-limits).

Counting tokens can skip a failing trivia initializer. Counting one
token's trivia checks the outer index and the constructed trivia rows.
Reading a position can leave its text unevaluated. As with ordinary record
arrays, demand for one column can reach other rows on that same field path.
A shared child counts toward the logical size for each occurrence. The
[managed runtime](../LinearColumnChecks/README.md#collections-inside-other-collections)
can retain a reference to the same immutable storage.

Use named records for the two levels. A private array can store a local
record with private collection fields. Its owner can use the same
record as a value in [Indexes](../../examples/collections/IndexedDictionary.gv).
The compiler resolves the child layout before fixing the parent columns.
A count may need a constructor check even when none of the child's other
fields are used. The [nested storage checks](../ArrayChecks/PrivateCollections.cs)
exercise both declaration orders, updated validators and old snapshots.
Direct `T[][]` syntax and recursive layouts remain unsupported.

These experimental signatures apply to ordinary calls inside a pure
retained package. Neither an array nor a record containing one is a service
argument, a `--record-entry` result or a scalar link. Keep hooks, borrowed
views and open generic applications outside the public signature. A key
owner with a public array port also declares the `collectionKeys` source
feature.

### Publish a whole typed component

A [.NET caller](../ArrayChecks/Components.md) can bind a public pure function
to a CLR parameter and result through `GivePackage.BindComponent`. The binder
checks the original type definitions in the selected editable and pinned
units. It snapshots the complete input and validates nested constructors
before the first use. A successful return settles all fields and detaches
the resulting arrays. Calling a Give helper inside the same program still
demands only the selected fields.

The [table example](../../examples/collections/orders/README.md) takes
ordinary integer records as input from a file. Its program and library
share typed arrays directly. The transport belongs at the edge of the
application. Service and scalar entry eligibility are unchanged.

## Record equality declarations

The [typed bin identifier](../../examples/collections/inventory/bins/typed/Locations.gv) declares `equality(number);`. A module declaring field equality, including on a private record, needs current Give and a named namespace. Without a public collection it uses v39 alone or v40 with dependencies. For a public record the surface includes `"equality":"number"`. A reader rechecks the declaration and compares the full canonical bytes. A field layout, an edited surface or a matching scalar value cannot supply permission to compare. Keep the declaring module separate from read declarations. A combination with imported record storage requires its own public collection and the `collectionKeys` feature. The source bundle and flat module formats cannot carry the declaration.

Consumers reference the exact owner pin. In [the two-caller exercise](../../examples/collections/inventory/bins/typed/README.md), the generic dictionary stays v15. Stock uses v38 for imported record storage. Both callers use existing operations in `give.entries.v17`. Changing equality or a validator changes the owner pin and requires repacking Stock. A direct source build and the corresponding pinned build must emit identical entry bytes.

## Lossless record codes

An [ordinal declaration](../DeveloperPreview/Language.md#lossless-integer-codes) without a public collection selects v41 in a pure scoped owner or v42 if that owner imports another library. These versions extend the v39 and v40 rules, including for a private declaration. A public type records both `"equality":"number"` and `"ordinal":"number"` for this field. The reader checks both against the original source. A mismatched ordinal source version gives `GV2132`. The same restrictions on reads and imported record storage apply as for equality.

In the [indexed rack](../../examples/collections/inventory/bins/typed/frozen/README.md), FrozenCollections keeps its v15 bytes. Stock pins the new owner and retains its v38 storage profile. An older equality-only owner still works for linear lookup. Replacing it changes the pin, even if the field layout is identical. A caller requesting a supplier read needs fresh approval for the new binding.

## Libraries with read declarations

Use `give pack` on the library and `give package` on the consumer. Pass
`--module FILE SHA256` once for each supplied library, including indirect
dependencies. The [Bookshop walkthrough](../LibraryDesk/README.md) uses a
library declaring `read int OnHand(int shelf);`. An app can call `Restock`
without knowing whether the library has the count locally.

The v35 reader reconstructs the library from its saved source and checks
its `reads` array. Each item names a qualified operation such as
`host.Bookshop.Shelf.OnHand`, input types, output type and `read` effect.
Names are ordered by ordinal comparison. v36 also checks every declared
dependency pin and includes the transitive read inventory. Two paths through
a diamond share the same declaration. A different namespace with identical
integer ports is a different operation. An older pure module cannot acquire
a read by editing its metadata. Relabeling a read profile fails with `GV2129`.

Three decisions are independent.

1. Packing records every declared read in the closure, including dormant
   declarations. A library importing a read-bearing dependency uses v36
   even when none of its functions calls that dependency.
2. The selected entry determines which operations must be bound before
   execution. Inspect them with `give inspect-effects PACKAGE.json ENTRY`.
   An entry with no requirements can run without any grant. A conditional
   read still needs a grant before a caller supplies input.
3. Execution determines which granted operations are actually invoked.
   A skipped branch or unused result field can avoid a lookup. The [async
   contract](../DeveloperPreview/Async.md) covers cancellation and cleanup.

Hooks in these source-backed pins are read-only and use owned scalar ports.
Ordered actions belong to the app. Compilation and constant evaluation cannot
perform a read. The pure scalar linker rejects read-bearing pins, even if an
entry in the closure is pure.

A reader can keep private arrays of owned scalar values and import a pure
template such as a [frozen dictionary](../LibraryDesk/Museum/README.md).
Its read ports must also use owned scalars. Keep generic record declarations
in the pure library. An array of records, a view that escapes its owner, a
published array signature or an ordered hook falls outside this profile.
The reader still uses v35 or v36. No new wire shape or authority is needed.
