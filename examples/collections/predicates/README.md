# Use ordinary predicates in a theorem

[Predicates.gv](Predicates.gv) defines two generic functions. `ForAll` passes each **index** to a callback and stops at the first false result. An empty array needs no calls. `InBounds` tests whether an index is valid for the array.

[Colocated.gv](Colocated.gv) puts both functions beside `OrdinalRead`. [ImportedOrdinals.gv](ImportedOrdinals.gv) puts the same law in another namespace and imports the helpers. [RateLaws.gv](RateLaws.gv) uses them to describe two different schedules.

In `DoubleRate`, the callback captures `rates` and checks `rates[row] == row + row`. The second premise places `x` inside that same array. Give can infer the step that applies the row equation at `x`. The compiled proof records that step for independent checking. A function that simply returns true cannot establish the equation.

## Check the laws

Run from the checkout root. Each command writes a proof file. The two ordinal examples are alternatives.

~~~sh
p=examples/collections/predicates
mkdir -p tmp
d=$(mktemp -d tmp/predicates.XXXXXXXX)
./give proofs "$p/Colocated.gv" > "$d/local.json"
./give proofs "$p/ImportedOrdinals.gv" "$p/Predicates.gv" > "$d/imported.json"
./give proofs "$p/RateLaws.gv" "$p/Predicates.gv" > "$d/rates.json"
~~~

Select one file explicitly when building the [decoder](../../fastid/frozen/Alphabet.gv). The compiler must still verify the actual values and the bounds of each demanded read.

~~~sh
./give package --specialize --proofs "$d/local.json" --entry Incursa.FastDigits.Digit \
  examples/collections/FrozenDictionary.gv examples/fastid/dictionary/Encoding.gv \
  examples/fastid/frozen/Alphabet.gv > "$d/digit.json"
~~~

Using `"$d/imported.json"` gives the same package. The two rate equations do not hold for the decoder's ordinal values, so choosing `"$d/rates.json"` keeps that column.

## Call the same helpers

[RateChecks.gv](RateChecks.gv) checks three rates at build time. Its runtime entry `Matches` appends a fourth rate, then checks the resulting array. Use the same shell.

~~~sh
./give package --const-iterations 3 "$p/Predicates.gv" "$p/RateChecks.gv" > "$d/checks.json"
./give serve "$d/checks.json" --checked --iteration-limit 4 <<'INPUT'
{"id":"double","entry":"Shipping.Matches","args":["6"]}
{"id":"changed","entry":"Shipping.Matches","args":["7"]}
{"id":"first","entry":"Shipping.UntilMiss","args":["0","0"]}
{"id":"later","entry":"Shipping.UntilMiss","args":["1","0"]}
{"id":"empty","entry":"Shipping.Vacuous","args":["0"]}
INPUT
~~~

Expect `true`, `false`, `false`, `DivisionByZero` and `true`. In the third request, row zero fails the first comparison and the loop stops. In the fourth, the comparison succeeds and demands the division. The empty array never evaluates its callback.

[BuildChecks.gv](BuildChecks.gv) exercises early exit in constant initializers. The original rates take three visits, the revised rates fail on the second visit and the final check stops on the first. The compiled result needs no runtime visits.

~~~sh
./give package --const-iterations 6 "$p/Predicates.gv" "$p/BuildChecks.gv" > "$d/built.json"
./give serve "$d/built.json" --checked --iteration-limit 0 <<'INPUT'
{"id":"built","entry":"Shipping.Build.Verify","args":[]}
INPUT
~~~

Expect `true`. Lowering the build limit to five rejects the initializer.
