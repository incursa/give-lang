# Proving bounded integer operations

`ScalarProof` analyzes a validated `ScalarPlan`. The checked evaluator is
the reference. A proof permits the evaluator to omit the identified check
only. It must still demand inputs, honor guards and wait for predecessors.
A serialized plan cannot supply its own proof.

For example, with this dynamic trip count the addition is safe on every
step the executor can start.

```gv
int main(int n) { return Fold(n, 0, AddFive); }
int AddFive(int total, int index) { return total + 5; }
```

The executor checks the trip count first. Values outside 0..65,536 fail.
The largest incoming state is 327,675 and the largest result is 327,680.
Reading the aggregate result interval alone would be insufficient. For
example, `(total + 1) - 1` preserves a successful input, yet the addition
fails at the maximum signed integer.

## Analysis rules

The [block profile](../ModelLanguage/Blocks.md) permits a fold inside a step.
A main graph that calls `Fold(1,0,Step)` cannot establish safety for
`Fold(1,2147483647,Step)` in an inner body. Both may refer to the same
increment function. Until the analysis covers every nested caller, keep
the checks on the shared step in that profile. The [managed](../ExpressionChecks/BlockChecks.cs)
and [JavaScript](../ExpressionChecks/blocks.cjs) cases demand overflow only
when the enclosing loop actually runs.

- Each interval contains every possible **successful** value at that slot.
  Unknown integer producers start at the full signed width. A proof for
  one use of a step function must also hold for every other use.
- Signed guards and guaranteed requirements narrow operands locally. The
  analysis follows the signed paths described below and never moves a proof
  back to a shared producer.
- An exact count up to 1,024 can be simulated abstractly within a shared
  budget of 65,536 step activities. For larger counts and dynamic counts,
  the analysis looks for an integer step of the form
  `state + b * index + c`. It derives this relation using checked coefficients.
  Unknown operations, nonlinear updates or oversized coefficients fall back
  to a full incoming state interval.
- The total change after `n` steps is `b*n*(n-1)/2 + c*n`. The extrema over
  an interval occur at its ends or beside the sign change of `b*i+c`.
  For byte folds, each input can independently be 0..255. Multiplying the
  least and greatest increments by the admissible counts bounds the sum.
  These endpoint calculations fit signed 128-bit arithmetic.
- For a maximum of `N` iterations, all incoming states have prefixes of
  length 0 through `N-1`. One analysis of the entire step with that state
  interval checks each intermediate operation separately. A second interval
  bounds final states using the admissible trip counts. Imprecise or
  independent intervals can retain an unnecessary check.

[LoopProofChecks](../LanguageChecks/LoopProofChecks.cs) compares execution
with every check enabled and with proven checks omitted. It exercises the
full trip limit, sign changes, byte inputs, shared step functions, unsupported
updates, inherited requirements and a deliberately skipped gate.

## Preconditions and guarded uses

```gv
int Octet(int x) {
    return if (x < 0) { 0 } else { if (x < 256) { 1 } else { 0 } };
}
serial int main(int x) requires (Octet(x)) {
    var a = 1;
    var b = a + 4;
    return x * b;
}
```

The entry requirement remains dynamic. A nonzero result from `Octet`
requires the outer false arm and the inner true arm. Together those
comparisons establish 0..255. The multiplication has two immediate
predecessors in this plan. Their `After` paths reach the entry gate, so
the product is in 0..1,275. Its overflow check can be omitted. Calling
this program with 256 must still produce a contract failure.

- On entry to an activity, all its signed guards held. Each `After`
  predecessor also completed, possibly by skipping. A predecessor whose
  guards are a prefix of the activity's guards must have run. Its
  established requirements carry forward, including through joins. This
  rule is applied at each edge. A skipped intermediary cannot establish a
  requirement even if the requirement itself has no guards.
- A `Select` result implies an arm only when the other arm cannot produce
  the observed truth value. A successful `Copy`, `Widen`, `Narrow` or
  `Require` preserves the underlying number. This lets a comparison of
  a widened input constrain the original integer. A known nonzero input
  may still be negative, so that fact is tracked separately from its range.
- `Recover` and failure observers can succeed after their operands fail.
  Success alone gives no evidence about the checks inside those operands.
  A requirement can constrain its successful return value but cannot
  prove itself or suppress evaluation of the predicate.
- Per activity the analysis retains at most 32 predecessor predicates.
  Each operand uses a total budget of 64 predicate visits, including
  nested selections. At either limit the remaining facts are ignored.
  Checks without sufficient evidence stay in place.

[ProofChecks](../LanguageChecks/ProofChecks.cs) compares the two execution
modes on guarded arithmetic, narrowing, repeated requirements, ambiguous
branches, recovery and a deliberately skipped intermediary.

## Record state

A record travels through the graph as a vector of field ranges. `Pack`
takes all its fields from one evaluation. `Copy` preserves the vector and
`Field.i` reads the selected component. If a `Select` condition is unknown,
each component is widened to include both alternatives. An exact short
fold transfers the entire vector together, so swaps read both old values.

```gv
record Pair { int count; long sum; }
Pair Step(Pair p, int i) { return Pair(p.count + 1, p.sum + i); }
long main(int n) {
    var p = Fold(n, Pair(0, 0), Step);
    return p.sum * 2 + p.count;
}
```

For every admissible count, `count` stays in 0..65,536 and `sum` in
0..2,147,450,880. Both increments fit. The final multiplication and
addition take place in `long`, so their bounds also fit. An update of the
form `old + b * index + c` can use the scalar proof only when `old`
comes from that same field. An oversized symbolic coefficient loses
precision for the affected expression without discarding an independent
field's bound.

For other fields, the analyzer starts from the seed and attempts to find
a closed interval for all remaining components together. Each trial
computes one whole step over the candidate input ranges and joins the
result with the previous candidate. Unchanged ranges contain the seed
and every successful update. Trials cannot authorize omitted checks.
After four unsuccessful trials or exhaustion of a shared budget of
65,536 trial activities, all remaining fields widen to their declared
widths. This includes apparently stable fields that may depend on
another field still growing. Only the final transfer over established
ranges supplies decisions for the step.

[ProductProofChecks](../LanguageChecks/ProductProofChecks.cs) also tests
intermediate overflow, a failing sibling that the caller never projects,
a shared step with different seeds and a direct plan selecting entire
records before projecting fields.

## Calling a function more than once

[EntryProof](EntryProof.cs) analyzes one selected entry at a time. Each
ordinary call has a child frame keyed by its local slot. A scalar call
has a sequence of stage proofs keyed by the call slot and stage ordinal.
The same definition can have different decisions at two sites. A caller's
guard narrows argument intervals. A successful return can pass numeric
bounds and field intervals back to the caller or into the next stage.
An opaque host result starts at its declared width. No assumption about an
external value follows from the operation's name.

The runner recomputes decisions from validated plans. No proof flags
cross the wire. A proven numeric operation can skip the corresponding
overflow test. A proven Require can omit the rejection test while still
demanding the predicate. Neither decision deletes a data dependency,
ordered predecessor, guard or completion obligation. RunChecked is the
comparison path. ScalarComposition.Summary remains independent of the
caller and Analyze specializes one route.

To bound analysis of shared graphs, an entry can specialize up to 65,536
additional body slots and eight scalar parts containing helper functions.
A frame that does not fit retains its checks and yields a full-width result.
This limit is separate from the fold trial budget. In inspect-route,
`proof.truncated` reports incomplete specialization. The CLI prints up to
512 decisions and sets `moreChecks` for additional rows. In a path such
as root/4/0, 4 is a call slot and 0 can identify the first scalar stage.
Use [the billing example](../../examples/billing/) to compare two routes.

## Checked numeric demand

A lazy contract can protect an expression even when that expression is
declared before the test. In this program the product fits in a signed
64-bit integer whenever it is requested.

```gv
long main(long x) {
    var y = x * 4096;
    return Require(x >= 0 && x <= (Widen(1) << 32) - 1, y + 4);
}
```

The [numeric analysis](ScalarProof.Numeric.cs) first obtains conservative
successful ranges for the entire scalar body. The upper limit may occur
after the product in slot order. A reverse pass from every completion root
intersects conditions from all incoming paths. Each select arm adds the
signed selector. Only the payload of a requirement adds its predicate.
Guards, the predicate itself and ordered predecessors have their own edges.
A producer used earlier by the predicate or by a serial declaration keeps
its original check. At most 32 additional predicates survive per slot.
These facts share the existing 64-visit limit when narrowing each operand.
This pass applies to scalar numeric bodies without folds or failure
observers. All plans still receive the normal guard and predecessor analysis.

Equality with a singleton can narrow a value, and inequality can rule out
zero even inside a signed interval. Division takes endpoint quotients on
each side of zero in signed 128-bit arithmetic. Remainders have the
dividend's sign and magnitude below the divisor's absolute value. An
interval excludes failing evaluations. It cannot by itself prove that the
divisor is nonzero or that dividing the smallest value by −1 succeeds.

`ScalarProof.NumericAt(slot)` exposes the two operand bounds, successful
result bounds, nonzero divisor fact and a nullable closed constant
for these plans. Only a tree of checked constant operations with no
completion edges qualifies. Its enclosing guards still apply. A failing
constant expression stays dynamic and faults only on demand. In
`(1 / x) * 0` every successful result is zero, yet the division must run.
No new property travels in the model or supplies proof evidence to readers.
See [the proof tests](../LanguageChecks/ProofChecks.cs) for weakened paths,
overflows, failing constants and an earlier use of a shared producer.
