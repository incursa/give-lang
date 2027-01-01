# Choosing a theorem for an array read

A library author can prove a rule once. The consumer decides whether to offer it during specialization. The compiler still has to check the rule's premises against the selected program.

[Ordinals.gv](Ordinals.gv) describes a column where each row holds its own position. In `OrdinalRead`, premise 0 says that every legal row `j` contains `j`. Premise 1 says that `i` is a legal row. The step `by Instantiate(0, i, 1);` applies the first premise at `i` using the second. That proves `c[i] == i`. The final `rewrite forward;` offers the index in place of the read. Omit that line to keep the theorem as a lemma.

[Progressions.gv](Progressions.gv) uses the same reasoning for two other equations. `DoubleRate` applies to `0, 2, 4, …` and `ShiftedRate` to `7, 8, 9, …`.

## Try a shipping schedule

Run from the checkout root. This example creates a temporary consumer and selects the progression library twice, first as Give source and then as a compiled proof file.

~~~sh
mkdir -p tmp
d=$(mktemp -d tmp/rates.XXXXXXXX)
cat > "$d/Shipping.gv" <<'GIVE'
namespace Shipping;

private const int[] Fees = Append(Append(Append(int[](), 0), 2), 4);

public int Quote(int i) {
    return if (i < 0 || i >= 3) { -1 } else { Fees[i] };
}
GIVE
laws=examples/collections/Progressions.gv
helpers=examples/collections/predicates/Predicates.gv
./give proofs "$laws" "$helpers" > "$d/laws.json"
./give package --specialize --proofs "$laws" --proofs "$helpers" "$d/Shipping.gv" > "$d/source.json"
./give package --specialize --proofs "$d/laws.json" "$d/Shipping.gv" > "$d/model.json"
cmp "$d/source.json" "$d/model.json"
./give serve "$d/source.json" --checked --iteration-limit 0 <<'INPUT'
{"id":"last","entry":"Shipping.Quote","args":["2"]}
{"id":"miss","entry":"Shipping.Quote","args":["3"]}
INPUT
~~~

Both builds should produce identical packages. Row 2 returns `4`. Row 3 returns `-1` without reading the column.

Try changing only the last fee from `4` to `5` and rebuilding. Neither equation holds for every row, so the read remains and row 2 returns `5`. Removing the guard also matters. Even if every row matches, an unrestricted index can fail with `Bounds`. A proof about the stored values cannot remove that failure.

## Try an ordinal column

The [decoder](../fastid/frozen/Alphabet.gv) stores each symbol's position. Select just its digit lookup.

~~~sh
./give package --specialize --proofs examples/collections/Ordinals.gv \
  --entry Incursa.FastDigits.Digit examples/collections/FrozenDictionary.gv \
  examples/fastid/dictionary/Encoding.gv examples/fastid/frozen/Alphabet.gv > "$d/digit.json"
~~~

Without `--proofs`, specialization keeps 388 bytes of column data. With `OrdinalRead`, it retains the 216-byte offset column and drops the 172-byte position column. These counts include column headers. Other entries can still need the original values. Eliminating a read can reduce logical byte charges.

Invalid proofs fail the build. A valid theorem whose premises cannot be established leaves that use unchanged.
