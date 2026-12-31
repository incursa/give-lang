# When two ways to write the same thing disagree

Start with [Welcome.gv](../../examples/learn/Welcome.gv). It combines a call result, a record method, a string literal, an operator and an ordered write. Each small edit should retain the behavior the programmer expects. The [inventory](Surface.md) captures the larger set of questions, and the [language design](../../LANGUAGE_DESIGN.md) describes decisions and candidate syntax.

## Substitution test

Pick one expected type. Test a plain value first. Then replace one producer at a time, leaving the consumer and expected observation fixed. Repeat for expressions with an invalid alternative, a dormant fault and an observable effect where legal. A type match establishes that the expression can be used there. It says nothing about whether an effect can be duplicated or skipped.

| Dimension | Questions for every new feature |
| --- | --- |
| Producer | Literal, named constant, input, inferred or explicit local, field, getter, indexer, free function, static method, instance method, extension, generic call, group, conditional, nested expression or match result? |
| Consumer | Local initializer, either operand, comparison, predicate, argument, constructor, field update, receiver, return, selected arm, bound, index, collection stage, string interpolation, console output or contract? |
| Context | Before or after its caller, in another file, behind a visible or inaccessible declaration, through an import, across a retained call or at a host boundary? |
| Observations | Accepted type and conversions, actual value, fault, demand, calls and order, cancellation, lifetime, validation and publication? |
| Editing | Empty and incomplete text, suggestions after a dot, signature and hover, correct definition, precise bad operand, recovery, execution and debugging where supported? |

**Distinguish different questions.** Passing a function to Map asks for a callable. Assigning to a setter needs a writable location. A compile-time size requires a closed expression. A slice may need to outlive a call. These are testable constraints. “Only a variable works here” is a bug if the position just needs its value.

## Run the checks

From the repository root with .NET 10, run the following.

```sh
dotnet run -c Release --project Experiments/LanguageBreadth
./give test examples/learn/Welcome.gv
```

[Program.cs](Program.cs) reports counts and prints a complete failing program for each of the first few distinct failures. Its first set covers 1,037 source cases.

* 288 ordered pairs in total. Twelve ways to produce a string on each side of `+`, once with a scalar return and once with a console write. The latter uses a recording host and checks exactly one write and status zero.
* 240 file layouts. Every permutation of five declarations under both entry kinds. Six more layouts reorder a field, member and validator without reordering positional fields.
* 490 substitutions. Ten producers times seven value positions for each of seven spellings, `int`, `long`, `bool`, `string`, `text`, `bytes` and `lines`. The two string spellings are a single type.
* Thirteen focused cases covering operand spans and fixes, dormant type errors, distinguishing a record named `string` from the Unicode primitive, use before declaration, mixed Unicode spelling, record validation, pinned libraries with and without namespaces and a retained host call.

[StringNameChecks.cs](StringNameChecks.cs) also reconstructs eleven libraries from revision `0feab4a` and checks their exact original SHA-256 pins. It exercises both flat and namespaced modules, private helpers, multiple source files, opposite import orders and a retained package. A user-defined `string` record is visible in one scope while a neighboring library uses `string` for Unicode values. The editor test checks both meanings across three open files.

Positive matrix cases pass through the public Give parser, analysis, model writer and reader, then checked and proof-guided execution. The compiler checks negative cases. Library and host controls separately check their boundaries. The matrix does not exhaust every cell above. See also [numeric positions and bounds](../LanguageChecks/ValueMatrix.cs) and the [language checks](../LanguageChecks/).

The [protocol test](../Editor/tests/give.cjs) uses a real language server with versioned buffers. The [VS Code test](../Editor/tests/preview.cjs) starts with a blank file in a disposable profile, modifies the starter, runs the new example and navigates to a later member. Run `sh Experiments/Editor/build.sh` then `sh Experiments/Editor/tests/preview.sh` with Node, npm and desktop VS Code.

## Choose a fare before calling a method

[Fares.gv](../../examples/learn/Fares.gv) computes ticket prices in cents. A party of four pays 600 each. A group of five pays 450 each. The receiver of `Total` is a choice between two `Price` values.

```sh
./give test examples/learn/Fares.gv
printf 4 | ./give inspect examples/learn/Fares.gv -
printf 5 | ./give run examples/learn/Fares.gv -
dotnet run -c Release --project Experiments/ExpressionChecks
```

On the first input, `Require` validates `Party`, the 450-cent arm stays unused and `Select` supplies 600 to the multiplication. The second input returns `"2250"`. Zero fails validation. A large enough group overflows at multiplication.

Remove just the parentheses around `if … else …`. The method still belongs to the selected value. Replace `.Total(party.size)` with `.Total(party.IsGroup())`. The editor highlights the Boolean and reports that argument 1 needs an integer. The receiver is implicit. Restore the valid expression and try **Go to Definition**, hover, completion after the dot and parameter hints. The [language server test](../Editor/tests/give.cjs) exercises those edits without saving.

[Substitution.cs](../ExpressionChecks/Substitution.cs) tries sixteen producers in sixteen positions for seven type spellings, including [local functions](../ExpressionChecks/Lambdas.md), their arguments and their results. It checks 1,792 programs and 112 wrong-type edits on both scalar and retained paths. Values travel through the checked and guided evaluators after serialization. Another 32 cases check safe widening, including subtracting the smallest `int` from zero as a `long`. Separate controls vary a receiver without changing validation, the number of reads or the obligation to finish two ordered effects. These checks cover ordinary values. They give no additional permission to write to a location, use a run-time size as a closed bound or select an overload by its return type.

## Move a meeting

The [rescheduling example](../../examples/periods/Reschedule.md) uses a private helper in one source file, imported nested records from two more and a service in a fourth. Run `python3 -B Experiments/LanguageBreadth/periods.py` for the linked CLI, a [JavaScript caller](periods.cjs), the package, a compact round trip and separate visibility and identity checks. Its 1,728 triples of original and proposed ticks include cases that distinguish replacing both endpoints from making two intermediate records. The [editor checks](../Editor/tests/periods.cjs) exercise cross-file access, the foreign return diagnostic, binding order and recovery. This is evidence for E04, E05, N06, N11 and R06. Functional update syntax remains a proposal.

## Experiment with ordinary properties

The [isolated lab](../LanguageLab/) runs the proposed invoice and applies the same library to a service. Its [checks](../LanguageLab/check.py) try R04–06, R08, C01–03 and G01–07 with property reads, an update, explicit and inferred arguments, extension conflicts and a getter returning another validated product. The lab checks unsaved edits, navigation and completion in a separate development host. The [generics and extensions inventory](Surface.md#9--generics-and-extensions) separates these experiments from the subset that runs in ordinary Give.

## Schedule one reminder

[Schedule a reminder](../../examples/reminders/README.md) from an optional pasted delay. It combines a line collection, nested returns, a byte fold, typed parse failure and an admitted write. Run `python3 -B Experiments/LanguageBreadth/reminders.py`. The [independent reader](reminders.cjs) checks 101 inputs. The [request checks](reminders.py) compare every result, fault, provider call and publication on 979 requests per mode at one and four workers. Requiring the acknowledgement and then dividing by it leaves zero committed writes. The [editor suite](../Editor/tests/application.cjs) traces an imported function back to the first part and its resulting fields to the last.

This covers parts of F05, F07, B02, A03–05 and A08–09. Nested terminal returns require an alternate return on every path. A fall-through guard clause and general iteration syntax remain open.

## How to promote an inventory row

1. Write a complete ordinary program, one refactoring and a neighboring failure. Include the result, diagnostic or allowed trace. Identify any existing program that would change meaning.
2. Decide which part belongs to syntax, type checking, the computation model, a library or a host. When an existing model cannot express the rule, give a minimal independent model witness or name the missing concept.
3. Extend the applicable matrix with the concrete producer or consumer. Check exact effects and the invalid case. Demonstrate the edit in the language server. Document unsupported backends separately.
4. Update the [current reference](../DeveloperPreview/Language.md) and link the tests before moving a row to **Now**. Preserve old artifacts or specify versioned migration. A benchmark does not establish language coverage.

### Check the ordinary generic callers

Use the Release compiler and request host from this tree. From the checkout root run the commands below. The collection scripts create temporary manifests, compare source and pinned packages, and send both successful and failing requests.

```sh
dotnet build Experiments/Library -c Release
dotnet build Experiments/RequestHost -c Release
dotnet build Experiments/RecordRunner -c Release
for sample in picks stops
do
    python3 -B "Experiments/CollectionContracts/$sample.py" --omit || exit 1
done
for sample in guarded keyed readings labels shipping parcel_invoice
do
    python3 -B "Experiments/CollectionContracts/$sample.py" || exit 1
done
for suite in GenericChecks GenericRecordChecks GenericForeachChecks GenericPairModules PairOpenChecks ExpressionChecks
do
    dotnet run --project "Experiments/$suite" -c Release || exit 1
done
```

| Question | Observable result |
| --- | --- |
| Does a call with omitted type arguments change the work? | [Transit](../CollectionContracts/stops.py) compares nine inferred calls to their explicit forms. [Parcels](../CollectionContracts/parcel_invoice.py) checks the ordered visits for a free pickup, repeated parcels, missed keys and faults. |
| Can the caller combine shipments for one bay? | [Picking](../CollectionContracts/Picking.gv) keeps encounter order and repeated values. Its capacity limit stops appending. The traversal still visits the remaining input. |
| Can a generic helper index ordinary integer keys? | [Keyed rows](../CollectionContracts/KeyedRows.gv) pair a key with each payload. A lookup on mismatched columns selects the fallback before the first visit. |
| Can a caller break the two-column invariant? | [Readings](../CollectionContracts/Readings.gv) owns both arrays. Constructing a journal or projecting an array from a consumer fails with `GV2090`. |
| Can a caller tell a miss from an empty label? | [Bin signs](../CollectionContracts/BinSigns.gv) uses the Boolean carried by [Lookup](../CollectionContracts/LabelBatch.gv). It checks the uploaded batch separately so malformed input stays distinct from an empty batch. |
