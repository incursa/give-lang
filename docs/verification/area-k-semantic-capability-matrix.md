# Area K semantic capability matrix

Thread 1 covers [independent verification](../work/README.md) of the
[22 comparisons](../specs/semantic-probes.md#run-the-comparison),
[composition](../specs/composition.md) and
[observable execution](../specs/execution.md#observable-execution).
This evidence is for the compiler under test `a64249e`
on Windows x64, .NET SDK 10.0.302, runtime 10.0.10, Release. The compiler
assembly SHA-256 was `edf78684a6f58c7cedd8cd80ef70da5702805f6250a7bfe890266977b364886f`.

| Scope | Verified | Failing | Unsupported |
| --- | ---: | ---: | ---: |
| Original comparisons, counting each side | 38 | 6 | 0 |
| Substitutions, demand, imports, products and families | 949 | 0 | 0 |
| Required refusals | 25 | 0 | 0 |
| Depth, width, access and headers | 81 | 15 | 1 |
| All case IDs | 1093 | 21 | 1 |

- **Verified** means the sampled value, fault, required refusal or other listed observation matched the rule.
- **Failing** means a valid probe missed a required observation. A passing companion cannot close it.
- **Unsupported** identifies a documented representation boundary with its own diagnostic. Refusal leaves support open.
- **Untested** identifies paths outside the evidence. They contribute no cases to the counts.

The [round 2 replay](area-k-semantic-round-2.md) records the separate
revision results. The [integration replay](area-k-semantic-integration.md)
covers the combined compiler, typed token consumers, plan identifiers
and browser compiler checks against the same expectations.
The [compiler boundary checks](area-k-semantic-boundaries.md) isolate
the ordinary Windows stack path separately from the matrix worker.

## Reproduce a result

Use the repository root and .NET 10 with projects restored to the same
artifacts path. Reuse built dependencies by adding `--no-dependencies`
to the build when the compiler already matches the revision under test.

```powershell
$build = 'Experiments/SemanticChecks/obj/sdk10'
dotnet build Experiments/SemanticChecks -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false --artifacts-path $build
$checks = "$build/bin/SemanticChecks/release/SemanticChecks.dll"
dotnet $checks --strict --filter pair/
dotnet $checks --strict --filter sub/ --filter chain/ --filter demand/ --filter read/ --filter block/ --filter iterate/ --filter import/ --filter product/ --filter family/
dotnet $checks --strict --filter reject/
dotnet $checks --strict --filter deep/ --filter access/ --filter layout/ --filter header/
dotnet $checks --show --strict --filter pair/unused/B
dotnet $checks
```

[SemanticChecks](../../Experiments/SemanticChecks/Program.cs) selects the
union of case-sensitive ID prefixes. `--show` prints the exact Give sources
and the observations. `--strict` exits 1 for any Failing or Unsupported case.
The default regression run prints the same differences and exits 1 for a new
failure or a change to the recorded phase, code, span or result. A repaired case must meet its original expectation to
become Verified. Invalid options and unmatched prefixes exit 2.

Each positive source has an independent answer. The harness reloads the
retained model, checks that its bytes round-trip, then checks each input on
both `RunChecked` and `Run` against that answer. Results include the fault
class, read count or visit count where specified. Agreement between paths
alone earns no credit. A refusal checks the first diagnostic's phase,
code and exact source span. Offsets below are zero-based UTF-16 with an
exclusive end. Counts are per case ID, regardless of samples or executions.

## All 22 comparisons

[Pairs.cs](../../Experiments/SemanticChecks/Pairs.cs) follows the
[specification script](../specs/semantic-probes.md#run-the-comparison) in
order. The emitted sources matched all 44 script inputs. Use `pair/<name>/A`
and `pair/<name>/B` for each row. Both sides take 7. The expected answer
applies to each side separately. Rows 1 through 15 and 20 compare explicit
and inferred type arguments. The S numbers refer to the
[semantic audit](../specs/semantic-audit.md#p0-fix-inconsistent-acceptance-first).
All 22 A cases and 16 B cases verified, so **16 of 22 comparisons verified**.

| # | Name | Rule and independent reason | Expected | A | B |
| ---: | --- | --- | ---: | --- | --- |
| 1 | `method` | S01. `Foo(n).Get()` returns the stored integer | 7 | Verified | Verified |
| 2 | `recovery` | S01. `Recover(n,1)` keeps the successful input | 7 | Verified | Verified |
| 3 | `static` | S01. `Tools.Echo(n)` returns its argument | 7 | Verified | Verified |
| 4 | `returned-field` | S01. `Attempt(n).value` projects the success | 7 | Verified | Verified |
| 5 | `call-local` | S01. The local function is the identity | 7 | Verified | Verified |
| 6 | `fold` | S01. Seven increments starting at zero | 7 | Verified | Verified |
| 7 | `nested` | S01. The positive arm selects the getter | 7 | Verified | Verified |
| 8 | `contract` | S02. `Id(n)>0` admits the input | 7 | Verified | Verified |
| 9 | `ensures` | S02. `Id(result)==n` holds | 7 | Verified | Verified |
| 10 | `static-body` | S02. The static parameter retains its value | 7 | Verified | Verified |
| 11 | `lambda` | S02. The lambda returns its integer argument | 7 | Verified | Verified |
| 12 | `member` | S02. `self.v` is the constructed value | 7 | Verified | Verified |
| 13 | `operator` | S01. The declared addition sums 7 and 0 | 7 | Verified | Verified |
| 14 | `product` | S03. Project both layers of `Box<Box<int>>` | 7 | Verified | Verified |
| 15 | `open-call` | S04. Inside `Pick<T>`, change `Id<T>(a)` to `Id(a)` for `T a` | 7 | Verified | Failing, bind `GV2082` at `Id` `[78,80)` |
| 16 | `unused` | S04. Removing `var extra=x;` leaves `n>0 && n<8` true | 7 | Verified | Failing, bind `GV2082` at the conjunction `[60,70)` |
| 17 | `count` | S05. `Count(xs)` to `Count((xs))` on a singleton | 1 | Verified | Failing, bind `GV2138` at the call `[80,91)` |
| 18 | `text` | S05. `Length(s)` to `Length((s))` for `"abc"` | 3 | Verified | Failing, bind `GV2138` at the call `[67,78)` |
| 19 | `tail` | S06. Group the full conditional. `Walk(n-1)` still reaches 1 at zero | 1 | Verified | Failing, bind `MS5110` at `Walk` `[64,68)` |
| 20 | `field` | S01. `Foo(n).v` gives the stored integer | 7 | Verified | Verified |
| 21 | `loop` | [COMP-01](../specs/composition.md#generic-iteration-control). `xs` and `((xs))` both yield the only element | 7 | Verified | Verified |
| 22 | `paren` | S07. Changing 64 groups to 65 preserves `n` | 7 | Verified | Failing, parse `MS2010` at `[110,110)` |

Row 15 measures S04. The [preview restriction](../../Experiments/DeveloperPreview/Language.md#when-type-arguments-can-be-omitted)
still calls for explicit type arguments inside an open generic body.
Rows 15 through 19 stop before lowering. Row 22 stops before binding.
These are Area B findings. None of the refused variants reached execution.
See also [FE03, FE07 and FE08](../specs/frontend.md#acceptance-matrix).

## Substitution and observable work

The IDs below are selectors for the linked tests. Braces list alternatives
and `D` is the depth in the same row. Each combination is a separate case.
The checks apply [COMP-01](../specs/composition.md#comp-01-substitute-by-resolved-type),
[COMP-02](../specs/composition.md#comp-02-explain-genuine-constraints) and
[the source rules for demand](../../Experiments/DeveloperPreview/Language.md#demand-failure-and-completion).
X numbers refer to [observable execution](../specs/execution.md#observable-execution).

| Test IDs | Rule and expected observations | Status |
| --- | --- | --- |
| [`sub/<type>/<producer>/<consumer>/<form>`](../../Experiments/SemanticChecks/Substitutions.cs) | COMP-01, FE03. Matrix below. Check inferred substitutions at the original call, including `First(Foo[])` inferring `Foo`. | Verified 756 |
| [`chain/{0..5}/{plain,group}`, `chain/named`, `chain/other-part`](../../Experiments/SemanticChecks/Controls.cs) | COMP-01. Split `Use(order.lines[n].parts[1].Get())` after each prefix or all of them. Index 0 gives 22, switching parts gives 58. Bad first indexes give Bounds before any later lookup. | Verified 14 |
| [`demand/sum/{plain,group,call}`, `demand/regroup`](../../Experiments/SemanticChecks/Controls.cs) | COMP-01, X06. `(max+1)-1` gives Overflow for all three producers. `max+(1-1)` fits. | Verified 4 |
| [`demand/{recover,requires,ensures,validator,choice,empty-fold}`](../../Experiments/SemanticChecks/Controls.cs) | COMP-02, X08. Recover returns 41 for division by zero. Failed gates give Contract even on another field. Zero chooses 23 or leaves the fold seed 12 intact. One fold step demands division by zero. | Verified 6 |
| [`demand/{and,or,equal}`, `read/{and,or,equal}/{plain,group}`](../../Experiments/SemanticChecks/Controls.cs) | [Boolean control](../specs/composition.md#boolean-control), X08. A false left operand skips the right of conjunction. A true one skips the right of disjunction. Equality demands both. Check a fault and all four input pairs with exact read counts. | Verified 9 |
| [`read/{shared,fresh}`](../../Experiments/SemanticChecks/Controls.cs) | X09, X10. One shared read versus two fresh calls. All eight read cases require a grant, the right input and zero calls on pre-cancellation with the original token. | Verified 2 |
| [`block/{function,nested,branch,counted,each,exit}/{local,group,call}/{plain,unused}`](../../Experiments/SemanticChecks/Blocks.cs) | [S16](../specs/semantic-audit.md#s16-bind-ordinary-blocks-consistently), FE06. On inputs 0 and 3 expect respectively (2,2), (2,2), (0,2), (0,6), (4,4), (19,2). | Verified 36 |
| [`import/{source,pin}/{direct,group,accessor}`](../../Experiments/SemanticChecks/Imports.cs) | COMP-01, COMP-02, X06. `Transit` infers `Kit`'s `Distance` and reads `n+3`. Public access to private storage round-trips `n`. | Verified 6 |
| [`iterate/{source,pin}/{direct,group,alias,field,helper}/{empty,two}`](../../Experiments/SemanticChecks/Imports.cs) | [Generic iteration](../specs/composition.md#generic-iteration-control), X12. `Last<Ticket>` yields seed 47 with zero visits or the last seat `n` in two visits. Copy then iterate takes four. One visit short must exhaust the budget. | Verified 20 |
| [`product/<recipe>/{local,direct}/{infer,explicit}`](../../Experiments/SemanticChecks/Products.cs) | S03, FE08. `box`, `boxes`, `pair`, `box-pair`, `pair-box`, `pairs`, `right`, `mixed`. Follow the live slot through up to six layers. Expect the input, never a sibling 37 or 41. Inferred calls must expose the full type. | Verified 32 |

The substitution matrix uses `int`, `bool`, `record` (`Foo`), `box`
(`Box<Foo>`) and `rows` (`Foo[]`). Each receives `parameter`, `construct`,
`local`, `field`, `index`, `call`, `member`, `choice`, `source` and `pin`.
The last two call a separate generic library. Numbers and Booleans also
receive `literal` and `constant`. Cross all 54 combinations with `typed`,
`var`, `argument`, `return`, `field`, `replace` and `infer`, each in `plain`
and `group` form. For inputs -3, 0 and 7, ordinary values return their input
and Boolean observations give 17, 17 and 11. The fixed inputs always give
7 or 17. Every pinned case reopens the exact bytes and rejects a wrong digest.

## Required refusals

Each selector starts with `reject/`. These are negative controls under
[COMP-02](../specs/composition.md#comp-02-explain-genuine-constraints),
[COMP-04](../specs/composition.md#comp-04-identify-the-first-failing-boundary)
and [FE01, FE06 through FE08](../specs/frontend.md#acceptance-matrix).
[Refusals.Reject](../../Experiments/SemanticChecks/Refusals.cs) marks the
expected span with `@...@` in the fixture, then removes the markers.
Standalone negatives also require the package to reject the same source
at the same span and code.

| Test suffixes | Required first observation | Status |
| --- | --- | --- |
| [`unknown`, `untaken`](../../Experiments/SemanticChecks/Refusals.cs) | Bind `MS5105` on the unresolved name, including an unselected arm | Verified 2 |
| [`conflict`, `missing`, `nominal`, `closed`](../../Experiments/SemanticChecks/Refusals.cs) | Bind `GV2084` for conflicting evidence, no evidence, distinct declarations of the same shape or distinct closed arguments | Verified 4 |
| [`wrong-index`, `missing-field`, `update`](../../Experiments/SemanticChecks/Refusals.cs) | Bind `GV2032`, `MS5100`, `MS5108` at the Boolean index, unknown field and wrong replacement respectively | Verified 3 |
| [`open-arithmetic`, `iteration`](../../Experiments/SemanticChecks/Refusals.cs) | Bind `GV2082` for arithmetic on unconstrained `T` or mutation of a grouped active source, even if uncalled | Verified 2 |
| [`stability`, `progress`, `cycle`, `layout`](../../Experiments/SemanticChecks/Refusals.cs) | Bind `GV2034` for a changing bound, `GV2139` for a skipped increment, `MS5110` for `Walk(n)`, `GV2087` for a recursive layout | Verified 4 |
| [`scope`](../../Experiments/SemanticChecks/Blocks.cs) | Bind `MS5105` outside the declaring block | Verified 1 |
| [`owner/{source,pin}`, `private/{source,pin}`](../../Experiments/SemanticChecks/Imports.cs) | Package `MS3058` on a foreign value of the same shape or `GV2090` on a private field | Verified 4 |
| [`arity/{2,32}`, `delimiter/{1,63,64}`](../../Experiments/SemanticChecks/Expressions.cs) | Bind `MS5108` on the wrong argument. A missing close gives parse `MS2001` at the insertion point, preserves `Next` and the source, then binds after incremental and fresh repair. | Verified 5 |

## Generated types, depth and width

[Families.cs](../../Experiments/SemanticChecks/Families.cs) implements
[COMP-03](../specs/composition.md#comp-03-carry-a-finite-family-through-every-layer)
and [COMP-04](../specs/composition.md#comp-04-identify-the-first-failing-boundary).
The generators are deterministic. The `family` prefix expands to
`family/{1,2,3,10}/{forward,reverse}/{source,pin}`. Each `Syntax.TokensD`
has two identical side children and one live spine ending in `Syntax.Trivia`.
`Support.QueueD` has a single child at each level and ends in `Support.Note`.

| Test IDs | Expected and observed behavior | Status |
| --- | --- | --- |
| `family/.../{direct,locals}` | Each leaf has `84/n`. Inputs 4 and 7 give 21 and 12. Zero gives DivisionByZero and -1 gives Contract. | Verified 32 |
| `family/.../count` | Count is 3 even at zero. At -1 the immediate leaf validator gives Contract at depth 1. At deeper levels only the outer constructors are demanded. | Verified 16 |
| `family/.../replace` | Replacing the middle leaf through an alias adds 5. Encoding old and new as `100*old+new` gives 2126 or 1217. Whole component publication checks every owner, label, length and leaf on both paths, host mutation isolation and both faults. | Verified 16 |
| `access/{1,2,3,10}/{empty,bad-index}` | Count an empty array as zero and reject access with Bounds. | Verified 8 |
| `access/{1,2,3,10,31}/{direct,locals}`, `access/32/locals` | Same four leaf outcomes through direct access or a saved value per level | Verified 11 |
| `access/32/direct` | `Build(n)` followed by 32 copies of `.children[0]` and `.value` gives parse `MS2010` at `[454,454)` before any lookup. | Failing 1 |
| `layout/depth/{1,31,32}`, `layout/fields/1`, `layout/fields/249` through `254` | Outer count of an empty array is zero. Vary only nested array depth or the number of integer fields in `Item`. | Verified 10 |
| `layout/depth/33` | Bind `GV2087` at `Row32[]` `[1296,1303)`. The [collection layout](../../Experiments/ArrayChecks/Components.md#nesting-and-width-limits) permits 32 nested arrays. | Unsupported 1 |
| `layout/fields/{255,256}` | `Count(Batch(Item[]()).rows)` should give 0. After binding, lowering `Rows.main` reports 261 and 262 activities respectively, limit 256 per plan. No bounded cut preserves inputs, guards and completion edges. | Failing 2 |

The last row measures a private array with an integer result. The
[public record adapter](../../Experiments/ArrayChecks/Components.md#nesting-and-width-limits)
has separate limits. The failure here is at retained plan construction (Area C).
No model was returned. See [ADR 0002](../decisions/0002-values.md#compilation-scale).

[Expressions.cs](../../Experiments/SemanticChecks/Expressions.cs) exercises
[S07 and source size](../specs/composition.md#source-size-and-representation)
without changing types. `deep/<kind>/D/{direct,locals}` compares a single
expression with one ordinary binding per step. `add` uses seed 37 in
`1 + (37 + 3*i) % 7` from index zero. The cycle 3, 6, 2, 5, 1, 4, 7 sums
to 28. Expected totals are stored separately. No random or clock state is used.

| Kind and depths | Expected observation | Verified | Failing on the direct form |
| --- | --- | --- | --- |
| `add`, 1, 63, 64, 65, 320 | Add 3, 252, 255, 261, 1277 respectively to zero, minimum or the last safe input. The next input gives Overflow. | 8, all locals and direct through 64 | 2, parse `MS2010` at `+` `[175,176)` for 65 and 320 |
| `group`, same depths | Minimum, zero and maximum survive grouping | 8, all locals and direct through 64 | 2, parse `MS2010` at `[110,110)` for 65 and 320 |
| `call`, 1, 31, 32, 56 through 66, 320 | Each `Pass` returns -17, 0 or 23 unchanged | 28, all locals and direct through 65 | 2, parse `MS2010` at `[405,405)` for 66 and 320 |
| `branch`, 1, 16, 17, 32 | Match gives `37+n`, miss at D gives 0, -1 demands division by zero | 6, all locals and direct through 16 | 2, parse `MS2012` at `[325,325)` for 17 and `[334,334)` for 32 |
| `deep/arity/{2,32,33,64}` | Subtract the last parameter from the first. Check a negative result and checked underflow. | 2, arities 2 and 32 | 2, bind `MS5201` at `p32` `[283,286)` for 33 and 64 |

### Separate process and snapshot findings

- **Failing**, host stack. The ordinary suite uses a 16 MiB worker stack.
  In a separate Windows `dotnet.exe` process with a 1.5 MiB stack,
  `--process-stack --strict --show --filter deep/call/57/direct` verified.
  Changing 57 to 58 terminated the process in `DataCompiler.BindGive` with
  stack overflow (`0xC00000FD`) before a diagnostic. Run this reproducer
  only in isolation. This host-specific observation is outside the case
  totals. [Compilation scale](../decisions/0002-values.md#compilation-scale)
  requires an explicit resource outcome.
- **Failing 2**, [`header/{source,pin}`](../../Experiments/SemanticChecks/Imports.cs).
  Use the following pair of files. The standalone tree has namespace
  `Transit` and import `Kit`. `GivePackage.SourceTree("Demo.gv")` preserves
  the text but reports a null namespace and empty imports for `[0,29)`.
  The entry still gives 8 for 7 on both runners. This is a
  [syntax snapshot](../decisions/0007-frontend.md#syntax-belongs-to-the-author)
  finding for Area A under [FE01](../specs/frontend.md#acceptance-matrix).

```give
namespace Kit;public int Next(int n){return n+1;}
```

```give
namespace Transit;import Kit;public int main(int n){return Next(n);}
```

## Cross-checks outside the case totals

- **Verified** regression detection in [the harness](../../Experiments/SemanticChecks/Program.cs).
  With the fixtures changed in memory, `pair/method/A` rejected an expected
  8 instead of 7. One leading space in `pair/open-call/B` moved the diagnostic
  by one and made it unexpected. Substituting an unknown name in
  `pair/method/B` and a valid index in `reject/wrong-index` both failed.
  Giving `pair/open-call/B` the explicit call restored a verified result.
  These controls check the [regression policy](../specs/semantic-probes.md#use-in-regression-tests).
- **Failing** on a CRLF checkout, **Verified** with the original LF inputs.
  The existing [template partner check](../../Experiments/GenericForeachChecks/TemplatePartnerChecks.cs)
  stopped on line 75 at `Changed Series pin.` after 99 pinned links. Building the same
  four-line `series` literal with CRLF gives a digest beginning `4294877f`
  instead of the LF fixture's `22e63b37`. With the original LF test sources
  and examples, all 32 reported groups in `GenericForeachChecks` completed
  against the same compiler. This affects fixture reproducibility under
  [COMP-04](../specs/composition.md#comp-04-identify-the-first-failing-boundary).
  No pin or compatibility requirement changed.

## Limits of the evidence

**Untested** here are the editor and constructed trees, self-hosted
frontend, installation, debugging, device execution, explicit
[CIL, Native AOT and Wasm targets](../specs/execution.md#target-selection),
concurrent cancellation after dispatch, and the rest of the composition
cross-product. These samples establish neither target parity nor a proof
for arbitrary size. For a changed finding, replay its full ID and its
positive and negative companions. Update the evidence and the exact
regression signature together.
