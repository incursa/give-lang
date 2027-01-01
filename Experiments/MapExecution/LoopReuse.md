# Lazy reuse inside one scalar loop

This is a first implementation of the
[within-invocation rule](../../LANGUAGE_DESIGN.md#demand-specialization-and-parallel-execution).
Run the [fare exercise](../../examples/fares/Loop.md) to see execution counts.
The evaluator works on an already verified scalar plan. Changing how it
executes the plan requires no new syntax, host hint or saved format.

## What the evaluator can prove

[Iteration](../Computation/Iteration.cs) fixes the private step signature.
Slot 1 receives the current state. Slot 2 receives the current item or index.
Subsequent arguments refer to the same enclosing producers throughout one
cursor. Their first demand can still fail or occur late.

[The classification](ScalarRunner.Loops.cs) walks the step in dependency order.
It marks constants and captured arguments of type `int`, `long` or `bool` as
stable. It propagates this fact through copies and a closed list of strict
numeric and Boolean primitives when **all** value inputs are stable.
Inductively, every success of such a slot in this cursor must return the
same scalar. Changes to the state or item prevent that conclusion. A second
occurrence of the same expression gets a separate cell. Equality of past
answers gives no evidence.

In the saved [day](../../examples/fares/Day.gv) plan the two captures pass
through copies to division #19. Multiplication #20 also needs the current
quantity. Addition #21 needs the previous total. Only the division qualifies.
The same rule works through a chain of operations and across an expanded
library call. A counted panel loop reuses a `long` product instead.

## What remains mandatory

Stable **values** do not imply stable **completion**. Both
[scalar frames](ScalarRunner.cs) and [block frames](ScalarRunner.Blocks.cs)
test guards, honor ordered predecessors and settle strict operands on each
demand before consulting a cell. This saves only the primitive itself.
Failed attempts never fill the cell. A later failure in a consumer leaves
a successful operand available. Cursor checks, visit quotas and ordinary
trace settlements still occur.

* A selector, precondition or recovery can have varying demand. The analysis
  stops at those results. For example, `Recover(Require(quantity < 3, day.cost), 6)`
  returns 30, 6, 30 for quantities 2, 3, 2 at cost 30. Sharing its quotient
  would change the total from 22 to 30 with three rides.
* In the explicit `serial beforeCharge` test, `1 / (quantity - 4)` must
  complete before charging. Quantities 2 and 3 establish a success and a
  hit. Quantity 4 still fails before a second hit. If the tariff itself
  would overflow, the first required failure wins.
* A cursor owns its values even when a lazy block projection demands a
  previously deferred visit. Only the classification is shared by plan identity,
  using a weak key. Each active top-level occurrence needs at most one
  scalar per qualifying slot, independent of visit count. The value array
  is allocated on first success. No retained cell holds a borrow, record,
  buffer, exception or host observation.

[The differential checks](../ScalarActivationChecks/LoopChecks.cs) disable
cell writes for the baseline. They compare outcomes, complete logical event
sequences and per-slot counts in checked and proof-guided modes. Every
baseline attempt must correspond to an execution or hit. Additional checks
reopen the saved plan, reuse one step definition at two sites with different
captures, reject invalid input and start a fresh request after cancellation
and quota failure.

## When two loops can overlap

[Shifts.gv](../../examples/fares/Shifts.gv) has two loop occurrences as
the direct operands of checked addition. The [experimental entry](ScalarRunner.Pair.cs)
accepts one verified scalar program, one input and a ceiling of one to three
workers including the caller. A pair uses at most two workers. A third can
start a [mandatory independent report](#starting-a-mandatory-sibling-early).
It uses the same step evaluator and lazy cells as the day example.
Only the [focused checks](../ScalarActivationChecks/ShiftChecks.cs) opt in.

**Independence.** Require a checked integer addition or subtraction of two
distinct byte loops. Their sources must be direct byte fields of a
validated flat record containing only integers and owned byte sequences.
A seed or capture can depend on integer literals, direct fields, copies
and checked integer addition, subtraction, multiplication and division.
Reject every path from either subtotal into another loop or an intermediate
calculation, even through a local. A step can keep the subtotal, add or
subtract an independent integer term, and stop or continue. Conditions
inside the step can depend on the item, independent captures and
direct comparisons with the current subtotal or a bounded difference
from it. Parent
guards, nested loops, ordered predecessors, contracts, handlers and
effects fall outside this profile. Both evaluators read the same owned input snapshot.
Each has its own initially empty parent frame, cursor and memo table.
Only selected primitive successes can cross between the two frames.

**Demand.** Disjoint dependencies alone are insufficient. In a strict
left-to-right expression an earlier fault can leave the second operand
undemanded. Prove the first loop total for this snapshot before admitting
the second. The analysis uses the byte count and a maximum item of 255.
It never scans elements to prove a bound. For each parent calculation
and each strict term in the first loop it bounds
absolute magnitudes by adding the bounds for addition or subtraction,
multiplying for multiplication, and keeping the numerator bound for
division by a known nonzero literal or input field. A copy preserves both the
bound and known nonzero status. Reject any bound above 2,147,483,647,
which also excludes the signed minimum divided by −1. Bound all possible
updates with the following inequality.

```text
maximum absolute seed + count × maximum absolute increment ≤ 2,147,483,647
```

This bounds every prefix. At cost 30 and two items the bound is 15,300,
even without computing 30/3. For a large cost and two zero bytes the
analysis can decline a safe pair. Keeping that case sequential avoids
requiring a speculative pass over the data. The reverse-join test also
checks that operand order comes from the saved expression.

**Execution.** [Bounded map](../Runtime/CollectionExecution.cs) admits
at most one helper alongside the caller, subject to the ambient spare
budget. The second loop can still fault. Hold its original exception until
the first loop has run and both have drained, even if the second finishes
first. Preserve operand order and run the original checked join only on
success. Each visit checks cancellation. An ordered host observer or a
shared iteration quota always uses the original sequential traversal.
The worker ceiling is local to one invocation. Concurrent external callers
still need [shared admission](../WorkerChecks/README.md#share-a-limit-across-producers).

**Evidence.** The [two-command exercise](../../examples/fares/Loop.md#compare-three-kinds-of-progress)
checks second-visit overlap on distinct threads, right-first close, a late
right fault, overflow at the join, cancellation and a fresh run after drain.
It also changes the calculation and uses subtraction to catch reversed
operands. Without the rendezvous, 108 cases check six costs around the
conservative admission boundary, three divisors, three programs and both
worker limits. This checks correctness and eligibility independently of
whether the pool actually supplied a helper.

### Conditional updates and early exit

[ConditionalShifts.gv](../../examples/fares/ConditionalShifts.gv) and
[ConditionalFares.gv](../../examples/fares/ConditionalFares.gv) lower to
ordinary guarded steps. The verifier checks guard scope and the selected
inputs of each `Select`. The step returns a stop bit and a next state.
The [pair evaluator](ScalarRunner.Pair.cs) classifies a step by its
dependencies, independently of the source spelling or comparison constants.

* Mark the incoming state. Mark an addition or subtraction of the incoming
  state and an independent term. A selection between two marked slots is
  also marked. The next state must be marked. Reject mixed selections,
  further arithmetic on a marked update, or use of a marked slot directly
  as a guard, selector or term. A direct comparison can read the original
  incoming state or a separately bounded difference as described below.
* In the left proof, the bound at a marked slot measures the absolute
  **change** from the incoming state. Keeping the state contributes zero.
  At an integer selection take the larger of the two bounds. A nonzero
  fact must hold in both arms. Integer comparison flags have magnitude
  at most one. Check all possible terms, including arithmetic used to
  decide whether to stop. Use the full input length even when a break
  could occur on the first visit. No admission pass reads the items.
* The original evaluator still chooses each arm, returns the real stop
  bit and closes each cursor independently. Only stable arithmetic values
  are shared. Each visit must reach the operation through its own guards
  and complete its operands before lookup. A guarded copy can pass a
  value identity through to a division. A selection between varying
  producers cannot. No cache hit bypasses a guard.

[Conditional checks](../ScalarActivationChecks/ConditionalChecks.cs)
compare the named and library forms from source and verified pins. They
check division demand and multiplication count before each visit and at
close for both mixed shifts. The test cancels after the initial continue
and separately after both first charges. It checks a dormant tariff,
one-sided demand, changed thresholds, a choice between adding and
subtracting, and a right-hand fault on either side of a break. A separate
matrix uses five lists per shift, seven tariffs, two worker limits and
both spellings. All 700 runs compare the checked evaluator and an
independent sequential calculation. The tests also check which runs
qualify for overlap, independently of worker availability.

### Local subtotal comparisons

[LimitedShifts.gv](../../examples/fares/LimitedShifts.gv) and
[LimitedFares.gv](../../examples/fares/LimitedFares.gv) test an input
limit against the incoming subtotal. The state belongs to one cursor.
Its comparison must be evaluated again at each demand. The rate can
still be stable across visits and both loops.

The verified step signature identifies the incoming state. The pair
analysis permits that value on either side of a direct integer comparison.
Comparison itself is total. Its Boolean result or integer flag can
control a choice, including the stop decision. The bound for an integer
flag is one, irrespective of the subtotal. The bound of zero assigned to
the incoming state measures its **change** only. It cannot tell us the
value of the subtotal or which branch will run.

Admission still uses the full length and the largest possible update
on either branch. It never scans ahead, uses the spending limit to
tighten the bound or assumes a break occurs. A crossing charge can
overflow. Comparing `early + 1` would add an extra potential failure
outside the proof of the selected update. That case stays sequential,
as does an evening threshold taken from the completed morning subtotal.
If morning may fail, its failure still prevents evening from starting.

[The controls](../ScalarActivationChecks/LimitChecks.cs) check the
comparison and charge counts at each visit boundary, including the final
limit check before any marker test. They cover an exact hit, overshoot,
an initial stop without division, a marker, a negative rate, strict and
inclusive comparisons, cancellation before and after first demand, ordered
observation, and a quota that runs out on the stopping visit. Six pairs
of lists × six limits × six tariffs × two worker ceilings × two program
forms give 864 comparisons without test gates. The independent reference
checks outcomes and the visits up to a break or fault. The checked runner
also supplies an outcome for every input. See the [walkthrough](../../examples/fares/Loop.md#stop-at-a-running-subtotal).

### Checked differences in a comparison

[BudgetShifts.gv](../../examples/fares/BudgetShifts.gv) and
[BudgetFares.gv](../../examples/fares/BudgetFares.gv) need a third kind of
integer value. In addition to ordinary terms and subtotal updates, the
[pair evaluator](ScalarRunner.Pair.cs) recognizes a checked subtraction
of the incoming state from an ordinary term. Only a direct comparison
can consume this difference. It cannot feed an update, selection or
further arithmetic. A subtraction of a derived subtotal is also outside
this proof. The rule depends on the verified step signature and operand
order. It has no knowledge of fares, thresholds or byte markers.

The zero change assigned to the incoming state in the update proof
cannot stand for its actual value in a subtraction. For a nonempty
first loop let N be the full length, S the absolute seed bound, D the
largest absolute change on any branch, and M the largest absolute
bound of any left operand in these differences. Before any visit the
incoming state has magnitude at most P.

```text
P = S + (N - 1) × D
P + D ≤ 2,147,483,647
P + M ≤ 2,147,483,647
```

The first inequality protects every update. The second protects each
subtraction even for a negative subtotal. For example, with a limit of
2,147,483,647 and a first charge of −1, pricing another trip can require
2,147,483,647 − (−1). A left failure here must keep the right loop
dormant. If either proof fails, run the original sequential evaluator.
A right failure after successful admission follows the existing ordered
join and drain rules. The analysis uses no item values or assumed early
exit. It can decline a safe pair.

The saved charge slot feeds both the price comparison and the guarded
addition. The ordinary frame memo supplies its value again on acceptance.
Rejection omits the addition. The difference depends on current state
and stays local to the visit. The shared rate remains lazy, including
when neither loop ever prices a trip.

[Budget checks](../ScalarActivationChecks/BudgetChecks.cs) compare the
named and library versions from source and a verified pin, with both
arrival orders. They count pricing, subtraction, comparisons and accepted
additions through the stopping visit. They also cover a cheaper unvisited
trip, exact fit, an avoided overflowing sum, demanded overflow, a negative
rate, observation order, a visit quota, cancellation and independent
completion. Seven pairs of lists × eight allowances × seven tariffs × two
worker ceilings × two versions give 1,568 ungated comparisons against
ordinary checked execution and a separate sequential oracle. See the
[worked example](../../examples/fares/Loop.md#enforce-a-hard-budget-per-shift).

## Sharing a result across two loops

Run `dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts`
from the checkout. [The comparison](../ScalarActivationChecks/ShiftChecks.cs)
uses the unchanged [caller](../../examples/fares/Shifts.gv) and
[tariff](../../examples/fares/Tariff.gv) from source and a verified module.
The default evaluator remains the separate-cursor control.

**Match within one invocation.** [The matcher](ScalarRunner.Sharing.cs)
walks the two step graphs in dependency order, in one verified program.
The state, item and any unknown dependency have no reusable identity.
For step matching, a capture must resolve directly to a typed literal or a
field of the single owned input record. Forwarding copies in the caller or
step can preserve identity. For a stable checked `int` addition, subtraction, multiplication
or division, the key includes the operation, type and both operand identities
in order. It uses exact key equality and compact child numbers. No input
values participate. The temporary table and the number of potential
shared cells are bounded by the plan sizes.

For example, the two local #9 divisions in Shifts both reduce to the
same expression over fields 0 and 1. The same local slot numbers with
fields 0 and 2 do not match. Conversely, a #9 division can match #11.
Multiple identical occurrences are paired one to one across the two
steps, leaving separate sites within each. There is no reassociation,
commutative rewrite, general call merging or sharing of observations.

**First successful demand.** Each matched pair has its own lock and
initially empty cell. After each site's own strict operands settle,
a cursor first tries its local cell. On a miss either cursor can compute
the primitive under the shared lock. No operand demand, callbacks,
scheduling or cursor traversal occur under that lock. A contender can
wait only for the current primitive. There is no designated producer
whose absence could stall an inline run. Only a successful value fills
the shared cell. Each cursor then keeps its own local reference. The
coordinator joins both evaluations before returning and retains no values
between invocations.

**Count each demand once.** Execution and hit counters belong to the
individual cursors. Pair hits are a subset of all hits. After drain the
test checks each visited slot against ordinary execution. The old attempts
equal the new attempts plus pair hits, and the old local hits equal the
new total hits minus pair hits. The two arrival orders both give one
division, one pair hit and two local hits. Cancellation at the first
visit leaves both loops with zero attempts. Another test holds the first
loop back while the second faults before reaching its matched division.
The second loop closes with zero attempts or hits at that site. A fresh
run computes the new rate.

### One balance carried between loops

[SharedShifts.gv](../../examples/fares/SharedShifts.gv) and
[SharedFares.gv](../../examples/fares/SharedFares.gv) pass the first
byte loop's result directly as the second loop's initial state. The
verified plans have edges #9 → #19 and #8 → #20 respectively. These
numbers are evidence for the examples only. The evaluator checks the
seed operand of the consuming byte loop against the producing loop's result
slot. A guarded loop that resets its state to zero fails this test.

**Scheduling and value reuse have separate proofs.** This direct
dependency normally keeps both spends on one worker. Unless the
[additional proof](#when-a-carried-balance-can-be-removed) succeeds,
the evaluator retains the original demand, parent frame and cursor order.
The caller's test for exhaustion controls whether the second cursor
opens. Even a rejected first proposal must finish pricing before its
effect on the balance is known. There is no scan for a cheaper suffix,
range estimate or assumption about the sign of the rate.

For this extra reuse path the input must be a flat owned record of
integers and bytes. Require two directly chained byte reductions,
pure parent operations and no ordered predecessors, blocks or folds.
The same private step checks as for independent reductions still apply.
Host observations or quotas take the ordinary path. The internal test
probe records cursor events on the executing lane.

The named division already has one parent memo cell. For library
expressions, one session can consult both sites' matches by caller slot.
An integer copy of a known field or literal can preserve its identity
through a guard. The guard must still select the use and its operands
must succeed. For example, the second library step reads cost and rides
through guarded copies of the same fields used in morning. Its first
price can use the successful rate saved by morning. Varying state,
items and independent fields cannot match that way. A dormant morning
leaves the cell empty for evening. No value outlives the invocation.

[SharedChecks.cs](../ScalarActivationChecks/SharedChecks.cs) compares a
checked running-balance calculation with both checked paths. For each
saved example, nine list pairs × nine limits × ten tariffs × two
worker ceilings give 1,620 comparisons on a reopened plan. Of these,
164 qualify for separate evaluation. The checks
compare attempts and hits by site, cursor order, visited prefix, pricing,
subtraction and addition counts. Separate controls distinguish priority,
exhaustion, competing failures, cancellation, quota and explicit serial
initialization. At a rate of −1, a morning balance of −1 can make
`int.MaxValue - spent` overflow in evening. The original checked
subtraction remains observable.

### When a carried balance can be removed

[ScalarRunner.Rebase.cs](ScalarRunner.Rebase.cs) adds a second admission
proof to the checked pair experiment. The caller supplies a worker
ceiling. All facts come from the verified graph and the validated input
snapshot. A successful proof sets `PairEvidence.DeltaBound`. The state
edge remains visible whether the execution uses it or removes it.

**Root.** Require the direct handoff described above, two available
work items with nonempty owned byte inputs, an unconditional first
loop with integer seed zero and the lowered exhaustion test. That test
compares the first result against a direct integer input field. Its flag
selects a nonzero return code on exhaustion and zero otherwise. The
consumer must be guarded by the latter case and be the first demand
on that arm. Only the zero arm will be reachable. The proof follows
field identities through copies, including copies under this guard.
Unresolved selections, prior loop results and unknown computations cannot supply
an arithmetic bound for a capture. Compute bounds on permitted parent
expressions from leaves, preserving the nonzero requirement for division.

**Steps.** The reduction check already separates ordinary terms from
subtotal updates and checked differences. A state selection can keep
the incoming state or select a single update. The additional proof
permits the following uses of the incoming state.

- Add an independent integer term. Include its absolute bound in the
  maximum change for that step, even in a guarded arm.
- Test `state >= limit` against the same field.
- Subtract state from that field and use the difference only as the
  right operand of `term > difference`. Include every such term in the
  maximum too, even if it differs from the update.

**Fractional bounds.** Each step and parent slot holds an upper bound
`N/D` on magnitude, or an unknown result. Only actual integer fields,
literals and their forwarding copies or proven selections establish an
exact absolute value for a divisor. If `y` has known nonzero magnitude, the magnitude of
the checked, truncating quotient `x / y` is bounded by
`Nₓ / (Dₓ × abs(y))`. The proof never computes that quotient. A byte
has maximum 255 but could be zero. A computed bound on a divisor also
cannot establish its actual magnitude. Either case declines this proof.

Use cross-products to choose the maximum at a selection. Neither the
maximum nor a computed term becomes an exact divisor. Multiplication
combines both numerators and both denominators. Addition and subtraction
use the sum of absolute bounds with a common denominator. For example,
`cost / rides + quantity` at 30/3 has per-item bound
`(30 + 255 × 3) / 3`. Only the rate benefits from the divisor.

Check every potentially demanded arithmetic operation before using
its result, including terms inside conditions. An input can have
magnitude 2³¹, but a computed term must satisfy `N <= D × int.MaxValue`.
This rules out `int.MinValue / -1` and prevents a later division from
concealing an earlier overflowing product. The symmetric bound can also
decline a safe result at the negative endpoint. A scale above 2³¹
falls back to ordinary ordered evaluation.

**All prefixes.** Let `B = length₁ × maximum₁ + length₂ × maximum₂`.
For a positive limit, keep B as a numerator and positive denominator,
combining the two shifts on a common scale. Compare by multiplication.

```text
numerator <= denominator × min(limit - 1, int.MaxValue - limit)
```

For the original 12 items at 30/3 this compares 91,800 with three
times the available room. The first qualifying allowance is 30,601.
The integer margin also covers fractional bounds. With two items at
31/7 the bound is 15,810/7, so 2,259 stays ordered and 2,260 qualifies.
The check can be conservative even though actual prices truncate.

Each stored slot numerator is at most 2⁶². Products of two numerators
fit Int128. Each final weighted numerator times the opposite scale is
below 2¹²⁴, even using Int32 lengths. Their sum and the scaled capacity
fit Int128. The product of two scales fits Int64. Using equal scales
for the comparison never merges distinct computations. Two different
divisor fields still produce independent rate calculations even when
their values are equal.

The lower margin keeps every incoming subtotal below the limit. A
prefix plus any candidate term for the current visit is also bounded
by B, so every affordability test is false. The upper margin
protects the original checked subtraction even at the most negative
subtotal. By induction the same tests stay false when the second loop
starts at zero. All other selectors, guards and stop bits see unchanged
inputs. Each selected update translates by the same offset. These
facts prove both loops are demanded, arithmetic is safe throughout,
and the sum of changes equals the original consumer subtotal.

**Execution.** Bind the cut edge to zero in the second private frame
only. The ordinary evaluator still runs its guard and demands operands
and captures lazily. Both branches use the existing bounded map,
invocation-local successful cells and drain path. Combine the deltas
with checked addition after successful completion. No changes to the
saved graph, automatic worker creation policy, regular runner or trace
are required. A single worker, ordered observer or quota retains the
carried traversal.

[RoomyChecks.cs](../ScalarActivationChecks/RoomyChecks.cs) holds actual
visits on two threads with either worker reaching division first.
The [walkthrough](../../examples/fares/Loop.md#can-a-large-shared-budget-let-both-shifts-run-together)
shows the results. Additional checks cover both exact admission
boundaries with either sign, a bound larger than UInt32, skipped and
late division, cancellation and a fresh call, competing state tests,
hidden arithmetic faults, a changed final expression and a different
term based on addition. An admission count alone cannot establish
physical overlap or a speed improvement.

### Quantity bounds at guarded uses

[FilteredShifts.gv](../../examples/fares/FilteredShifts.gv) and
[FilteredFares.gv](../../examples/fares/FilteredFares.gv) add an ordinary
`continue` before pricing. The proof reads the verified step graph. The
second parameter of a byte step denotes the current item. Its range at
entry remains 0 through 255.

For each operation that consumes the item directly, `ItemFacts.Upper` checks
its own signed guards. [Plan validation](../Computation/Plan.cs) requires
the guard's prerequisites to occur in the enclosing guard prefix.
A positive guard requires a nonzero value and a negative guard requires
zero. A conditional control code can pass that requirement back to its
selector when its arms are integer constants and exactly one is zero.
The proof follows the flag and optional Boolean negation to a direct
comparison of the item and an exact integer. Either operand order is
possible. For example, the false arm of `quantity > 5` and the false arm
of `quantity >= 6` both imply an upper bound of five.

Use the tightest proven upper bound at that operation. A lower bound,
an unrelated field, or an unrecognized selector supplies no refinement.
The bound remains inexact and cannot justify a divisor. The ordinary
fractional calculation then bounds this operation's result. Every
earlier use, other branch and second loop gets its own check. The proof
still covers every possible visit and every checked intermediate. It
does not predict how many items pass the filter.

[FilteredChecks.cs](../ScalarActivationChecks/FilteredChecks.cs) compares
the two arrival orders, cancellation, marker handling and different
cutoffs in the two loops. At a rate of 10,000,000 a quantity of 254
would overflow during multiplication. The filter keeps it from reaching
pricing. If an earlier condition demands the charge, or the high arm of
the comparison multiplies that item, the evaluator stays ordered and
reports the morning overflow without starting evening.

For each literal cutoff example the [shared day checks](../ScalarActivationChecks/SharedChecks.cs)
compare 12 list pairs × 9 budgets × 10 tariffs × 2 worker ceilings with a
checked reference. Of 2,160 comparisons, 323 qualify for separate
evaluation. Only the controlled two-thread checks assert actual overlap.
See the [checkout walkthrough](../../examples/fares/Loop.md#filter-quantities-before-pricing).

### Runtime cutoffs

The [runtime exercise](../../examples/fares/Loop.md#change-the-cutoff-without-recompiling)
uses the same proof for literals and captured inputs. Each invocation
validates the record before admission. Alongside the magnitude fraction,
`Ratio.ExactValue` retains the signed integer from a literal or a direct
projection of that snapshot. Parent copies, the actual argument edge into
each step, local copies and known parent choices forward that value.
This covers the guarded copy on the path into the second loop.
No source names are needed.

Only these forwarding paths carry exactness. A byte range, a flag, an
arithmetic result or the maximum across two arms has no exact value in
this analysis. A computed byte filter threshold with a known magnitude
stays unrefined. The analysis never evaluates it to learn the cutoff. It can
still use the full byte range if that suffices. In particular, an earlier
calculation feeding the filter must already be safe for its own guards.

For a consumer requiring `item <= k`, intersect its upper bound with the
signed cutoff when nonnegative. For `item < k`, use `k - 1` only for
positive k. The conservative choice on an impossible comparison keeps
the original range, avoiding both an absolute-value interpretation of
negative cutoffs and a subtraction from `int.MinValue`. The consumer's
bound remains inexact. Neither the cutoff nor the admission decision
survives the call. No iteration or rate calculation is needed to choose.

[RuntimeChecks.cs](../ScalarActivationChecks/RuntimeChecks.cs) changes
the cap on a single reopened plan, including reuse of the same input
dictionary between calls. It checks both first demand orders, cancellation,
missing and mistyped fields, reversed and unrelated comparisons, earlier
overflow and dormant versus demanded division by zero in a computed cap.
For each fare plan, the shared reference checks 10 list pairs × 9 caps ×
3 budgets × 7 tariffs × 2 worker ceilings. Of 3,780 comparisons, 400
qualify for separate evaluation. Execution counts are checked after drain.

[WarehouseChecks.cs](../ScalarActivationChecks/WarehouseChecks.cs) uses
a separate remaining-time reference and independently capped queues.
For nonnegative times the bound for each queue is
`length × (setup + perUnit × min(cap, 255))` for nonnegative caps.
Each queue supplies its own captured field. The fixed setup cost stays
outside the multiplication. The [eight-hour example](../../examples/warehouse/Queues.gv)
tests both arrival orders and the 480-minute case where independent
spending would be wrong. The 1,120 additional comparisons vary both caps,
available time, setup and unit price. This is still the same restricted
two-loop state translation. There is no inference for arbitrary loop
dependencies, derived cutoffs or provider effects.

### Combining constraints

[Constrained.gv](../../examples/warehouse/Constrained.gv) puts two
comparisons in the same short-circuit expression. The [checked pair
experiment](ScalarRunner.Rebase.cs) follows the verified control graph.
It has no warehouse, cap-name or source-operator rule.

For each step slot, `ItemFacts` stores two upper bounds on the current
byte. One applies if the slot returns true or nonzero, the other if it
returns false or zero. Both start at 255. An integer literal can rule
out one outcome entirely, represented internally by -1. A direct
comparison with an exact integer narrows the relevant outcome as above.
Copies and truth conversions preserve these facts. Negation swaps them.

For a selection, consider a particular output truth. On the true arm
intersect the condition's true bound and the arm's bound for that
output, taking the minimum. On the false arm do the same with the
condition's false bound. Either path could supply the output, so take
the maximum across paths. The same calculation works for nested
selections in one forward pass with two integers per slot.

One correlation matters. Give lowers `A || B` to a choice between A
and B controlled by the flag of A. The true arm returns A itself, so
it cannot supply false. The proof recognizes the tested slot by
identity. An equal bound on another slot is insufficient. For
`A && B` the false arm similarly cannot supply true. This gives two different skip rules.

- After `if (A || B) { continue; }`, pricing requires both comparisons
  to be false. For two upper cutoff tests, take the tighter limit.
- After `if (A && B) { continue; }`, pricing requires at least one false
  result. The proof must cover the wider alternative.

Each operation uses only facts from its own guard prefix. The right
operand of a short-circuit test has its own prerequisites. A later
skip cannot protect earlier arithmetic. The proof never invokes either
arm, skips its normal arithmetic safety checks, or uses an impossible
outcome to remove evaluation. Unknown tests supply the full byte range.

When both step bounds are available, the internal `PairEvidence.Candidate`
records both per-item magnitudes and the length-weighted total, even
when the budget test fails. `DeltaBound` remains specific to admission.
The [walkthrough](../../examples/fares/Loop.md#which-limit-applies-to-each-queue)
distinguishes proof, admission and observed overlap.

[ConstraintChecks.cs](../ScalarActivationChecks/ConstraintChecks.cs)
checks 9 safety inputs × 5 equipment pairs × 9 budgets × 2 worker
ceilings against an independent sequential calculation. Further cases
cover nested alternatives, reordered and inverted tests, signed extremes,
earlier overflow, an unused versus demanded division, cancellation and
ordered observation. [RuntimeChecks.cs](../ScalarActivationChecks/RuntimeChecks.cs)
combines inclusive and exclusive fare cutoffs with both a named rate
and a library call. Four price requests share one division. If every
trip is skipped, even a zero divisor stays dormant.

### Named selections and intervening loops

The [warehouse exercise](../../examples/fares/Loop.md#name-the-limits-and-call-a-helper)
compares a named conditional to a call of a pure library helper.
The linked plans differ. The named expression copies each candidate
field under its own guard. The inlined helper selects the fields
directly. Both plans use the result of the choice as a loop capture.

**Choosing a bound.** The forward pass in
[ScalarRunner.Rebase.cs](ScalarRunner.Rebase.cs) keeps a nullable truth
fact per parent slot as well as the magnitude and exact integer facts.
It can compare two exact signed integers, follow a copy, convert between
a flag and truth or invert a known Boolean. A known selector forwards
only its chosen arm's facts. An inactive or unknown guard supplies no
facts. The second loop's non-exhaustion path is a conditional assumption
that must be discharged by the applicable prefix proof. Neither a previous
loop result nor a magnitude estimate is an exact input to a comparison.

This analysis spends comparison work on metadata, even if a queue later
skips every price. It does not call Give code, populate result cells,
scan the bytes or evaluate a potentially faulting arithmetic expression.
The program itself still computes a captured selection on first demand.
For a negative selected limit the item proof conservatively keeps the
byte range. This may differ from the estimate for separate guards that
also supply another, nonnegative upper bound. Observable answers and
faults must agree, even if admission differs.

**Finding the first demand.** A direct pair still returns its combined
state. When the non-exhausted arm has more work, `TrySplit` walks
the first value operand of each integer copy or strict checked arithmetic
operation until it reaches the consumer loop. An earlier operand,
conditional path or unsupported operation prevents this proof. A
second pass in `StrictSuffix` checks the rest of the expression in
reverse slot order when splitting the two spending loops.
The plan's 256-slot bound covers both passes. The passes do not
enumerate the paths of a shared expression graph.

For that split, every intervening cursor must occur in the remaining expression,
pass the pure byte-reduction checks and get its source, seed and
captures from projections, forwarding copies of projections or
literals. The two paired loops must still satisfy the original
state-edge and prefix proofs. A delay total required to choose the
remote limit, for instance, supplies no exact capture. Calculated
report operands must be downstream of the consumer in the plan so
an earlier calculation used by the consumer cannot be repeated in
another frame. Explicit ordering, host observation and visit limits
keep the ordinary evaluation path.

**Finishing the expression.** After both workers drain, checked
addition reconstructs the original consumer result. For a continuation
the producer frame already has the true first subtotal. `Supply`
installs the finished consumer value in its previously empty cell.
The evaluator then demands the original root in that frame. The reporting expression
therefore keeps its guards, checked grouping, first failure and
cancellation. No intervening loop is started as a third parallel task.

[NamedLimitChecks.cs](../ScalarActivationChecks/NamedLimitChecks.cs)
checks both linked forms, each with 512 reference comparisons, signed
input changes and dormant versus demanded faults.
[MiddleChecks.cs](../ScalarActivationChecks/MiddleChecks.cs) distinguishes
a removed cursor from a demanded tally and a prerequisite. It checks
the two-tally report at the overflow boundary. Each queue contributes
536,870,911. A delay of one gives `(1,073,741,822 + 1) × 2 + 1`, exactly
the signed maximum. A delay of two overflows at multiplication and
the last tally must never open.

### When the consumer requires the middle loop

[Adjusted.gv](../../examples/warehouse/Adjusted.gv) has a different
dependency graph. Local spending supplies the remote seed. An
independent reduction supplies a value required to choose the remote
cutoff. [TrySplit](ScalarRunner.Rebase.cs) can schedule the producer
and that reduction together while keeping the consumer sequential.

1. Require the existing pure carried-state profile, strict first-operand
   path and exhaustion test. Trace the consumer's inputs and guards
   backwards, stopping at the producer and the discharged exhaustion
   test. Exactly one intervening byte reduction must be reachable
   from the consumer. Other reductions can appear before or after
   that one in the plan. Bound **only the producer** with
   `Magnitude` and the input length. Its arithmetic and every prefix
   must be safe, including checked remaining time for signed inputs.
   The resulting magnitude must be strictly below the ceiling.
2. [RequiredReduction](ScalarRunner.Prerequisite.cs) checks that all
   three sources are nonempty. The independent reduction can use
   constants and direct inputs through forwarding copies, guarded
   at most by the proven non-exhausted path. A seed or capture
   depending on the producer disqualifies it.
3. Prove actual demand. A capture edge alone is insufficient.
   A forward pass over the parent and the first consumer step
   describes what evaluating each slot would demand. It distinguishes
   values that cannot fail, known truth, the original incoming state
   and ceiling, a mandatory request for the reduction, and unknown
   work. The consumer starts below the same ceiling, so the first
   exhaustion test is false. The first item has unknown value.
   Follow guards and strict operands in evaluator order, taking
   only established selection arms. An earlier potentially failing
   operation, uncertain choice or recovery boundary blocks the proof.
   The step result must demand the reduction. This analysis reads
   no items and runs no arithmetic from the plan.
4. Use the existing bounded two-way map. In the reduction's private
   frame the proven exhaustion flag is zero. The original producer
   frame retains its real result. After drain, propagate failures in
   operand order, or install the completed reduction in that frame
   and resume the original root. There is no delta addition here.
   The original guard, remote calculations and later uses of the
   tally consume the saved values. This two-loop fork needs no further
   queue.

The proof allows a required reduction itself to fail. When it does,
the opt-in path drains the producer and never opens the consumer.
Ordinary execution can already have opened the consumer when it
requests the reduction. An ordered observer or quota therefore
always uses ordinary execution, including nested cursor events.
A busy helper budget can also serialize eligible work.

[PrerequisiteChecks.cs](../ScalarActivationChecks/PrerequisiteChecks.cs)
checks both completion orders inside real visits, ordinary observation
and quotas, exhaustion, earlier and recovered failures, cancellation
at the handoff and during remote work, fresh reuse and 576 signed
and empty comparisons. The [walkthrough](../../examples/fares/Loop.md#start-remote-picks-when-both-inputs-are-ready)
uses the same reopened plan throughout.

### Overlapping a strict report with the consumer

In [Workshop.gv](../../examples/warehouse/Workshop.gv) the result
depends on a fourth loop. The report uses its own source and the
same immutable setup and unit prices. The preceding proof still
selects the delay tally by consumer dependency. The report is
absent from that dependency graph, even when declared first.

**Finding a second pair.** Follow operand zero of the strict
arithmetic path to the consumer. Only the nearest binary operation's
right input is guaranteed to be requested on consumer success.
Require that input to be an independent, nonempty byte reduction
with the same input and guard restrictions as the delay tally.
For example, `(used / scale) + repairs` can fail at division before
the addition demands repairs. A conditional repair operand needs a
[separate demand proof](#proving-a-conditional-report-will-run).
Uncertainty here leaves the first pair eligible.

**Checking safety again with two workers.** After the first pair drains successfully,
the producer frame contains its actual subtotal. Install the actual
tally once, then run `ParentFacts` again with this completed integer
as a known input. No items are read during admission. Check every
potentially demanded remote arithmetic operation with `Magnitude`,
including the adjusted cutoff and proposed charges. For a positive
ceiling `L`, let `M` bound the absolute accumulated changes over both
queues. Requiring `M <= int.MaxValue - L` protects both the checked
subtotal and `L - subtotal` even when the subtotal is negative.
Cross-products preserve the exact unrounded bound.

Only the first decision needs the producer strictly below `L`.
The consumer runs with its true seed and all original comparisons.
A normal rejection, break or exact fit still supplies a value to
the strict final expression. In the exercise the two-queue bound
is `32 × 9 + 24 × 9 = 504`. That exceeds 289 but fits the arithmetic
headroom. If this second proof fails, ordinary demand decides whether
to start the report. If the report itself can fail, its failure is
returned only after the mandatory consumer has drained.

**Executing the join.** [EvaluatePair](ScalarRunner.Pair.cs) uses
the same two private frames and the existing bounded map for the
second pair. The caller evaluates the consumer. The helper, if
available, evaluates the report under the previously discharged
guard. Both prerequisite values are ready before either starts.
The consumer never waits for the report. Only the final expression
needs both results. Its original checked operation runs after the
report result is installed. The map joins admitted work on failure
and cancellation. Both pairs use the same worker ceiling without
nested fan-out.

[WorkshopChecks.cs](../ScalarActivationChecks/WorkshopChecks.cs)
holds a repair visit across remote completion, swaps the middle
declarations and reverses prerequisite completion. It compares
visits and executed operations with the ordinary checked plan,
including signed remaining-time overflow, a fault in the report,
and overflow in the final addition after both loops succeed.
The [walkthrough](../../examples/fares/Loop.md#let-remote-picks-finish-while-repairs-are-still-running)
includes a conditional variant. The rule currently admits one
independent right operand. It does not schedule an arbitrary DAG.

### Starting a mandatory sibling early

With a ceiling of three, [CanStartEarly](ScalarRunner.Rebase.cs) can
move the second safety check before the first fork. The producer must
still leave room, the nonempty consumer must demand the tally and
the consumer's success must imply demand for the independent report.
The eligibility proof now needs **all** of the following.

1. Resolve the tally seed and captures through verified copies of
   immutable input fields or constants. Bound every checked operation
   in the step and every possible prefix, including the seed. For
   maximum absolute update `D` and length `n`, the final magnitude is
   at most `abs(seed) + n × D`. A difference that consumes incoming
   state must fit even at the largest possible incoming magnitude.
   Include both arms and assume every item could be visited.
2. Supply that magnitude to the consumer proof. It cannot select
   an arm or establish a nonzero divisor. In Workshop the delay bound
   is 765, so the magnitude of the remote cutoff is at most 770.
   The independent safety check still limits priced quantities to 4.
   The combined bound of 504 protects checked arithmetic while allowing
   an ordinary budget stop. No queue or delay byte was inspected.
3. If any proof is missing, retain the two-worker path where eligible.
   Recheck the consumer using the settled tally. A report whose
   condition is still uncertain stays deferred. Ordered observers, quotas and serial
   work keep their original execution order.

**Handoff.** [RunReady](ScalarRunner.Pair.cs) offers three indices
to the existing bounded map. The caller owns the producer. A helper
can claim the report only while neither prerequisite has published.
An atomic word holds the claim bit and the number of publications.
Each prerequisite stores its own settlement before incrementing the
count. The second publisher takes exclusive ownership of the producer
frame, supplies the tally and evaluates the consumer when the report
has been claimed. The consumer starts with the actual producer state.
The report runs in a separate frame. Only final delivery waits for it.

If a prerequisite has already published, the late claim fails. This
prevents the caller or a recycled worker from taking a blocking report
with no worker left for the handoff. The original continuation can use
the two completed values directly. No prerequisite runs twice. Neither
path waits for a helper to start. An early Give failure in the report
is stored with its exception until earlier work drains. Cancellation
closes admitted cursors and returns the map's helper permits.

[ThreeWorkerChecks.cs](../ScalarActivationChecks/ThreeWorkerChecks.cs)
holds three live visits together, reverses publication order and checks
that the last publisher finishes the consumer while repairs are held.
It also forces an early report failure, final addition overflow and
cancellation before and during consumer execution. The
[walkthrough](../../examples/fares/Loop.md#start-repairs-with-three-workers)
shows the input change that defers the decision. The 504 Workshop
comparisons cover signed prices, both declaration orders and worker
ceilings of one, two and three. Eligibility and actual overlap are
recorded separately.

### Proving a conditional report will run

In [Spare.gv](../../examples/warehouse/Spare.gv) the nearest strict
right operand is a selection. The report is needed only if the
consumer's final subtotal is strictly below its ceiling.

**Identity.** [RemainingArm](ScalarRunner.Rebase.cs) checks the
selection and predicate under the same discharged exhaustion guard
or no guard. It follows forwarding copies and Boolean conversions.
It recognizes `result < limit`, reversed operands and complementary
tests with the arms exchanged. The comparison must use this consumer
and the same verified ceiling projection. The selected arm must
itself be the independent reduction accepted by `RequiredReduction`.
Equal numbers from other fields, arithmetic changes to the subtotal
and additional conditions cannot establish this identity.

**Two decisions.** For a positive integer limit `L` and a bound `M`
on every possible subtotal magnitude, require
`M <= min(L - 1, int.MaxValue - L)`. The first term proves at least
one unit remains. The second protects checked subtraction even for
negative subtotals. Use the existing wide cross-products without
rounding, reading items or evaluating branch expressions.

- With three workers the entry check uses both queue lengths, both
  per-item bounds and the independent estimate for the tally. In the
  example `M = 288 + 216 = 504`.
- With two workers, or when early work could not start, retry after
  both prerequisites succeed. Use the actual tally to check the
  cutoff and replace the producer estimate with the magnitude of the
  completed subtotal. Here `M = abs(144) + 216 = 360`. No producer runs
  again. A bound equal to the ceiling leaves the strict comparison unproved.
- If uncertainty remains, resume the original demand path. This can
  still run the report after the consumer finishes or skip it entirely.
  An unconditional report keeps its earlier arithmetic-only rule.

**Delivery.** [FinishSibling](ScalarRunner.Pair.cs) requests the
original comparison in the consumer frame after consumer success.
Its actual value must agree with the admitted arm before the report
value or its saved fault can be delivered. Resuming the original
root uses the memoized condition. The plan retains its selection,
checked addition and skipped arm. No new wire or public option is
needed.

[SpareChecks.cs](../ScalarActivationChecks/SpareChecks.cs) checks 216
signed comparisons against an independent sequential calculation
and ordinary checked execution. Separate gates hold repairs through
remote completion, including the decision made after local spending
settles. The [exercise](../../examples/fares/Loop.md#do-repairs-only-if-time-remains)
also covers a realizable exact fit, an early fault, cancellation,
serial execution, quotas and observed cursor order.

### Checking a runtime minimum

[Minimum.gv](../../examples/warehouse/Minimum.gv) tests the checked
expression `limit - result >= minimum`. [RemainingArm](ScalarRunner.Rebase.cs)
normalizes comparison direction and polarity for analysis only. It
verifies the subtraction uses the same ceiling and the actual consumer
result in that order. For an integer literal or a validated integer
input projection, possibly forwarded by copies, use the signed value
from the current invocation. A [computed threshold](#bounding-a-library-result)
can supply an upper bound. A different ceiling, a derived subtotal or
an extra condition leaves report scheduling to ordinary demand. The
independent local and tally decision can still succeed.

For positive ceiling `L`, minimum `K` and prefix magnitude bound `M`,
the conditional report requires both inequalities.

| Check | Reason |
| --- | --- |
| `M <= L - K` | Even the largest possible picking total leaves at least the requested time. |
| `M <= int.MaxValue - L` | Even the most negative possible total permits the checked subtraction. |

The first comparison widens before subtracting a possibly negative
threshold. Both checks use wide cross-products for rational bounds.
The earlier local fork still needs strict non-exhaustion, independent
of `K`. On the later decision, use the magnitude of actual local
spending and a bound on all remote prefixes. Both proofs use lengths
without inspecting queue entries. They may conservatively defer a
report that will ultimately run.

**Checked behavior matters.** With two picks costing −1 each and
`L = int.MaxValue - 1`, both picks succeed. The direct check
`result < limit` in Spare succeeds and the program returns −8.
Minimum must evaluate `L - (-2)`, which overflows even when `K` is
`int.MinValue`. A faulting repair stays closed. Reducing the ceiling
by one makes the subtraction fit and exposes the repair fault.
The admission test never replaces this expression in the plan.

[MinimumChecks.cs](../ScalarActivationChecks/MinimumChecks.cs)
exercises both declaration orders, both prerequisite completion orders,
actual overlap and deferred demand. The shared matrix adds 792
comparisons across signed prices, thresholds and worker ceilings.
The [walkthrough](../../examples/fares/Loop.md#change-the-repair-minimum-at-runtime)
uses one saved plan across all three decision points.

### Bounding a library result

[Allowance.gv](../../examples/warehouse/Allowance.gv) calls
[RepairMinimum](../../examples/warehouse/RepairPolicy.gv). Linking
exposes a comparison, a selection and a checked addition. The proof
uses the same [parent facts](ScalarRunner.Rebase.cs) for editable
and pinned code. It does not inspect source names or execute a helper.

For the arm selected by `limit - result >= threshold`, an **upper**
bound on the threshold suffices. If `threshold <= U` and the previous
proof establishes at least `U` units remaining, this arm must run.
The checked subtraction still needs independent signed headroom.
An exact input retains its sign. For computed values, the rule accepts
an integer magnitude bound with denominator one that fits signed
32-bit arithmetic. Unknown facts and other scales defer the report.

The allowance comparison uses direct input values. Follow only the
established arm. Bound the sum by `abs(base) + abs(selected allowance)`.
For nonnegative inputs this gives the same threshold as the direct
field. For a base of −100 and allowance 16 the bound is 116, even
though the signed sum is −84. The scheduler can miss early overlap
and still return the same result. It never uses that bound as an
exact selector, divisor, byte filter or runtime value.

Every selected intermediate must fit. A subsequent multiplication
by zero cannot erase a possible overflow. A comparison depending on
unproved arithmetic leaves the choice unresolved. If a direct choice
avoids a division by zero, that unused arm stays dormant. During
execution the consumer must succeed and its remaining-time subtraction
must settle before the policy sum is demanded. Any early report
failure waits for that original demand order.

[AllowanceChecks.cs](../ScalarActivationChecks/AllowanceChecks.cs)
compares signed inputs, both declaration orders and one to three
workers in 750 cases. It also checks a changed library, intermediate
overflow, cancellation and actual overlap. A gated check observes
zero policy executions at remote close. Normal completion executes
the comparison and addition once. The
[walkthrough](../../examples/fares/Loop.md#calculate-the-minimum-in-a-library)
compares all three admission boundaries with the direct input.

### Sharing a named outer calculation

In [NamedShifts.gv](../../examples/fares/NamedShifts.gv) the saved parent
has one division at #6. The morning and evening loops at #8 and #10 both
capture #6. Each private step receives the rate and multiplies by its own
item. The slot numbers illustrate this plan only.

1. **Prove safety without evaluating the local.** Admission reads the
   validated fields, lengths and plan metadata before constructing either
   parent frame. For this independent pair the coarser check still
   bounds the magnitude of 30/3 by 30. No quotient is computed. A zero divisor, an unproven denominator such as `rides - 1`,
   a possible overflow or an empty list sends the whole invocation to the
   ordinary evaluator. The original demand order then determines whether
   any failure occurs.
2. **Follow actual dependencies.** Walk backwards in the verified parent
   graph with one bit per loop, starting from the two sets of inputs.
   Each arithmetic node reached by both gets one invocation-local cell.
   This finds a shared ancestor even when the loops directly capture
   different fees derived from it. Distinct parent sites stay separate
   even for equal input values. The step matcher above remains independent.
3. **Wait for a use.** Parent frames start with no settled calculations.
   A seed can demand a value before a cursor opens. A body-only use waits
   for the actual step. After the operands settle, the parent uses the
   same single-primitive lock and success rule as a matched step. Frames
   retain their own memoized results. Nothing waits for a particular
   loop to start.
4. **Count after drain.** Each lane writes its own counters. For the named
   rate the first direct capture in each loop accounts for one execution
   and one sibling hit between them. The two later direct requests are
   parent memo hits. A warm capture does not walk its ancestors again.
   The adjusted product test shares subtraction and multiplication.
   Separate rate definitions over different fields still divide twice.

The [exercise](../../examples/fares/Loop.md#move-the-rate-above-both-loops)
checks both arrival orders, the independent one-worker path and a fresh
tariff. Cancellation at the first visit leaves the parent division untouched.
Cancellation at visit two drains both cursors after one division. An earlier
fault in the evening step can close that loop without ever asking for the
rate, even with morning held back. The tests also distinguish an empty
body from a required seed or an explicitly ordered initializer.

## Limits and next decisions

1. This covers top-level scalar iteration steps, including block steps.
   Nested block cursors, old fold bodies, retained entry runners, generated
   CIL and Wasm have no new reuse here. Before extending nested reuse, bound
   live storage across deferred projections and distinguish parent activations.
   A proof that a guarded value is stable still cannot justify moving its
   evaluation ahead of the guard.
2. Check the intended scope of [serial statements](../LanguageBreadth/CompilerOrder.md).
   In a separate probe, adding `serial` to `main` and placing an unused
   `var due = 1 / (quantity - 4);` just before the loop charge produced
   outer completion edges only. The nested step omitted the unused division.
   At 30/3 with quantity 4 the saved plan returned 40. An explicit named
   serial region around both inner statements retained the prerequisite and
   failed. This distinction already exists in [source lowering](../../Compiler/DataCompiler.Blocks.cs).
   Decide whether to specify or change it separately from preserving saved edges.
3. Count logical demand, actual work and concurrency separately. The
   [worker experiment](../WorkerChecks/README.md) allows pending provider
   reads to coexist with one CPU worker and proves overlap on two distinct
   managed threads using gates. Even two reads of bin 8 remain two requests.
   Its host supplies independent rows. A helper limit on one map cannot
   bound all external callers. The fare accumulator has a dependency between
   visits and checked addition can fail. Any automatic split needs an
   independence proof, a shared admission bound, deterministic first failure,
   cancellation and cleanup. Timing and profitability remain open.
4. The printed counters belong to the test harness. The existing
   [binding explorer](../../examples/fares/README.md) describes separate
   requests. A loop view would need occurrence, activation and visit identity
   plus execution and hit observations. A value in a trace alone cannot
   distinguish computation from reuse.
