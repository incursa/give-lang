# Carried values and nested steps

[Seeds.gasm](examples/Seeds.gasm) is a complete two-counter model. It has no Give source prerequisite. The private step reads two values, adds them with overflow checking and carries the old second value and the sum to the next visit. Its public result selects only the first component. At input 46 this returns 1836311903. Demanding the next number, at input 47, reports `Overflow`.

From the repository root, choose a fresh output directory.

```sh
work=$(mktemp -d)
./give model blocks Experiments/ModelLanguage/examples/Seeds.gasm "$work/Seeds.gmb"
./give model blocks "$work/Seeds.gmb" "$work/Seeds.json"
./give model blocks "$work/Seeds.json" "$work/Seeds.gasm"
cmp Experiments/ModelLanguage/examples/Seeds.gasm "$work/Seeds.gasm"
./give test examples/learn/Orders.gv
```

The [independent byte producer](../ExpressionChecks/block_models.py) builds the same 155-byte compact model from a header, descriptors, instructions and references. It checks exact agreement with ordinary source, runs 48 inputs in both host modes and checks the first overflowing result. The [JavaScript reader](../ExpressionChecks/blocks.cjs) runs the scalar plan separately. [Orders](../../examples/learn/Orders.gv) uses two nested loops and a bare scope. The same step mechanism supports both examples.

## Model rules

The [source binder](../../Compiler/DataCompiler.Blocks.cs) keeps a lexical name table and a current producer for each binding. Assignment replaces the producer used by later references. A reference captured before that change still denotes the old value. A conditional joins changed live bindings with guarded selects. Local declarations leave the table at the end of their block. An ordinary block requires no runtime allocation or serialized lexical name table.

A conditional exit carries a destination through the enclosing sequence. The compiler uses zero for fallthrough, one for continue, two for break and three for return. These are ordinary private integer values. The next statements depend on the fallthrough guard. A loop consumes its own continue and break, and can send a Boolean return flag and typed payload through enclosing loops. Untaken return payloads are never user computations. The step closes with a Boolean stop and the next state. No step can jump to an arbitrary label or invoke a caller’s continuation.

Three operations extend the [loop profile](Loops.md). The private descriptor `locals.int.int` describes an ordered pair. `iteration.locals.int.int` is the private step result. Current state fields may be `bool`, `int`, `long`, `text`, `bytes` or `lines`. A state is nonempty and each field index must be within its descriptor. The ordinary operand budget applies to `block.state`. A possible function return adds a flag and the scalar leaves of its result. A record or a borrowed view cannot cross a step port. Read an owned field or retain a view before capturing it.

| Listing | Compact opcode | Verification and demand |
| --- | --- | --- |
| `block.state(%4, %7)` | 83 | The field types must exactly match the descriptor in order. Capture producers in this invocation. Construction does not demand their values. |
| `block.field 0(%5)` | 84 | Read one component at a canonical zero-based index of the declared type. Encode the unsigned index after the result type, before the ordinary input references. A second demand observes the same value or failure. |
| `block.result(%6, %8)` | 85 | The terminal slot of a private step. It has no guard, takes a Boolean and an owned scalar or private state, and matches the seed. Explicit predecessors must complete. |

Other operations and the [compact framing](Format.md) keep their original meanings. A single carried scalar can use the original strict step. Demand for that loop includes its initial value. A private product has independent fields. An undemanded field can hold an arithmetic fault without exposing it. A step with no carried value uses a private neutral integer. A required ordered call or serial completion can make a loop live even when no output is read. Only one ungrouped ordered resource may cross a loop. Host permissions and private signatures are verified even on unselected paths.

The verifier checks every named target, signature, field, guard, completion and effect claim before admission. It rejects cycles and iteration hidden behind a call chain or linked scalar route in an older `iteration.result` step. A `block.result` step may call another verified loop. The worker shares the request's cancellation token and optional iteration allowance across steps, linked routes and ordinary calls. It charges a visit before reading the item. Breaking on the first item leaves the suffix alone. On failure, quota exhaustion or cancellation, active cursors close from inside out. Earlier acknowledged writes remain visible.

## Compatibility and boundaries

| Artifact | First version with this representation |
| --- | --- |
| Checked scalar | `give.scalar.v12` |
| Composition containing that scalar | `give.composition.v6` |
| Retained package with block operations or such a composition | `give.entries.v8` |
| Readable and compact model | `give.model.0 checked.blocks.1` and `47 4d 4c 00 08` |
| Source requiring the new bindings, control flow or step rules | `give.bundle.v7` |

Braces and guarded assignments that need only existing operations keep the older execution envelope. A source bundle also has to check unused declarations, so its version can change independently. Original replay modes are for older sources. Old profile tags cannot be used to disguise these new operations. Rebuild and compare before repinning.

The [scalar validation](../Computation/ScalarPlan.cs) limit remains 63 named private steps including at most 16 legacy fold functions. An individual step fits in 256 slots. [Retained packages](../Computation/EntryPackage.cs) keep their separate limits. No limit here sets a maximum count of 65,536 for `for` or `foreach`. That ceiling belongs to the historical fold operations. Lazy state can retain earlier visits until demand resolves. Use the host's iteration allowance and cancellation for untrusted input. Runtime frames and cached values belong to one invocation. This profile supplies no allocation quota, arbitrary recursion, mutable captured storage or exception handlers. The [numeric targets](../NumericHost/README.md#carry-several-numbers-through-a-loop) accept private products of numeric fields under separate code-generation limits.

## When a previous visit can be released

[BlockUse](../Computation/BlockUse.cs) starts at one loop call. A selected
field can depend on a different field in a previous visit. Follow those
dependencies until the set stops changing. Keep stop decisions and mandatory
predecessors, including ordered calls. A later consumer of the complete
tuple can need every field. Two calls to the same step can have different
sets of live fields.

Each visit owns its state argument. Once all reachable reads of that argument
settle, the managed runners can drop the reference to the preceding visit.
A skipped or failed read already has an answer. The runner never asks an
unused field to finish just so it can release memory.

One delayed case has a compact representation. If a field starts at a literal
`int` and every update adds or subtracts the same integer literal, the runner
can recover an earlier value from the visit ordinal. For example, after four
successful visits adding three to an initial seven, the previous value on
visit five is 19. The ordinal counts completed visits independently of the
user's cursor. The runner checks how many consecutive values fit before
using this rule. A potentially failing update retains its ordinary producer.
A conditional replacement or a dependency on another pending field can
still need the earlier frame. Slot recordings and metered execution retain
the original arithmetic.

## Keep a running total until someone asks for it

The [page reader](../TypesBcl/Binary/Pages.gv) has to read each record's
width to move the cursor. It can finish a page or report a malformed
record before anyone asks for the total. When there is one outstanding
integer update and every branch forwards the previous total or uses it
as the first operand, the [managed evaluator](../MapExecution/ScalarRunner.Delayed.cs)
can keep the settled inputs and the update expression. Stable bytes can
stay in one snapshot. A changing integer needs one word per visit once it
starts to change. No borrowed view survives in that history.

When the total is requested, follow its decisions from the last visit
backwards. Evaluate the selected arithmetic from the first visit forward.
If a late decision fails, no earlier addition is needed. If a previous
addition overflows, a later division in the right operand cannot displace
it. Reuse any value needed on both passes. A change to the set of available
inputs ends this optimization. The preceding prefix remains usable and the
runner takes the ordinary path from there.

[Variable update tests](../ScalarActivationChecks/VariableUpdates.cs)
include both competing faults, recovery, a skipped loop, a variable
increment, an overwrite, an invalid last record and a visit limit. The
page check samples live memory before reading the total on the 8,192nd
visit. The check covers six scalar and retained paths. The integer-only
cases also run through the in-memory column compiler.

## Retain the fields of a suspended invocation

Record producers with more than 16 slot positions in the
[prepared runner](../MapExecution/EntryRunner.Storage.cs) allocate slots in
pages of eight as inputs are demanded. One invocation owns
each page. Once its sole root returns a record, walk back from the field
producers through the remaining inputs, guards and ordering edges. A
settled scalar needs only its value or failure. A nested record can still
use its producer's arguments. Keep those reachable until demand settles.

A suspended reference identifies an invocation and an activity number.
This lets the runner pack the surviving cells after a visit. Returning an
argument directly does not give the callee ownership of the caller's
storage. The [boundary tests](../ExpressionChecks/SuspendedProjectionChecks.cs)
exercise both sides of a page boundary, including a plan with all 256
activities, a pass-through record, delayed failure and an exact call quota.

A visit can return long before its last input field is read. When the
[verified loop](../Computation/BlockUse.cs) accesses the old tuple only
through projections, the synchronous prepared runner can release the
visit's private input after every projection settles. Each projection has
its own stored result or failure. A deferred sibling can keep its own
producer alive. If the old tuple can escape, the visit keeps it.

The [checked runner](../MapExecution/EntryRunner.cs) creates a cell on
first use and gives each kind of operation its own continuation. A field
read doesn't need a loop cursor. The call budget and work meter still
apply independently of how many cells the runner allocates.

[Loop lifetime checks](../ScalarActivationChecks/BlockLifetimeChecks.cs)
compare checked, prepared, asynchronous and generated execution. They also
sample reachable managed memory during the last visit of three 8,192-visit
loops. The sample measures retained memory. Total allocation can still grow
with the number of visits.

See [the block controls](../ExpressionChecks/BlockChecks.cs), [linked replay](Checks/LoopChecks.cs), [scope checklist](../LanguageBreadth/Blocks.md) and [source syntax](../DeveloperPreview/Language.md#blocks-and-assignment).
