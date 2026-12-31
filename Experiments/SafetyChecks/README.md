# Conditional safety of a Give division

Run `dotnet run -c Release --project Experiments/SafetyChecks` with .NET 10 from the checkout root. The test project references the compiler and runs without external packages. The same command runs the separate studies of [array access and checked failures](ColumnStudy.md) and [the frozen FastId decoder](FrozenLookupStudy.md). Both are bounded experiments. Neither changes the advice API or suppresses execution checks.

```csharp
using Monad.Compiler;

var tree = SyntaxTree.ParseGiveText(new SourceText(
    "record Pair{int x;int y;} int main(Pair p){return p.x / p.y;}", "Example.gv"));
var main = DataCompiler.AnalyzeGive(tree);
SafetyRange all = new(int.MinValue, int.MaxValue);
var report = GiveSafety.Divisions(main, [all, all]);
if (report.UnknownReason is { } reason) Console.WriteLine(reason);
else foreach (var site in report.Sites)
{
    Console.WriteLine(tree.SourceText.Text.Substring(site.Span.Start, site.Span.Length));
    foreach (var check in new[] { site.Zero, site.Overflow })
        if (check.Witness is { } w)
            Console.WriteLine($"{check.Hazard} on ({string.Join(", ", w.Inputs)}). Check {check.Suggestion}");
}
```

Both hazards have witnesses on this domain. A divisor of zero fails even for a small dividend. Excluding zero leaves a second failure when the dividend is −2147483648 and the divisor is −1. The condition strings label the two operand **values**. They are advisory explanations. A caller must decide whether to handle a case locally or change a contract and recheck the callers. The API changes no source, validation, binding, plan, diagnostic or execution policy.

## Try both queries

From the checkout root, run the following in a POSIX shell with .NET 10. Use a fresh directory to keep the files separate.

```sh
work=$(mktemp -d)
printf '%s\n' 'record Pair { int x; int y; } int main(Pair p) { return p.x / p.y; }' > "$work/Ratio.gv"
./give explain-safety "$work/Ratio.gv"
./give explain-safety "$work/Ratio.gv" --budget 1
./give package Experiments/TotalityCases/Division.gv > "$work/Division.json"
./give explain-safety --entry "$work/Division.json" Division.Exact
./give explain-safety --entry "$work/Division.json" Division.OrZero
```

The first report identifies two inputs worth trying. Any zero denominator fails. At the lower signed limit, dividing by −1 overflows. The second query exhausts its analysis budget and returns `unknownReason` without a partial proof. The [editor command](../Editor/README.md#explain-a-division) gives the same advice on demand. A sibling manifest, when present, must name this source and use Give v3.

The [entry package](../TotalityCases/Division.gv) shows why the caller matters. `Exact` rejects both exceptional inputs with `Contract`. `OrZero` handles those inputs before the call. Only the latter is proved for the full pair of signed integers. A contract failure in a private helper also counts. No source requirement is silently promoted to an assumption.

Both commands print `give.safety.v1` JSON. Read `kind` (`divisions` or `calls`), the ordered `inputs` and `evidence`. Check `unknownReason` first. In the division report, check `demanded` before interpreting either conditional verdict. A skipped site cannot establish the safety of a changed guard. A retained witness confirms the failure kind, owning call occurrences and introducing slot on the given arguments. Only the fault that escapes the root is authenticated. A valid query with a witness or an unknown exits successfully. Bad source, a missing export, a malformed package or an invalid budget fails the command. The analysis never changes an executable artifact.

Run `python3 -B Experiments/SafetyChecks/cli.py` after building the Library project. This independently checks containment, disjointness, full coverage and stale input handling.

## Scope of the evidence

Pass a checked single-source `GiveAnalysis` from the same snapshot as the text being displayed. The domain is one explicit closed box in incoming field order. Supply `[]` for a nullary main and use 0 and 1 for Boolean values. A source requirement is checked on this domain. It cannot silently remove callers from the box.

* **Proved** excludes one hazard at this slot **if both operands are successfully demanded**, across the supplied box. The program can still fail elsewhere. `Demanded == false` means the operation was never reached. Suppress suggestions for such a site. A pruned producer has no slot and no report entry.
* **Witness** includes concrete input values, the introducing slot, its UTF-16 span and an index into `Cover`. Each failed leaf replays its lower endpoint with `ScalarRunner.TraceChecked`. The first faulting slot and kind come from one execution with every dynamic check enabled. A failure of an earlier requirement or an operand appears in `FirstFailure` at its own slot. A division that only propagates that failure receives no witness.
* **Unknown** is a non-null `UnknownReason` on the report. No partial proofs, sites or cover are published. An empty successful report means no retained divisions in the supported plan. Neither case is evidence of whole-program success.

`Cover` partitions the supplied domain when there are sites. A leaf lists the signed intervals at each visited division and its decisions in demand order. For a visit, use `leaf.Guards.Take(visit.GuardCount)` to avoid attributing later decisions to it. These are observed path facts, not a minimal list of necessary conditions. `Select` includes choices made by consumers of a lazy producer. `Require` records the original gate and its outcome. A `Guard` records the actual truth of the predicate, including false for a negative edge. Earlier operands and ordered predecessors were also demanded. A skipped predecessor satisfies completion only. Its failed guard is recorded once and its operands remain dormant. An empty visit list with a first failure distinguishes a blocked path from an ordinary unselected branch.

Slots are local to this plan. The division span is the compiler's expression location. Operand and predicate spans identify **producers**, which can be a parameter declaration or a synthetic gate mapped to an input. Never substitute these spans into source. Missing locations or a repeated division span from multiple expansions give unknown. The API trusts the compiler's snapshot and cannot authenticate independently replaced location maps. Recompute on a source, dependency, plan or domain change.

## Method and limits

The [verified entry study](../TotalityCases/Analysis/README.md) motivates the interval splits. This query follows scalar demand from the result, including guard order, explicit predecessors, left-to-right operands, selected branches and lazy requirements. Each split replaces one inclusive interval with the pivot and its nonempty left and right sides. Only complete leaves contribute evidence. A fresh traversal preserves correlations between reads of one input. Copies retain input identity. Derived values without an origin may require repeated bisection of the widest input. Signed addition and subtraction use widened endpoints. Division first isolates zero and the minimum over −1. Within a fixed denominator sign, truncation preserves the enclosure given by the four corners. The implementation is a bounded interval argument, without a mechanized proof.

Supported plans have one pure root, at most 16 flat signed 32-bit or Boolean inputs, and scalar results. Supported operations include input projections, constants, copies, Boolean conversions, comparisons, selections, requirements, addition, subtraction and division. Preflight rejects other operations even on dormant paths. Loops, retained calls, recovery, providers, nested records, other widths and multiplication give unknown. Inlined helpers use the same scalar slots and source map as main.

The default budget is 50,000 units with a maximum of 500,000. Preflight charges slots and dependency edges. Analysis charges the per-box slot cache and input width, each demand including cache hits, and up to three copied boxes per cut. A witness reserves one pass over the plan and inputs before replay. Demand depth is capped at 128. These are analysis units, excluding prior compilation, and report formatting. They do not represent time or heap bytes. No runtime quota is installed.

The checks independently verify box containment, disjointness and exact volume, including full integer domains. They compare sampled checked failures and traced visit order, exercise local and helper locations, aliases, earlier failures and caller-selected producers, and require unknown for unsupported or ambiguous cases and incomplete searches. Sampling tests the implementation. Only a complete partition supports a proof.

## Retained calls

`GiveCallSafety.Analyze` accepts a verified `EntryPackage`, an export name, one closed input box and an optional work budget. The following query uses the [division fixture](../TotalityCases/Division.gv) from the checkout root.

```csharp
using Monad.Compiler;

const string file = "Experiments/TotalityCases/Division.gv";
var package = new GivePackage([new(File.ReadAllText(file), file)]);
SafetyRange all = new(int.MinValue, int.MaxValue);
var report = GiveCallSafety.Analyze(package.Model, "Division.Demand", [new(0, 1), all, all]);
foreach (var leaf in report.Cover)
{
    var root = report.Cases[leaf.RootCase];
    Console.WriteLine($"{leaf.Box[0]} gives {root.Result} {leaf.Witness?.Failure}");
}
```

With a false selector, the helper demands only its selector and returns 7. With a true selector, the producer can fail on zero or signed overflow. A failed actual has no successful range and supplies no guarantee. A callee requirement is checked before its payload and remains a caller obligation. For example, `Ratios.Forward` still has contract witnesses even though every reached division inside `Quotient` succeeds. `Ratios.Local` discharges the same requirement through its guards.

* A proved report covers every point of the supplied domain with successful, finite executions in the supported fragment. The domain includes calls rejected by requirements. An explicit narrow query cannot change a public contract.
* Each case lists formal demands in first-read order, local checks, calls and a successful result enclosure or a predicted fault. Formal and case indices are zero-based. Slots are one-based in the named model body. A signed guard predicate gives the expected edge polarity. Its outcome records the actual truth. Calls reference cases by index so repeated invocations can share conditional evidence. The package has no source spans.
* A witness is the lower corner of a failed partition replayed by `EntryRunner.CheckFailure` on the checked scheduler. The root’s `CallFault` must agree with the escaped failure kind, every owning call slot and method, and the introducing slot. A mismatch discards the report. An earlier failure can propagate through a caller, including from a lazy argument. Strict entry siblings all settle, with the first failure retained in dependency order. No secondary failure is reported as an independent counterexample.
* Unknown discards the cover and case table. The accepted closure is acyclic, single-root, host-free, signed int and bool with the scalar operations above and named calls. Records, linked scalar libraries, loops and recovery are outside this query. Standard runtime resources and no cancellation are assumed.

### Checked origin

Start with the partition’s root case. Its fault names the case and slot of the producer. Follow the owning calls from the root to that case. A helper that merely demands a lazy argument is absent from the ownership path. For example, in `Consumer(Wrap(x), x)`, when `Wrap` fails in its own call to `Divide`, the checked path names the outer call to `Wrap`, the call to `Divide` inside `Wrap`, then the failing arithmetic slot. It excludes `Consumer`. A failure inside an argument supplied directly by the root can have just one path element.

The explicit evidence query takes checked inputs and a work meter. It returns null on success or the escaped failure kind and immutable path. It admits only the closed pure integer and Boolean fragment, with no providers, observations, linked libraries or loops. Rejection, work limits and cancellation remain separate from value failures. Failure identity is recorded at capture and matched after settlement, so later strict siblings cannot overwrite an earlier origin. Ordinary checked and prepared calls collect no evidence. A secondary fault in a case remains an analysis prediction. Wire data never supplies authority to bypass a check.

### Checked retained source paths

Use the bound `GivePackage` for the current source snapshot. For the package in the retained example, query the witnessed paths before displaying a location.

```csharp
var source = GiveCallSafety.AnalyzeSource(package, "Division.Demand", [new(0, 1), all, all]);
for (int i = 0; i < source.Report.Cover.Length; i++)
{
    if (!source.TryGetPath(package, i, out var path)) continue;
    foreach (var site in path)
        Console.WriteLine($"{site.Source.Path} {site.Source.Text.Substring(site.Span.Start, site.Span.Length)}");
}
```

The path follows the checked owning call slots to the introducing operation. Each span counts UTF-16 units from the beginning of the original compiler file. A caller that requests a lazy argument may be absent from this path. Secondary failures, unvisited slots and successful partitions have no advice.

Discard advice when any contributing buffer changes, including while a replacement build is pending. Pass the **current build object** to `TryGetPath` at display time. A different build fails this identity check even if its executable or source text is equal. Also check that the displayed buffer still contains the indicated compiler snapshot. The compiler may reuse a prior immutable `SourceText` for the same path and contents. No file access, reparsing or path-based lookup can establish identity. A reconstructed entry package cannot be supplied to this API.

The compiler keeps only coordinates under a weak key for each eligible unsplit plan. A text edit may leave the executable byte-identical. The mapper checks the current build’s already materialized plan against the executable and uses the current coordinates. It verifies each site against a direct expression or function contract in a top-level source function. A sealed module’s diagnostic labels cannot mask an editable file. A private template can demand a caller argument with a direct source site, but its generated body has no such authority. Duplicate editable file labels (compared without case), missing paths, ambiguous operations, pinned or generated bodies, split continuations and missing direct syntax can yield unknown. Analysis, checked replay and mapping share a budget. If any witnessed path cannot be mapped, the source query returns unknown with no partial cases or locations. The independent model query remains available.

### Review successful inputs

For a bound source package, call `GiveCallSafety.AdviseSource(snapshot, "Division.Demand")`. Call `TryGetAdvice(current, out var advice)` with the current snapshot. Discard the result at the first edit. Only the exact build can supply the advice. An unknown report has a reason and carries no partial advice.

`advice.Actual` describes the entire exported input space, including rejected calls. Each suggestion indexes one partition in its cover. Follow `Path` to the checked producer and `RejectedCall` to the call that failed a callee requirement. A check on the entry itself has no such caller. The condition describes one hazard on already evaluated operands. `Context` records decisions at their calling occurrences, including lazy consumers or strict siblings. A decision may help explain demand without being necessary for success.

When the cover contains both successes and failures, the candidate references **whole rows** of successful inputs. For example, a lazy call can succeed with a zero divisor when its gate is false. Combining that zero with a gate from a different row can introduce a failure. Preserve each row as a conjunction and take the union of these conjunctions. Check callers before changing a contract. No candidate becomes a type, assumption or source edit automatically.

The [editor walkthrough](../Editor/README.md#explain-a-package-entry) uses the same evidence. Up to 16 positional `int` or `bool` inputs share a single budget for analysis, checked replay, mapping and advice. The default is 50,000 units with a maximum of 500,000. See [the controls](CallAdviceChecks.cs) for correlated inputs, rejected calls, signed endpoints, reuse and stale snapshots.

### Reuse and limits

One query fixes an immutable package and thus the full transitive definition of each named body. A successful case can be reused when every demanded formal again succeeds with exactly the same bounds. The lookup checks demands in order and stops on the first mismatch. Inductively, the same preceding bounds imply the same decisions and hence the same next read. Distinct formals receive no assumed alias relationship, even if the original caller passed the same producer twice. A successful call returns only its interval. Unread formals need no evidence. Failed calls are never memoized. No cache survives a query or crosses a dependency edit.

Constant addition and subtraction can translate an input coordinate. The shared interval rules invert the shift in widened arithmetic before splitting at the responsible input. Only the scalar query compares distinct projections by common origin and offset. Other imprecise derived ranges can require bisection and exhaust the query.

The default budget is 50,000 units and the maximum is 500,000. The query charges slots and edges in preflight, frame allocation, demands, candidate comparisons, splits and the expanded cost of all invocations for each checked replay. A compact derivation may fit when replay does not. Demand depth is limited to 128. Compilation, package verification, linking and formatting are separate. No execution limit is installed. This is a bounded interval argument and differential regression suite, without a mechanized soundness proof or any authority to eliminate checks.

## Counted loop control

`CountedLoopStudy` is a test-side proof over the compiled [Savings](../../examples/learn/Savings.gv) package and edits. It accepts an integer count, constant seed, unconditional continuation and pure straight-line integer additions, subtractions and copies. It verifies the actual step and uses no function names or specific constants to recognize the recurrence. A guard, early exit, obligation outside that fragment, unsupported transition or exhausted budget returns no proof. This control does not extend the public call query.

Each intermediate is represented in mathematical integers as a linear expression of incoming state and zero-based index. A successful update must equal the incoming state plus a constant delta. After `i` successful visits the invariant is `seed + i * delta`. Substitution gives a starting value and slope for every demanded arithmetic instruction. Its first out-of-range index follows by integer division of the distance to the appropriate signed endpoint by the magnitude of the slope, then adding one. An invalid starting value fails immediately. A valid constant lasts for the full count domain. The shortest prefix determines safety, including transient overflows in operations that later cancel. Nonpositive counts perform no visits.

Savings is safe through 429,496,729 visits with final value 2,147,483,645. The next visit overflows. The prefix follows by induction. A separate checked model projects the original step to its update, retaining its state and index parameters, and replays the first failing transition at that inferred boundary. This is a checked **step** and an analytic boundary for the original entry. No long execution of the original entry is claimed. The ordinary suite also runs 275 small original and edited counter cases against the checked entry scheduler. No quota, declared contract or package changes.

## Byte loops and callbacks

`ByteLoopStudy` exercises [FromGuid](../../examples/fastid/Generation.gv) through the package's only exported route. Its input assumptions are a byte length and the entire signed 64-bit interval. Bytes have unknown contents. A comparison against a known endpoint can split the long argument. The control tracks demands through retained calls, verifies fixed-count steps and slice bounds, uses widened math for checked operations and conservatively bounds shifts and bit operations. Unknown operations, indeterminate checks and exhausted budgets discard the result. Neither study grants a new compiler optimization.

For length 16 the public requirement succeeds throughout. The private callee checks the limit before reading the hash. The split at the lower and upper comparisons infers the successful interval 0 through 17,179,869,183. There the two loops account for 16 reads, the logical shift returns at most the same upper bound, and the divisor lies between 1 and 17,179,869,184. The remainder satisfies the next callee's requirement. A zero-filled array with limit −1 or 17,179,869,184 replays a contract failure and zero visits through the original checked entry. Replay authenticates the kind and visit count. The analysis supplies the predicted method. A length of 15 instead fails the public gate. Edits to the bound, second offset and divisor test invalidation and conservative fallback.

The callback controls inspect a shared capture demanded by two local calls and a dormant producer that would otherwise fail. A break before the faulty visit succeeds. Moving the break by one index exposes the failure with the same observed visit count. Both proof budgets leave these checked runs unchanged. The external [calendar callback](../TotalityCases/Visits.gv) remains unknown with no callback executed by analysis. Run `python3 -B Experiments/TotalityCases/check.py` separately to exercise ordered host behavior and publication in both runners.
