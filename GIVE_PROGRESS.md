# Give Developer Preview verification notes

Use the [Developer Preview brief](PERSISTENT_MODE.md) to run a first check.
The examples below show which behavior each check exercises and where
its conclusions stop. The [language design](LANGUAGE_DESIGN.md) and
[long-term goals](NORTH_STAR.md) also describe proposed behavior.

## Current preview

Start with the [walkthrough](Experiments/DeveloperPreview/README.md).
For a clean build, follow the [release guide](Experiments/DeveloperPreview/Release.md).
For a packaged kit, check `Reports/verification.json` in that kit to
identify the source and checks it covers. A passing source test alone
doesn't establish what an installed extension or packaged runner can do.

The [computation model](Experiments/Computation/ModelBrief.md) describes
the work a result needs. The [coverage guide](Experiments/Computation/LanguageCoverage.md)
connects language constructs to that model. To see why demand matters,
compare asking for one field with returning an entire report in the
[component checks](Experiments/ArrayChecks/Components.md). A conversion
in an unused field can be skipped. A host that returns the whole report
has to resolve every field before it can publish the result.

### Compilation and placement

[Build the print shop](Experiments/OfflineKit/README.md#build-the-shop-from-a-checkout)
for CIL, Native AOT or WebAssembly. The caller chooses a target.
The [Metal experiment](Experiments/MetalHost/README.md) uses a separate
launcher. Building the print shop doesn't automatically produce a GPU
version.

The [grouped calculation](Experiments/MetalHost/Grouped.md) shows how the
same Give source can run on the CPU or GPU. The compiler checks the
shape of the calculation. The runner checks the actual input ranges
and destination counts when needed. For repeated batches, automatic
placement starts on the CPU and uses measured costs to decide whether
to try Metal and when to use it again. A single file has a different
policy that tries the device first. The
[arithmetic checks](Experiments/TranslationChecks/Grouped/README.md)
cover the bounds required for reordering work. They don't predict which
device will finish first.

### Multi-file replay

Use [the inventory debugger exercise](Experiments/Editor/Inventory.md#follow-an-overflow-through-three-files)
to trace a failing input across three files. The caller and library can
have an expression at the same line and column. Check the document as
well as the position. If a source file changes, the old recording can't
explain the edited program.

## Give 101 workstreams

- [Language 101](examples/learn/Language%20101.md) starts with a greeting
  and shows how to test a calculation with a deliberately failing field.
- [Label Studio](examples/learn/LabelStudio/README.md) compares a price
  lookup with a complete print quote that can overflow.
- The [debugger guide](Experiments/Editor/DEBUGGING.md) distinguishes
  a value computed during the build from an expression evaluated with
  the current input.

## 21 December 2026 · development checkpoint

[Compare the two temperature conversions](examples/learn/Temperature/README.md).
The integer `-1` can mean a temperature reading or a change of one tenth
of a degree. Only the reading needs the Fahrenheit offset. Choosing the
type in the caller makes that distinction visible to the compiler.

[Inspect an imported constant](Experiments/Editor/DEBUGGING.md#inspect-a-constant-from-an-imported-library)
to follow a value from the library into a caller. Check the library
the caller actually used before comparing a replay with the open source.

## 22 December 2026 · a live POST from an empty folder

The [two-file service lesson](examples/learn/Units.md) uses the folder
kit and VS Code on a Mac. Send 12 inches and expect `3048` tenths of a
millimetre. [Debug the request](Experiments/Editor/DEBUGGING.md#debug-an-incoming-http-request)
to stop inside the conversion while the caller waits.

## 22 December 2026 · typed inventory in a separate application

The [stock library](examples/collections/inventory/README.md) keeps a
`Page<Inches>` private. The application asks for one cut and converts
only that length.

## 22 December 2026 · share a pinned stock lookup

[Counter](examples/collections/inventory/reuse/README.md) imports `Desk`.
The caller can use the converted length without knowing how `Stock`
stores the cuts. Compare the editable libraries with the pinned versions.

## 22 December 2026 · grow and share a stock inventory

[Append a ninth cut](examples/collections/inventory/grow/README.md)
to a collection built from eight lengths. Check both sizes after the
append. The original collection still has eight entries.

## 22 December 2026 · look up a cut by bin

The [rack](examples/collections/inventory/bins/README.md) uses a
`Dictionary<int, Inches>`. A bin number outside the allowed range and a
valid number missing from the rack are different cases.

## 22 December 2026 · freeze a rack

[Index the seven-bin rack](examples/collections/inventory/bins/README.md#index-a-seven-bin-rack).
Compare lookups before and after indexing the same data. Then try the
[typed version](examples/collections/inventory/bins/typed/frozen/README.md)
to carry a `BinId` through insertion, lookup and replacement.

## 22 December 2026 · look up a missing bin

[Ask the supplier](examples/collections/inventory/bins/supply/README.md)
for bin 2. Once a delivery puts a zero-length cut there, the desk can
return zero without asking the supplier again.

## 22 December 2026 · inspect the supplier request

[Compare two zeroes](examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code).
The result alone can't tell you whether the supplier had to answer.
Check the request in the debugger.

## 22 December 2026 · find the pending call

In the same [supplier exercise](examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code),
follow the pending request back to `Supplier(number)`. The desk owns the
read, so the stock library can remain pure.

## 22 December 2026 · quote two bins

[Run the order](examples/collections/inventory/bins/supply/order/README.md).
The first quote uses the customer's bin and the second uses bin 8. Try
8 as the input to exercise two calls with the same argument.

## 22 December 2026 · switch pending lookups

[Switch between the calls](examples/collections/inventory/bins/supply/order/README.md#switch-between-the-two-pending-calls)
to see which occurrence of the quote is waiting. Selecting a different
call changes which source position the debugger shows.

## Continuous implementation after 0.14.36

In the [Console lesson](examples/learn/ConsoleLibrary/README.md), the
caller reads and writes while the imported library owns the calculation.
Run the saved cases with an editable source and a pinned module. Editing
the source changes the source-based caller. The other caller keeps the
old calculation until the module is rebuilt and the caller switches to it.

## Run the saved cases without opening the repository

With the [offline kit for Apple silicon](Experiments/OfflineKit/Start.md#start-in-an-empty-folder),
run `give new .` in an empty folder. Run `give test Hello.gv`, edit the
greeting and run the test again. The test should report the change until
you update the expected greeting in `Hello.gv.tests.json`.

## Shared generic libraries

[Give.Collections](examples/collections/README.md) provides a fixed-size
page. Clients can share the library across applications and choose the
element type. Changing the number of positions in that page requires
changing the record.

## Variable-size generic collections

[Series](Experiments/ArrayExamples/Series.gv) wraps a variable-length
array. The library implements append, replacement and guarded lookup.
The [array checks](Experiments/ArrayChecks/README.md) and
[collection lesson](Experiments/DeveloperPreview/Language.md#grow-an-immutable-collection)
cover the behavior of the original and updated values.

## Ordinary dictionary

[Dictionary.gv](examples/collections/Dictionary.gv) puts the duplicate
key and replacement rules in Give. The compiler checks the key and value
types at each use. [Inspect a generic dictionary](Experiments/Editor/README.md#inspect-a-generic-dictionary)
to see those types in a caller.

## Required build-time computation

The [FastId decoder](examples/fastid/array/README.md) builds its lookup
at compile time. The build succeeds with 75 iterations available and
fails with 74. A required constant can't defer the remaining work until
the first request. See the [language contract](LANGUAGE_DESIGN.md#required-build-time-computation)
and the separate [constant collection experiment](Experiments/ConstantCollections/README.md)
for the distinction between the rule and the proposed collection API.

## Ordinary predicates

The [library proof guide](Experiments/LibraryProofChecks/README.md)
compares a Give predicate with an inferred derivation, an explicit
derivation and a model produced independently in JavaScript. Compare
the checked models as well as the sample results. Matching results on
a few inputs can't establish the rule for every permitted input.

## Library proofs

A column that stores its row numbers can sometimes disappear from a
package. The library proves what each row contains. The caller still
needs a separate bounds proof for the read. The [theorem design](LANGUAGE_DESIGN.md#first-class-theorems)
and [runnable example](Experiments/LibraryProofChecks/README.md)
show what evidence a rewrite needs.

## Plan and package limits

A valid proof once expanded a 242-activity plan to 257 activities,
which the package writer rejected. A second case filled the 16 MiB
package allowance before the rewrite. The
[specializer](Compiler/GiveSpecialization.Proofs.cs) checks the remaining
activities after removing unused work and checks the complete encoded
package. If the rewrite exceeds a limit, the original specialization
stays intact. Invalid proof evidence is still rejected.

## Formal verification

The [translation checker](Experiments/TranslationChecks/README.md)
reopens the original and transformed packages. It compares the ordered
work required by each selected entry independently of the optimizer.
The examples include deliberately changed packages that should produce
counterexamples. A result applies to the packages, entries and assumptions
examined. It doesn't certify an arbitrary compiler transformation.

## Historical benchmark coverage

The [public survey](Benchmarks/Preview/Results.md#historical-survey)
contains 52 command records and 585 series across 26 families per copy.
All 426 series eligible for comparison on the same deployment remain.
The other 159 are descriptive. The original internal survey included
57 command records and 717 series across 27 families, with 291 descriptive
series. Those historical totals include measurements excluded from
the public data.
