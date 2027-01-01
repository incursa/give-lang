# FastId with a frozen dictionary

[Try the optional library proof](../../../Experiments/LibraryProofChecks/README.md) on the specialized `Digit` entry. It removes the 172-byte position column and retains the 216-byte offset column. The proof has to establish the value at every position and the bounds of every demanded read. The same application still builds without evidence. The [checked reference replay](../../../Experiments/FastId/proofs.py) compares the full parser and record results separately.

[Alphabet.gv](Alphabet.gv) imports [FrozenCollections](../../collections/FrozenDictionary.gv) and the same [alphabet](../dictionary/Encoding.gv) as the [encoder](../dictionary/Codec.gv). The [parser](../seventh/Parse.gv) uppercases ASCII input. The decoder maps `O` to `0` and both `I` and `L` to `1`. Missing symbols return `-1`, distinct from digit zero.

The initializer checks the length and permitted symbols, inserts each key with its position, then calls `Freeze`. Duplicate keys fail in `AddFrozen`. The 32 keys span 43 character codes from `0` through `Z`, within the library limits of 256 slots and two slots per key. The dense index stores one-based row numbers. A zero slot means a miss. The lookup checks the bounds before subtracting the low code.

## Try a hit and a miss

From the checkout root with .NET 10, run the decoder with no loop visits allowed.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/fastid-frozen.XXXXXXXX)
lib=examples/collections/FrozenDictionary.gv
keys=examples/fastid/dictionary/Encoding.gv
client=examples/fastid/frozen/Alphabet.gv
./give package --specialize --entry Incursa.FastDigits.Digit --const-iterations 635 "$lib" "$keys" "$client" > "$work/digits.json"
./give serve "$work/digits.json" --checked --iteration-limit 0 <<'REQUESTS'
{"id":"last","entry":"Incursa.FastDigits.Digit","args":["Z"]}
{"id":"missing","entry":"Incursa.FastDigits.Digit","args":["U"]}
{"id":"alias","entry":"Incursa.FastDigits.Digit","args":["O"]}
REQUESTS
```

Expect `"31"`, `"-1"` and `"0"` respectively. To compare the same package from pinned modules, continue in that shell.

```sh
./give pack FrozenCollections "$lib" > "$work/library.json"
./give pack Incursa.Encoding "$keys" > "$work/alphabet.json"
libraryPin=7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59
alphabetPin=52630554a5c3c42fefd2f19923ca7d09311a8c811b2f1ba52f2ee0dce55859c9
./give package --specialize --entry Incursa.FastDigits.Digit \
    --module "$work/library.json" "$libraryPin" \
    --module "$work/alphabet.json" "$alphabetPin" "$client" > "$work/pinned.json"
cmp "$work/digits.json" "$work/pinned.json"
```

## Work and storage

The decoder-only packages retain these activities and bytes, including helper and loop bodies. The last column counts encoded column windows including their headers.

| Decoder | Activities | JSON bytes | Compact GML bytes | Column bytes |
| --- | ---: | ---: | ---: | ---: |
| [Positional series](../array/Alphabet.gv) | 39 | 7,761 | 689 | 216 |
| [Linear dictionary](../dictionary/Alphabet.gv) | 57 | 11,646 | 1,099 | 344 |
| [Original frozen dictionary](../../../Experiments/DictionaryExamples/Direct.gv) | 96 | 18,976 | 1,638 | 560 |
| Current frozen dictionary | 154 | 29,300 | 2,084 | 560 |
| Either library with `--specialize` | 60 | 12,130 | 1,137 | 388 |

| Give loop visits | Build | Digit 0 | Digit A | Digit Z | Missing U |
| --- | ---: | ---: | ---: | ---: | ---: |
| Positional series | 75 | 0 | 0 | 0 | 0 |
| Linear dictionary | 528 | 1 | 11 | 32 | 32 |
| Frozen dictionary | 635 | 0 | 0 | 0 | 0 |

Freezing adds 32 bounds visits, 43 initializations and 32 index writes to the 528 insertion and duplicate-check visits. The initializer folds into three columns and two bounds. The ordinary package retains the guarded hash probe and scan. For the selected Digit entry, `--specialize` proves that the offsets are present and the range is ordered. It drops both unused loop bodies and the keys. Adding a public entry to enumerate the keys keeps their 172 bytes. [Compare actual plans and payloads](../../../Experiments/FastId/specialize.md). The dense path reads the offset and, on a hit, the value. It avoids the key scan while keeping insertion order. The positional series is smaller for this alphabet.

Zero visits applies to Give loops in `Digit`. The integer reads check each header and exact column size. In the specialized package the bounds check can reject an outside character before any column access. Every integer word is valid. The runtime still charges the full logical bytes, and other element types can require scanning every cell. Decoding `80` also takes two parser visits and 64 transpose visits. These counts do not establish elapsed time or constant-time execution.

## Reproduce the checks

```sh
python3 -B Experiments/FastId/frozen.py
python3 -B Experiments/FastId/specialize.py --types ../types
```

The [test](../../../Experiments/FastId/frozen.py) checks all ASCII inputs and two non-ASCII scalars in checked and four-worker modes. It reverses and restores the shared alphabet, checks both consumers, rejects malformed alphabets and stale pins, and round-trips the models through GML. The second command uses the existing [pinned Types oracle](../../../Experiments/FastId/compare.py) for 4,609 scalar and 3,888 typed requests per mode.

Four disposable copies test what the dense branch actually reads. An invalid final key scalar leaves `Z` at 31. Redirecting the last offset to row one changes `Z` to 0. Changing only the final value changes `Z` to 42. Clearing the index with that invalid key present selects the fallback and yields `InvalidValue`. The original model remains intact.
