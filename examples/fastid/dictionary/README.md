# FastId with an imported dictionary

[Alphabet.gv](Alphabet.gv) builds a `Dictionary<char,int>` using the ordinary Give [collection library](../../collections/Dictionary.gv). Its only public entry is `Incursa.FastDigits.Digit(char)`. The [parser](../seventh/Parse.gv) uppercases ASCII input before calling it. [Codec.gv](Codec.gv) preserves the original encoder logic. ID generation and the public service ports stay unchanged.

Only the collection library can construct the underlying record or access its two array fields. The decoder calls `Empty`, `Add` and `GetOr` through the public API.

The encoder and decoder import one [alphabet](Encoding.gv). The encoder reads the string in a constant initializer. The decoder passes the same string to its builder. A single loop adds the symbols in encoder order. It checks the length and allowed characters, and `Add` rejects a duplicate. This gives all 32 legal keys exactly once. Reversing the alphabet changes both directions. The first digit then encodes as `Z`, and `Z` decodes to zero. At lookup, `O` means `0`, and `I` and `L` mean `1`. A missing key returns `-1`, distinct from the stored zero.

## Try it

Run from the repository root with .NET 10.

~~~sh
mkdir -p tmp
work=$(mktemp -d tmp/fastid-dictionary.XXXXXXXX)
lib=examples/collections/Dictionary.gv
client=examples/fastid/dictionary/Alphabet.gv
encoding=examples/fastid/dictionary/Encoding.gv
./give package --const-iterations 528 --entry Incursa.FastDigits.Digit "$lib" "$encoding" "$client" > "$work/digits.json"
./give serve "$work/digits.json" --checked --iteration-limit 32 <<'REQUESTS'
{"id":"zero","entry":"Incursa.FastDigits.Digit","args":["O"]}
{"id":"last","entry":"Incursa.FastDigits.Digit","args":["Z"]}
{"id":"missing","entry":"Incursa.FastDigits.Digit","args":["U"]}
REQUESTS
~~~

Expect `"0"`, `"31"` and `"-1"` respectively. The parser still distinguishes decimal-first parsing from decoding. ID 2 encodes to `80`. Parsing that string as a decimal first gives ID 80. Decoding it as Base32 gives ID 2.

To use the two dependencies as pinned modules, run these commands in the same shell. Review each module before changing its pin.

~~~sh
./give pack Collections "$lib" > "$work/collections.json"
./give pack Incursa.Encoding "$encoding" > "$work/encoding.json"
pin=19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72
symbols=52630554a5c3c42fefd2f19923ca7d09311a8c811b2f1ba52f2ee0dce55859c9
./give package --entry Incursa.FastDigits.Digit --module "$work/collections.json" "$pin" \
    --module "$work/encoding.json" "$symbols" \
    "$client" > "$work/pinned.json"
cmp "$work/digits.json" "$work/pinned.json"
~~~

## What remains at runtime

The build uses 32 visits in the client loop and 496 in duplicate checks over prior keys. The initializer folds to two immutable columns. Each contains a 44-byte header and 32 four-byte cells. The deployed dictionary retains a linear search in `Find`. The [array alternative](../array/README.md) spends 75 build visits preparing a direct positional lookup.

The decoder-only packages produced these sizes with the pinned library. Activity counts include all retained helper and loop bodies.

| Decoder | Activities | JSON bytes | Compact GML bytes | Column bytes |
| --- | ---: | ---: | ---: | ---: |
| Positional array | 39 | 7,761 | 689 | 216 |
| Dictionary | 57 | 11,646 | 1,099 | 344 |

| Checked loop visits | Build | Lookup `0` | `A` | `Z` | Missing `U` |
| --- | ---: | ---: | ---: | ---: | ---: |
| Positional array | 75 | 0 | 0 | 0 | 0 |
| Dictionary | 528 | 1 | 11 | 32 | 32 |

Visits count Give loop iterations. They exclude storage validation. A character read validates every scalar in the column. Integer reads check the header and exact size, then read one fixed-width cell. Neither the visit count nor the serialized size measures elapsed time. In the typed service, decoding `80` spends two visits in the parser, ten in dictionary lookups and 64 transposing bits.

## Checks

```sh
python3 -B Experiments/FastId/dictionary.py
python3 -B Experiments/FastId/dictionary.py --types ../types
```

The [first command](../../../Experiments/FastId/dictionary.py) uses the checkout, Python 3 and the .NET 10 SDK. It exercises all nine scalar routes and both typed routes. It prints the module SHA-256, decoder activity counts, JSON and compact GML sizes, stored bytes and checked visit limits. It compares direct source with a freshly packed, pinned dependency, rejects stale pins after a library edit and checks restoration. It checks that the public `Size` returns 32 and that access to either private field or the record constructor fails with `GV2090`. It reconstructs both column payloads independently and exercises the same builder with runtime keys in a separate temporary entry. It checks guarded misses, malformed alphabets, aliases, ambiguous IDs and GML round trips under checked and four-worker execution.

The second command replaces the small service fixtures with 4,609 scalar and 3,888 typed requests using the existing [pinned C# oracle](../../../Experiments/FastId/compare.py) from a local Types checkout. The oracle reads that revision with Git and builds in a temporary directory.
