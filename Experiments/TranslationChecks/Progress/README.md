# Why the cursor fits the visit budget

Give lowers a [bounded tail call](../../DeveloperPreview/Language.md#finish-with-a-bounded-call)
or a [cursor loop](../../DeveloperPreview/Language.md#advance-a-cursor)
to a finite range. Let `r` count the positions still available to the
cursor. For an ascending cursor use `max(0, end - cursor)`. For a
countdown use `max(0, cursor - end)`. The
[driver](../../MapExecution/IterationCursor.cs) widens the two endpoints
before subtracting. Two signed 32-bit values can be 4,294,967,295 apart.

Start with zero visits and give the driver the initial distance. At a
loop boundary the invariant is

```text
visits + r <= initial distance
```

When the bound test passes, at least one visit remains. That visit can
stop on a further condition, fail or move the cursor. A successful
advance by a positive integer reduces the remaining distance by at
least one, even if the step varies or overshoots the end. The invariant
therefore holds after every continuing step. Once the allowance runs
out, the base case must apply. A host can still cancel or set a smaller
budget. The proof gives an upper bound on the program's demand.

## Check the obligations

Use the [optional solver environment](../Grouped/README.md) from the
checkout root.

```sh
python3 -IB Experiments/TranslationChecks/Progress/prove.py --verbose
```

[The script](prove.py) checks both directions. It uses signed bit vectors
for widening and mathematical integers for the distance, checked update
and visit count. Each obligation must have satisfiable premises. The
solver must also find concrete counterexamples to moving the limit along
with the cursor, advancing by zero, evaluating a dormant test and other
invalid rules. With Z3 4.15.4 the script checked 24 obligations and caught
nine mutations.

The argument assumes that the compiler recognized the intended cursor,
the limit is invariant and the body either exits or makes the stated
progress. It doesn't certify the recognizer or generated code. Run
[the source checks](../../ExpressionChecks/TailCallChecks.cs) and
[the deployment checks](../../NumericHost/check.py) separately. In
particular the compiler must preserve argument demand and evaluation
order, including an overflow in a step that would cross the limit.
