# Retained continuations and guarded regions

A private loop state belongs to the plan that builds and uses it. An ordinary
helper may receive the individual values projected from the state. Its argument
list cannot include the private `locals.*` product. The first parameter of a
verified block step is the exception. See [iteration](../Computation/Iteration.cs),
[entry verification](../Computation/EntryRegistry.cs) and
[ADR 0002](../../docs/decisions/0002-values.md#compilation-scale).

## Reproduce

From the repository root, restore the project once on a new checkout. Run
the groups separately to distinguish model verification from source lowering.

```powershell
dotnet build Experiments/ContinuationChecks -c Release --no-restore -m:1
$runner = 'Experiments/ContinuationChecks/bin/Release/net10.0/ContinuationChecks.dll'
dotnet $runner --filter model
dotnet $runner --filter controls
dotnet $runner --filter regression
dotnet $runner --filter regions
dotnet $runner --filter returns
dotnet $runner --filter columns
```

The default runs all groups. A rejected valid program fails the check.
`model` builds a pair of counters without the compiler, reopens the package
and checks both execution paths. Its continuations contain the two projected
arguments, one sum and either 125 or 126 individual checked increments.
The negative cases pass the seed or completed state through a call with
matching argument types. Verification must refuse each call and reject even
unused private parameters on initial construction, update and read.

## Source reduction

[Readings.Total](SourceChecks.cs) accumulates a count and the sum of the
visited indices plus one. Then it adds one repeatedly. For input `n` and
`k` additions the result is `n + 1 + n * (n - 1) / 2 + k`. The loop visits
exactly `n` items for the nonnegative inputs under test.

A continuation needs all values used in its suffix and produced before the cut.
Moving the cut past `BlockState` can make the seed an ordinary argument.
Moving it past `Iterate` can make the final private state an argument until
its last `BlockField` projection. Both cuts are invalid. Moving the cut before
the seed or after all projections can keep the state local.

The plain form uses two scalar variables. Each added assignment contributes
a constant and an addition. Returning `value + n` adds one activity to reach
the odd sizes beside the [plan boundary](../../docs/specs/composition.md#source-size-and-representation).

| Source shape | What it exercises |
| --- | --- |
| 123 and 124 additions, with and without the final `+ n` | 254 through 257 activities before splitting |
| 125, 126 and 127 additions | Seed, final state and scalar projection at the first cut |
| 250 through 253 additions | A second cut with a call to the first suffix |
| 384 additions | Several continuations with one loop |
| `Sums` record in a library | The same arithmetic through an unrelated caller and a pin |
| Range with a captured `Rates` record and 140 preceding additions | A cut before the loop and, for the longer suffixes, another after its projections |

The range case places two capture projections between the seed and the
iteration. With 15 trailing additions, the whole loop fits in the last
continuation. With 120 or 122, the loop needs room in an earlier plan.
The divisor in `rates.other` is zero at inputs 2 and 3. Input 2 selects
only the first result and must succeed. Input 3 demands both results
and must report division by zero.

For each valid package, require a successful compile, a stable round trip,
the expected arithmetic and exact visit counts on checked and prepared
execution. A cancelled or over-budget run must leave the next invocation
usable. A missing name must keep its own diagnostic and UTF-16 source span.

## Choosing a cut

[TrySplit](../../Compiler/DataCompiler.Retained.cs) scans backward from
the end of a retained function. At each cut it checks which values the
suffix still needs from the prefix. The call has no guards, so each input
must be unguarded. Its type must also be legal for an ordinary parameter.
Checking the `locals.` prefix covers both the seed and the result of each
iteration operation. The [region search](../../Compiler/DataCompiler.Partition.cs)
and [loop-step search](../../Compiler/DataCompiler.LoopParts.cs) enforce
the same restriction on private state.

An unsafe cut leaves the last valid candidate intact. Continuing the scan
can put the entire loop in the suffix. If that doesn't fit, the suffix
can start after the last projection and the prefix can be split again.
When there is no usable suffix, the compiler still tries a guarded region.
The plan, parameter and loop-state limits are unchanged.

## Guarded record results

A helper with one result can return the original record port, including its
nested layout and defining unit. Multiple results still use the private
scalar product. A helper can't return a value that's available only under a
deeper guard. Keep the corresponding selection inside the cut or put the
guard on the call.

An indexed read can include a bounds check and separate checks for nested
constructors. When those dependencies stay inside a region, the helper keeps
their original order. A completion from outside the region still needs the
[completion pass](../../Compiler/DataCompiler.Completion.cs).

The [region checks](RegionChecks.cs) exercise nested field demand through
source and pinned library calls. Reading a total leaves the tax calculation
dormant. Reading the tax can fail on either the initial price or an update.
A switch selects a row from a one-element array. Each valid input selects
index zero in its own arm. The other arms would read outside the array.
Invalid indices must fail even when the caller needs only the length of a
new array containing that row. The checks reopen the original and specialized
packages and run both checked and prepared execution.

## Indexed returns from a loop

The [wide return checks](WideReturnChecks.cs) compare an early return of
`pages[i]` with a loop that saves an index and stops. The page carries 54,
55 or 64 integer fields. Combined with the previous eight-field block and
two control fields, these exercise state widths of 64, 65 and 74.

For a multi-field row or an oversized step, the
[indexed row lowering](../../Compiler/DataCompiler.IndexedRows.cs) can
carry the selected index. It needs a read of an unchanged captured array.
The index keeps its original expression and guards in the step. On a
return, the caller uses that index and the same array cell to read the
row. A break or an empty loop must leave the read dormant. A branch
without a return can supply the compiler's unused payload. Two distinct
return values, a computed array or a serial obligation need separate
handling. The mixed and computed fixtures bind successfully and reach the
retained plan limit when no bounded cut preserves their dependencies.

A field projected directly from an indexed row can use its original
column producer under the same guard and constructor prerequisites.
This lets liveness discard unused siblings before the step is split.
The checks include a caller that observes the length of an array built
from the last nested field. An out-of-bounds read must still fail even
when no payload leaf is needed.

## Projected loop inputs

A loop can read one field from each of several wide arrays. The
[projection checks](ColumnChecks.cs) use four arrays of 64-field rows.
In a range loop the state, index, four data columns and their lengths fit
in ten input slots. Passing four whole rows to a helper still requires all
their fields and exceeds the input budget.

The [capture pass](../../Compiler/DataCompiler.Captures.cs) counts the
inputs after removing unused parts of generated row reads. A nested
projection can follow an existing constructor only while the guards and
prerequisites agree. Its bounds check keeps the original index and source
location. Source expressions, including index computations, are still
available for dependency checks and constant evaluation.
