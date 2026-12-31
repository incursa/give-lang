# Count names with a growing text index

[Words.gv](Words.gv) counts a batch and returns each spelling with its
count in first-seen order. [Tally.gv](Tally.gv) imports just Words. It
passes a `Word[]` to `CountWords` and scans the returned `Usage[]` for one
name. The two Give functions exchange typed arrays directly.

```give
var table = EmptyIndex<string,int>();
foreach (var word in words) {
    var count = GetNameOr(table, word.text, 0);
    table = SetName(table, word.text, count + 1);
}
```

`SetName` returns the new dictionary. Keep the previous value if you
need an earlier count. A miss requests the fallback. A stored zero
counts as a hit. The [library](../IndexedDictionary.gv) also supports
`AddName` and `ReplaceName` when duplicates or missing keys should fail.
See the [API reference](../../../Experiments/DeveloperPreview/Libraries.md#text-keys).

## Try the two modules

Run these commands from the checkout root with the .NET 10 SDK. Keep the
same terminal for both blocks.

```sh
collection=examples/collections
folder="$collection/words"
scratch=$(mktemp -d)
./give pack Indexes "$collection/IndexedDictionary.gv" > "$scratch/index.json"
index=$(shasum -a 256 "$scratch/index.json" | cut -d' ' -f1)
./give test --component Words.CountWords --module "$scratch/index.json" "$index" "$folder/Words.gv"
./give pack --module "$scratch/index.json" "$index" Words "$folder/Words.gv" > "$scratch/words.json"
words=$(shasum -a 256 "$scratch/words.json" | cut -d' ' -f1)
./give test --component Tally.main --module "$scratch/index.json" "$index" --module "$scratch/words.json" "$words" "$folder/Tally.gv"
printf '"Aa"\n' | ./give run --component Tally.main --module "$scratch/index.json" "$index" --module "$scratch/words.json" "$words" "$folder/Tally.gv" -
```

The first test runs [eight batches](Words.gv.tests.json). The second
checks [ten queries](Tally.gv.tests.json) through the pinned libraries.
The final command prints `"3"`. Try `"BB"` for `"2"` and `"aa"` for `"0"`.

Send your own batch to the first function. The terminal format uses
qualified record names, so the input below contains three `Words.Word`
values.

```sh
printf '%s\n' '[{"type":"Words.Word","fields":{"text":"BB"}},{"type":"Words.Word","fields":{"text":"Aa"}},{"type":"Words.Word","fields":{"text":"BB"}}]' |
    ./give run --component Words.CountWords --module "$scratch/index.json" "$index" "$folder/Words.gv" -
```

Expect two `Words.Usage` records. The first contains `BB` with count 2.
The second contains `Aa` with count 1. The CLI encodes an integer as a
decimal string.

## Why these keys

The private `TextCode` helper visits each Unicode scalar, multiplies
the previous code by 31, adds the scalar and takes the remainder
modulo 67,108,859. Even the largest intermediate fits a signed integer.
Both `Aa` and `BB` produce 2112. The lookup checks the spelling along
the chain, so the two names remain distinct when the index grows from
seven buckets to fifteen. Uppercase, lowercase and different Unicode
sequences stay distinct. For example, `Å` and `A` followed by U+030A
use separate positions.

Inserting a name stores its code so resizing can reuse it. A lookup
still reads the supplied name and can visit every row if all codes
collide. The code belongs to this library and can change. Keep the
name itself for identity. [Run the larger checks](../../../Experiments/DictionaryExamples/README.md#growing-index)
to exercise 64 colliding names, record values and old snapshots.

## Update an index repeatedly

[Occurrences.gv](Occurrences.gv) generates 256 product codes and looks
up the previous count before each update. It visits the codes in steps
of seven. Since seven and 256 have no common factor, each code appears
once in every 256 scans. Scan number 38 is the first to see `part103`.

In the same terminal, run the [six saved cases](Occurrences.gv.tests.json)
and process 32,768 scans three ways.

```sh
scans="$folder/Occurrences.gv"
./give test --component Occurrences.main --module "$scratch/index.json" "$index" "$scans"
printf '"32768"\n' |
    ./give run --component Occurrences.main --module "$scratch/index.json" "$index" \
        --call-limit 1000000 --iteration-limit 4000000 "$scans" -
./give package --entry Occurrences.main --module "$scratch/index.json" "$index" "$scans" > "$scratch/scan.json"
./give run-columns --interpret "$scratch/scan.json" 32768
./give run-columns --immutable "$scratch/scan.json" 32768
```

Expect `"128"` from the component and `128` from both runs of the saved
plan. The component takes explicit call and visit budgets for this larger
batch. The last command emits CIL in the current process. See
[how Give handles a late lookup](../../../Experiments/LinearColumnChecks/README.md#when-a-lookup-waits-until-the-loop-is-over)
and [check two million scans](../../../Experiments/DictionaryExamples/README.md#repeated-scans).
