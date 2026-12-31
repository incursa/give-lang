# Frozen FastId specialization checks

The [test](specialize.py) compares retained work and literal storage for the [Digit entry](../../examples/fastid/frozen/Alphabet.gv). The two imports are the original FrozenCollections module and [alphabet](../../examples/fastid/dictionary/Encoding.gv). [Direct.gv](../DictionaryExamples/Direct.gv) preserves the original fixture. [FrozenDictionary.gv](../../examples/collections/FrozenDictionary.gv) adds a hash fallback. The test checks both pins. Each selected entry set is packaged twice, once from source and once from the two pinned modules. Both must emit identical bytes. Each package goes through a lossless JSON → GML → compact GML → JSON round trip before execution.

From the checkout root with Python 3 and .NET 10, choose a new report path.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/measure-digit.XXXXXXXX)
python3 -B Experiments/FastId/specialize.py --report "$work/inventory.json"
```

Use `--baseline-only` for the original compiler. Add `--types ../types` to use the existing pinned C# oracle for ordinary and specialized scalar and typed services. Without it the test uses local fixtures.

## How to read the evidence

The inventory counts every serialized activity, including guarded operations and helper bodies. Each body has an operation histogram. The access list records the exact operation, local slot and signed guards of column operations and loop calls. The column list identifies literal payloads against independent encodings of the input characters, values and one-based offsets. It reports every occurrence, its byte length and SHA-256. Two equal lengths can describe different arrays. Column bytes include each 44-byte header and exclude the two scalar bounds.

At `4aa68a7`, the ordinary decoder package has SHA-256 `d51b1c23166748eccb2e572361e5b827ab476fcc4a3b09ed7322271ab1b4d880`. Its lookup already serves all 130 test inputs at zero Give loop visits. A guarded loop call and its 16-activity fallback body still occupy space. The counter reports executed loop visits only. It cannot establish removal of a body, absence of storage validation, or wall-clock performance.

The test appends a temporary public `SymbolAt(int i)` that calls `FrozenKeyAt<char,int>(Positions, i)`. When only Digit is selected, that unused declaration must leave the original package unchanged. When selected, enumeration must return all 32 characters in insertion order and fail with Bounds at indices −1 and 32. The combined selection tests both behaviors in the same artifact.

## Independent controls

The ordinary package includes a 172-byte character column, a 172-byte integer value column and a 216-byte integer offset column. Before specialization, the existing [frozen checks](frozen.py) change individual cells in disposable copies. An invalid final key does not change `Digit('Z')` on the dense path. Removing the offsets selects the fallback, which then rejects that invalid key. After specialization, the test identifies the two remaining columns by full payload. Redirecting the final offset to one changes Z to 0. Changing the final value to 42 changes Z to 42. Both checks also require the missing U to stay at −1.

The test checks the current hash-capable library automatically as a separate fixture. Use `--hash-library PATH` to supply a copy of the reviewed source. The test checks its module pin and runs the full service fixtures with that library when provided. It checks whether the compiler can discard both the scan and hash paths for this dense alphabet. See [the tariffs](../DictionaryExamples/README.md) for a populated hash table.

## Observed package shape

With the original linear fallback, the selected decoder has five ordinary bodies. After specialization, Digit stays at 18 activities, FrozenGetOr stays at 10, FrozenFind shrinks from 43 to 25 and Positions shrinks from 9 to 7. The 16-activity Loop0 body, its call and the 172-byte key payload disappear. The value and offset bytes are unchanged.

| Selected entries | Mode | Activities | Column bytes | JSON bytes | Compact bytes |
| --- | --- | ---: | ---: | ---: | ---: |
| Digit | Ordinary | 96 | 560 | 18,976 | 1,638 |
| Digit | Specialized | 60 | 388 | 12,130 | 1,137 |
| Digit + SymbolAt | Ordinary | 104 | 560 | 21,069 | 1,830 |
| Digit + SymbolAt | Specialized | 70 | 560 | 14,961 | 1,551 |
| SymbolAt | Ordinary | 17 | 560 | 4,875 | 995 |
| SymbolAt | Specialized | 11 | 172 | 3,007 | 518 |

With the additional hash fallback, the ordinary Digit package has 154 activities including two guarded loop calls. Both versions specialize to the same 60 activities. The four-body artifact has SHA-256 `ff33dbc0987507117eee4c9f143d0e3b348e0e0e645352be61da927164c51405`. These are observations of these exact packages. Generated names and serialized sizes may change in other builds.
