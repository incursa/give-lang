# Translation checks for Give specialization

Run from the research checkout with .NET 10.

```sh
dotnet run -c Release --project Experiments/TranslationChecks
dotnet run -c Release --project Experiments/TranslationChecks -- --out new-evidence
```

The built-in cases compile ordinary Give sources. Each positive optimization case sends the reloaded package through `GiveSpecialization.Apply`. Other cases deliberately alter the source or a retained payload, loop capture or export. The checker itself reads both artifacts independently. It uses the verified package format, record layouts, checked column codec and checked runner. It never calls the optimizer's fact, demand or rewrite passes to decide equivalence. The [formal verification owner](../../PERSISTENT_MODE.md#formal-verification-ownership) maintains these judgments independently.

For the complete regression, including both real libraries and a tariff listing, run the following from a clean checkout with Python 3 and .NET 10.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/give-translations.XXXXXXXX)
python3 -B Experiments/TranslationChecks/check.py "$work/evidence"
```

The [driver](check.py) builds this checker, calls `./give package` with and without specialization and checks the digests in each report. The `direct/pair` and `hashed/pair` directories retain two implementations of Digit. Their specialized artifacts are byte-identical. In `rows/pair`, enumerating the tariff schedule keeps the two 92-byte columns with their original contents and drops a 144-byte offset table. The `cases` subdirectory includes intentionally incorrect translations. The test expects concrete counterexamples for those changes, including two earlier compiler regressions. A production mismatch would require investigation.

Two optional solver checks cover [signed row reductions](Grouped/README.md)
and [the cursor distance and visit budget](Progress/README.md).
The verifier challenges the bounds actually selected for a batch, including the
case where the original order fits and regrouping could overflow.

## Compare two CLI artifacts

Use fresh paths. The example includes the whole character domain in the structural question.

```sh
set -- --entry Incursa.FastDigits.Digit examples/collections/FrozenDictionary.gv \
  examples/fastid/dictionary/Encoding.gv examples/fastid/frozen/Alphabet.gv
./give package "$@" > before.json
./give package --specialize "$@" > after.json
dotnet run -c Release --project Experiments/TranslationChecks -- \
  --pair before.json after.json --out digit-evidence
```

For the earlier library substitute `Experiments/DictionaryExamples/Direct.gv` when present. For enumeration on the hash library use `--entry HashTariffs.Rows examples/collections/FrozenDictionary.gv Experiments/DictionaryExamples/HashTariffs.gv` as the package arguments.

An optional `--out` requires a new directory under an existing parent. Each case has `before.json`, `after.json` and `report.json`. A supplied pair uses the case name `pair`. Reports record the exact SHA-256 of both retained byte streams, analysis budgets, checked pair counts, verdict and any repeated witness. With no output directory, pair mode prints the report. Only canonical packages up to 1 MiB each are admitted. Malformed or noncanonical artifacts are input errors.

| Pair status | Meaning |
| --- | --- |
| 0, Proved | Identical verified bytes, or matching demand graphs for all host-free roots and exact preservation of all protected paths |
| 2, Counterexample | A different checked outcome or iteration trace on the same input and visit limit, repeated on fresh packages |
| 3, Unknown | Unsupported boundary, unmatched graphs, or incomplete analysis with no repeated mismatch |
| 1, input error | Invalid invocation, artifact or destination |

The built-in suite succeeds when all expected verdicts hold, including negative controls. A differential match alone never becomes a proof. A changed export set or grant is outside the supported relation and cannot receive a graph proof. Treat both Unknown and Counterexample as insufficient to authorize a transformation.

## Check a route with validated keys

[Picking](../../examples/collections/sets/Picking.gv) counts distinct stops in a [set](../../examples/collections/sets/Set.gv). A dispatcher can pass that answer to `Dispatch.Minutes` and call `Dispatch.Confirm` separately to validate an individual bin. Adding bin 7 leaves three stops and costs 45 minutes. Bin 8 adds a stop and costs 60. The [route test](RouteCases.cs) builds the package from editable libraries and again from their pins. The two builds must produce identical bytes.

In the `route-time` output directory, compare `before.json`, `after.json` and `report.json`. The [ordinal theorem](../../examples/collections/Ordinals.gv) removes an indexed read in `Dispatch.Minutes`. The column still supplies the count for the range check. The independent validator checks all five stored ordinals, the successful address range 0 through 4 and the remaining graph. This covers every signed 32-bit stop count, including the out-of-range result of −1.

The report lists `Picking.main` and `Dispatch.Confirm` under `UnchangedCompletionRoots`. Both depend on the same [bin validator](../../examples/collections/inventory/bins/typed/Locations.gv). Its explicit completion requirements stay intact. A separate 117 checked comparisons exercise all three entries at three visit limits.

Change just the validator to exclude bin 12345. The default samples miss it, but the changed definition blocks proof. The `route-bad-validator` case includes that input and reproduces `Contract` instead of 12345. Likewise, changing the last column cell to 44 prevents the ordinal rewrite. Comparing that program with the old optimized one at four stops gives 660 minutes versus 60. Relabeling the record owner or reordering successful prerequisites leaves the sampled answers unchanged and still yields `Unknown`.

## What a proof covers

For every legal input to each selected root, compare the checked return value or first propagated scalar failure kind, including validation failures. Preserve the order of prerequisites, predicates and strict operands, selection of lazy branches and deferred fields, sharing of potentially failing or observable work, and the sequence of iteration events including step names, counts, visits and early stops. The claim includes a common iteration quota, assuming other resources suffice and the observer is passive. Slot IDs, call frames, work charges, timing, cancellation, host stack traces and finite work or call quota behavior are outside the claim. Total, unobservable constant work can disappear.

Exact byte identity preserves the program including any effects, receiver ordering and link requirements under the same host environment. No provider is ever bound or replayed. Changed programs require identical exports and signatures, at least one host-free root, and no linked scalar composition or published record. Public signatures in this fragment are one `int` or `char` to `int`, two `int` arguments to `int`, or zero arguments or one `text` argument to `text`. The graph distinguishes each argument by position. For two integers the checked samples pair each first argument with its bitwise complement and with itself. A repeated mismatch also records `SecondInput` in the witness.

In a mixed package the checker protects every root with a host requirement on either side. It compares the complete grant declarations, including operation names and types, modes, resources and ordered group lists. Starting at those roots, it requires exact canonical single-body documents for every ordinary callee, loop step and retained fold step, including shared helpers and dormant code. This retains guards, completion roots, predecessor order and literal contents. Identical documents give identical outgoing edges, so traversing all edges on one side suffices. A mismatch or exhausted closure budget returns Unknown before any execution. The proof assumes the same external environment and makes no prediction about provider responses.

Only roots with empty requirements on both sides undergo differential replay. When several such roots share a package, an explicit `After` edge in any reachable definition on either side requires [exact canonical comparison](ProtectedClosures.cs) of that root and every transitive definition. This includes owner-qualified layouts, validators, completion order, captured arguments and dormant steps. The other pure roots must pass graph comparison. At least one must remain. A shared callee must satisfy every applicable check. The budget covers the completion scan, both definition indexes and the full closure. Changed completion paths cannot obtain a proof this way, though replay can still expose a concrete disagreement.

Each graph-expanded body must have a single result root. Ordered work, completion edges, recovery and unsupported operations prevent a graph proof when encountered. A changed helper shared with a protected path cannot qualify through the pure graph rule.

For a demanded `Fold` or `FoldBytes` with `int` or `long` state outside an ordinary loop step, the checker compares the guarded source and strict seed in order. It charges the complete typed closure of the named pure step against the proof budget, even for an empty input. The same validated count or bytes, initial state and step give the same first fault or next state at each index or octet. A changed step or transitive helper invalidates that proof. Replay may still find a concrete counterexample. Otherwise the verdict is Unknown. This argument covers values and faults. It makes no claim about metering, cancellation or a host call ceiling. The [32-bit](FoldCases.cs) and [64-bit](LongFoldCases.cs) controls include an unchanged helper, a transitive edit, invalid counts, a failing seed on zero visits and a difference beyond the ordinary sample set.

1. Instantiate each pure call with its own shared cells. Parameters alias the caller's suspended operands. Resolve a projection using that artifact's own verified field offset. A record constructor suspends its fields. A guarded record can be projected only where the same signed predicates have already succeeded.
2. Remove a selection or a granted guard only for a closed, successful decision. The rules cover numeric literals, truth conversions, comparisons and integer column counts validated on the actual bytes. A damaged literal count stays a potentially failing operation. Open guards, selections, requirements, arithmetic, reads and formatting remain ordered operations.
3. For a counted loop, compare the source and seed and one transition with distinct symbolic state and index. Each demanded capture refers across a boundary to its actual outer producer. Unused captures require no evaluation. Corresponding transitions have the same stop flag, next state or failure for any matching incoming state, index and shared outer cells. Induction gives equal visits through completion, a fault or an earlier quota stop. The checker never unrolls the input count.
4. Compare the two graphs with a bijection on nonnumeric nodes, including the loop and capture boundaries. Merging two independent loops or duplicating a shared loop can change observations even when both return the same number. A structural mismatch can also be harmless, such as adding zero, so it only withholds proof.

The graph pass permits eight exports, 64 bodies per artifact, 16 inputs and 16 guards per activity, and 96 active expansion levels. Each artifact has 65,536 structural units for frames, slots, edges, projections and comparison work, and 2 MiB for literal contents, copies and codec debits. For protected paths each distinct body consumes structural units for the body, slots and edges and its full literal byte count before canonical comparison. The remaining budgets apply to the graphs. Graph comparison work is charged on the left. A lower test budget may yield Unknown. Parsing, package verification and differential replay have separate bounds.

## Text ranges

The checker compares `Length` (UTF-16 units), `CodePointCount` (Unicode scalars) and `CodePointRange` as three distinct checked operations. For a slice the graph keeps the receiver, lower endpoint and exclusive upper endpoint in order, with their guards and shared producers. It never folds a range, assumes valid bounds or reorders endpoint arithmetic. A helper with the same spelling still follows the ordinary call rule.

With the Release tools built as below, run the [range controls](ranges.py) into a new directory.

```sh
python3 -B Experiments/TranslationChecks/ranges.py new-range-evidence
```

Each proof covers all admitted inputs for the compared roots. The separate text replay samples include the empty string, NUL, combining marks, supplementary scalars and a joined emoji. A repeated mismatch records the exact string in `Witness.TextInput`. The controls alter bounds, aliases, the unit of length, checked failure order, a dormant branch and a column element. A changed unsampled arm or duplicated slice remains Unknown even with matching samples. A changed provider-only program gets no replay. Logical data charges and work and call ceilings remain outside the graph claim.

## Long arithmetic chains

For unguarded strict int addition, subtraction and multiplication, expand the left operand chain within one body using a stack of the original memo cells. Each descent costs a structural unit. Stop at a guard, a body boundary, a previously built cell or any other operation. Visiting those cells from the bottom up keeps each operand in its original position, including every checked intermediate and shared result. Calls, guarded operations and right operands still use the bounded recursive path.

Run the [focused CLI replay](limits.py) with the Release tools built from the same checkout.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/TranslationChecks -c Release -m:2 -nr:false
python3 -B Experiments/TranslationChecks/limits.py new-limit-evidence
```

The [limit fixtures](../LibraryProofChecks/LimitChecks.cs) use a ten-addition replacement on two rows. The checker proves the transformed 255-, 256- and 257-activity bodies, including the unused second parameter, and programs with one and two continuation calls. The proof charges every expanded slot to the structural budget. Independent edits redirect the index, swap parameter uses, widen a guard, introduce an overflow or erase an earlier division fault. A difference at an unsampled input and a deeply nested right operand both remain Unknown.

## Replay controls

Replay uses common visit limits of 16, 0 and 1 and fixed samples including signed or Unicode boundaries. A witness records character inputs as scalar codes. Each checked run has separate safety bounds of 256 calls, 8,192 slots, 64 iterations and 1 MiB of logical data. A work or call refusal skips that pair. It cannot establish a mismatch. The checker compares results and the full ordered event stream, then repeats any mismatch after reloading both packages.

The suite includes a direct reader, sparse scan, mixed and hidden callers, a loop sharing a helper with a constant caller, transitive calls, validator and fallback demand, malformed live and dormant data, and discarded captures. Deliberate corruptions reproduce `Main(3)` returning 4 instead of 20 and `Charge(2)` returning 9 instead of division by zero. Another swaps two retained byte captures, yielding `[91=7]` instead of `[7=91]`. A change confined to input 12345 evades the fixed samples and remains Unknown.


The mixed-root cases keep an ordered ledger, a grouped journal and a read while a separate pure quote changes. They also exercise two sites sharing one step and a sole zero-count site. Changing only that unvisited step gives Unknown. A wrong pure sibling still produces a checked counterexample, and an unsampled change in that sibling stays Unknown.

## Independently checking a read replacement

The built-in tests include small unrelated tables, hand-edited candidates and independently compiled arithmetic replacements. To also reproduce the compiler rewrite, use a checkout with the `--proofs` option and the ordinal library.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/give-ordinals.XXXXXXXX)
python3 -B Experiments/TranslationChecks/ordinals.py "$work/evidence"
```

The [driver](ordinals.py) specializes the same Digit entry twice with 635 constant iterations, supplying the proof file only for the second build. It keeps both canonical wires and their SHA-256 report in `digit/pair`, alongside separate cases for deliberate changes. The original stores 172 bytes of values and 216 bytes of offsets. Only the unchanged 216 bytes of offsets remain. The driver also keeps the original proof input and a rejected derivation that cites the wrong premise. The validator accepts just the two executable packages. It has no access to compiler proof decisions.

The [read rule](IdentityReads.cs) compares a demanded `ColumnGet.int(data, index)` with a strict int expression under the same ordered guards. It checks each expanded use outside loop steps. The index producer must still match, including sharing and all operations that could fail before the read. The disappearing data operand must resolve to immutable bytes. It may have guards only when the exact predicate cells with the same polarity have already succeeded at the read.

* Decode each distinct literal with the checked int codec. Require 1 to 256 cells. Evaluate the actual candidate expression at **every** zero-based position and compare it to the corresponding decoded cell, including positions unreachable in this program. Each intermediate operation must succeed with checked int semantics. The supported expression uses `Copy`, `Add`, `Sub`, `Mul`, enabled literals and one shared producer, possibly repeated. The first descendant with the original index operation nominates that producer. The graph comparison must still establish its exact correspondence. A missing producer, another variable or a separately retained intermediate prevents proof. Each cell, expression visit and codec debit consumes the existing structural or literal budget.
* Bound successful index results using literals, guarded values, unions of selection ranges, checked int subtraction and the extrema of whole decoded columns. Other producers start with the full int range. Intersect this range with signed comparisons of that same index cell to literals on the read's guard path. Require a nonempty interval wholly within the table. A bound on a successful inner read leaves its own address check and possible fault in the graph.
* Require the remaining graph and all other roots to pass the existing checks. A changed read inside a loop step, a still-unbounded caller, a changed protected closure or a depleted budget prevents this proof. A repeated checked mismatch still yields a counterexample where replay is allowed.

Both early returns and short-circuit tests are handled by following only forced branches of a successfully evaluated guard. A zero result from `Select(p,3,0)` requires a false `p`. A false result from `Select(Flag(p),p,q)` requires a false `p` and a demanded false `q` when both occurrences of `p` are the same cell. A guard can be peeled from a literal only after the same signed predicate has succeeded. An ambiguous choice contributes no bound. The original selections remain in the ordered graph.

The [driver](check.py) also rebuilds the two `Shipping.Quote` pairs from [the inference controls](../ModelLanguage/inference.py) in `quote-ordinal` and `quote-rates`. A true `Select(Flag(p),q,p)` requires that exact shared `p` to be true before demanding a true `q`. Here `p` checks that the input is nonnegative. The true arm checks the same input against a guarded `ColumnCount.int`. The validator uses that count as an exclusive upper bound only when its guards are established and its immutable bytes equal the validated read table. The graph must still match the count and its prerequisites. The resulting range is 0 through 2 for both tables. The candidate copies the index in one case and adds the shared index to itself in the other. Both retain the table for counting.

The suite proves `n+n`, `n+7` and `(n+7)*(n-1)` from their actual tables. It detects a wrong second occurrence, different arithmetic and overflow in `(n+2147483647)-2147483647`. Overflow only on an unreachable row prevents proof but supplies no checked witness. A separate rule compares one binary operation against a copy of one operand when the other is a settled literal. For addition, subtraction and multiplication the resulting function is affine. Fixing both int endpoints in widened arithmetic proves identity throughout the interval and rules out overflow for that operation. Comparing the retained operand graph still preserves a fault in `0+(18/n)`.

For Digit the successful offset lookup followed by subtraction and the miss branch together give a range of −1 through 31. The guard excludes negative indices at the values read. The resulting 0 through 31 bound covers the full legal character input domain without enumerating it. A retained offset of 33 at an accessible cell instead gives a repeated Bounds failure versus 32. Placing 33 at an alias handled earlier leaves the conservative range too wide and yields Unknown.

On a complete proof using this rule, `IdentityReads` identifies the original entry, body, slot, table count, inclusive demanded range and root replacement operation for each matched read. This report field records equality to the replacement expression for any supported contents. `SampledLogicalBytes` groups completed checked comparisons by logical byte counts. In the Digit fixture 21 of 45 comparisons drop from 776 to 432 bytes, six remain at 432 and 18 remain at zero. These samples do not prove a work bound or equivalence under finite byte, work or call limits.
