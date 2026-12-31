# Can credits and charges be combined in any order?

[Sales.Close](../../../examples/collections/orders/Sales.gv) adds each
charge to a table indexed by store. With one store and the contributions
`1, -1, 2147483647`, sequential execution returns 2147483647. Combining
the first and last contributions overflows. The final result alone can't
justify regrouping a signed sum.

Give checks an interval for every intermediate expression, a valid table
index and a maximum number of rows for each destination. If any check fails,
the ordinary evaluator retains demand and failure order. The same conditions
apply to CPU partitions, vector lanes and [Metal](../../MetalHost/Grouped.md).

## Run the arithmetic checks

The optional verifier uses Python 3.10 or later and Z3. Install the solver
in a separate environment. The compiler and applications don't need it.
From the checkout root, run the following in a POSIX shell.

```sh
proof=$(mktemp -d)
python3 -m venv "$proof"
"$proof/bin/python" -Im pip install z3-solver==4.15.4.0
"$proof/bin/python" -IB Experiments/TranslationChecks/Grouped/prove.py
```

[The script](prove.py) asks for a counterexample to each arithmetic
claim. Each set of hypotheses must also admit a witness. A timeout or
unknown result fails the check. Use `--verbose` to see examples that
invalidate weaker rules.

* Signed addition and multiplication use mathematical integer endpoints.
  The four products of endpoints cover the entire rectangle. Their values
  fit a signed 64-bit intermediate even for two minimum 32-bit inputs.
* A positive, fixed divisor preserves order under truncation toward zero.
  A signed remainder can be negative. Mask checks use 32-bit vectors.
* Widen the contribution interval to include zero. For endpoints `lo` and
  `hi`, require `count * lo >= int.MinValue` and
  `count * hi <= int.MaxValue`. The empty and one-row cases satisfy the
  bound for their sizes. Combining disjoint subsets of sizes `u` and `v`
  preserves the bound for `u + v`. By induction every partial sum fits if
  the destination receives at most `count` rows.
* A seeded minimum includes zero even if every price is positive. Zero is
  also part of a maximum with only negative prices. Separate worker tables
  may repeat this seed when merged.

## Check a decision made by the runtime

With .NET 10, run this from the same shell.

```sh
dotnet build Experiments/ArrayChecks -c Release -m:1
"$proof/bin/python" -IB Experiments/TranslationChecks/Grouped/prove.py \
  --assembly Experiments/ArrayChecks/bin/Release/net10.0/ArrayChecks.dll
```

[BatchBounds](../../ArrayChecks/BatchBounds.cs) captures the operations,
field ordinals, limits and rows from actual admitted batches. These test
reports have no authority to start work. [The independent checker](witness.py)
uses signed bit vectors for each input and widens arithmetic before narrowing.
It asks whether **any** row in the recorded ranges can cause a failure,
select an invalid destination or produce a contribution outside the bound.
It checks the resulting partial limits with Python integers.

For the 512 invoices with masked store numbers, each store can take 32
rows. The checker counts every destination. Shifting one invoice to the
next store breaks the limit. It also rejects an inflated cap, a lower
bound that omits a possible credit and a too-small key range.

These checks establish arithmetic properties under the stated hypotheses.
They assume each row appears once and each field updates the same store
independently. Recognition of the Give loop, machine code generation,
memory ordering, cancellation and the scheduler still require their own
tests. The optional solver runs separately from the offline test suite.
