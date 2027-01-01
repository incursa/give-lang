# FastId in Give

The [frozen dictionary](frozen/README.md) adds a direct lookup with no runtime key loop for this alphabet. The [dictionary variant](dictionary/README.md) builds a decoder from one shared encoder alphabet. Compare its emitted program and lookup visits with the [positional array](array/README.md). Both reuse the same service ports and pinned C# cases.

Enter `2` and watch what happens when an encoded ID looks like an ordinary number.

```text
ID 2, encoded 80, TryParse 80, TryDecode 2
```

An 8×8 bit transpose moves the set bit in 2 from position 1 to position 8. The resulting 256 is `80` in Crockford Base32. The C# library tries decimal first, so it reads that text as eighty. Its JSON converter also writes `"80"` and reads the value 80 back. Decimal input and Base32 overlap. The string alone cannot tell us which convention the sender used.

[TryParse](Parse.gv) preserves that behavior. **TryDecode** is a separate Give entry for fields known to contain encoded IDs. It skips the decimal attempt. Neither parser changes the original .NET library. Try `42` for a spelling with a letter, then `256` for another ambiguous one.

For the follow-up using `char`, unsigned arithmetic and indexed bits, see the [primitive rewrite and comparison](primitives/README.md). The [single-pass decoder comparison](library/README.md#single-pass-decoders) uses the latest character loops, with a runnable example and a direct comparison against C#. The commands here use the original implementation.

## Play in VS Code

In the [Give 101 workspace](../learn/Give%20101.code-workspace), use **⌘O** to open `tmp/Give101/FastId.gv`. Choose **Give: Run Give** and enter `2`. Follow `Encode` and `Shuffle` with **F12**. In `main`, change `TryParse(code)` to `TryDecode(code)`, save and run again. Both values now read 2. Undo, save, then run `./give test tmp/Give101/FastId.gv` from the repository root.

If the file is missing, create it with the following command. Use a fresh folder to keep any previous edits.

```sh
python3 -B Experiments/FastId/compare.py --playground tmp/Give101
```

This builds an editable single-file copy of [Inspect](Inspect.gv), [Codec](Codec.gv) and [Parse](Parse.gv) and runs seven saved examples. It needs the Give checkout, Python 3.10+ and .NET 10. The original library files have no project sidecars. To navigate between them, open Codec, Parse, [Generation](Generation.gv) and [Api](Api.gv), then use **Give: Bind Open Package** on those four files.

## Run the library

From the checkout root, compile once and send three requests. The replies carry the request ID, value, failure and any host calls. The expected values are `80`, `80:8004000000` and `2:80`. Lookup prints the parsed number followed by its display spelling.

```sh
d=examples/fastid
mkdir -p tmp
./give package "$d/Codec.gv" "$d/Parse.gv" "$d/Generation.gv" "$d/Api.gv" >tmp/fastid.json
./give serve tmp/fastid.json --checked <<'REQUESTS'
{"id":"encode","entry":"Incursa.Ids.Encode","args":["2"]}
{"id":"auto","entry":"Migration.Lookup","args":["80"]}
{"id":"encoded","entry":"Migration.DecodeId","args":["80"]}
REQUESTS
```

## Keep the parse result typed

Choose the two application functions explicitly. Each returns a `ParsedId` with a Boolean `ok`, a signed 64-bit `value` and the display string `encoded`. This also preserves embedded newlines and distinguishes an invalid spelling from the number zero.

```sh
d=examples/fastid
mkdir -p tmp
./give package --record-entry Incursa.Ids.TryParse --record-entry Incursa.Ids.TryDecode \
    "$d/Codec.gv" "$d/Parse.gv" "$d/Generation.gv" >tmp/typed-ids.json
./give serve tmp/typed-ids.json --checked <<'REQUESTS'
{"id":"decimal","entry":"Incursa.Ids.TryParse","args":["80"]}
{"id":"encoded","entry":"Incursa.Ids.TryDecode","args":["80"]}
{"id":"invalid","entry":"Incursa.Ids.TryParse","args":["_"]}
REQUESTS
```

Look under `value.fields` in each reply. The first two give `{ "ok": true, "value": "80", "encoded": "8004000000" }` and `{ "ok": true, "value": "2", "encoded": "80" }`. The third gives `ok: false` and no service failure. The [service guide](../../Experiments/RequestHost/#publish-a-record-from-a-retained-entry) explains ownership, complete demand and size limits.

## What the translation covers

The reference is Samuel McAravey's Apache-2.0 licensed `Incursa.Types/FastId.cs` at revision `d6ce1c8392aa76149374b08d9cdb97c66d5f2084`. This is a Give adaptation of the deterministic parts. The comparison compiles the unmodified C# file and its numeric interfaces from Git in a temporary directory.

| Operation | Give and host responsibilities |
| --- | --- |
| Encode and decode | Give preserves all 64 bits with signed `long`, logical shifts and masks. The transpose is its own inverse. The parser checks the high five bits before a shift, accepts the O/I/L aliases, rejects U and preserves uppercase display spelling. |
| Decimal input | Invariant signs and whitespace, trailing NULs and checked bounds. Accumulating negative digits makes the minimum signed value representable. The C# decimal attempt precedes the 13 UTF-16 unit limit on encoded input. |
| Generation | The caller supplies whole seconds from 2025-01-01 UTC and entropy. Give combines the high 34 and low 30 bits. The clock and randomness stay outside Give. |
| Deterministic migration | Give accepts the 16 bytes in `Guid.ToByteArray()` order or a 32-byte SHA-256 digest of a nonempty UTF-8 string. The host validates and hashes the original string. Give reads little-endian words, combines GUID halves, constrains the timestamp inclusively and packs the result. |
| Boundaries | Scalar routes retain their original signatures. Explicit record routes publish the whole parse result. Invalid byte sizes and out-of-range seconds fail the contract. The host accepts non-null strings within its input limits. Framework converters and .NET interfaces remain in C#. |

## Where Give added work

| Task | What the port had to do | Improvement to try |
| --- | --- | --- |
| Parse a signed decimal | [ReadDecimal](Parse.gv) implements signs, trailing whitespace, NUL handling and overflow. Give's `ParseInt` produces a 32-bit value. Widening after parsing loses valid inputs. | A reusable 64-bit try-parse operation with an explicit input policy. Keep .NET compatibility choices in the library. |
| Read and write characters | [Digit](Parse.gv) uses 79 for O, 73 for I and 76 for L. [Base32](Codec.gv) converts an indexed code point back to a string for each digit. | Character literals with an explicit Unicode scalar meaning, ASCII helpers and a reusable lookup table. Keep byte, UTF-16 and scalar indexing distinct. |
| Read a binary word | [ReadLittleEndian](Generation.gv) widens, shifts and combines eight bytes by hand. | A checked endian-aware read on bytes and views. Test both the high bit and short inputs. |
| Return a typed result | A linked `public ParsedId main(string input) { return TryParse(input); }` can publish the record. The original [Api.gv](Api.gv) formatted the result for a scalar route and lost its field types. | `--record-entry Incursa.Ids.TryParse` now preserves the declared fields. Imported pinned modules still need an application caller. |
| Run the library in the editor | The editor can bind open package files, but the Run command for the lesson needs a generated single-file copy. | Run an explicitly selected caller against its bound library and preserve navigation to the actual definitions. |

The [binary library](../../Experiments/TypesBcl/Binary/README.md) now provides checked reads on owned bytes and a validated bit value. The [second implementation](../../Experiments/FastId/Binary.gv) replaces both GUID reads and the digest read with `Read64LE`. [Transpose](../../Experiments/TypesBcl/Binary/Flags.gv) reads and writes one bit at a time. The original port stays self-contained for module and deployment comparisons.

The bit shuffle, branching, multi-variable loops and record projections needed no changes to the computation model. The numeric deployment limit is a separate issue. A successful test of the bit shuffle alone says nothing about end-to-end parsing speed.

## Reproduce the comparison

Use Node.js and an adjacent `types` Git checkout containing the reference revision, or pass `--types /path/to/types`. The playground above is independent of both.

```sh
python3 -B Experiments/FastId/compare.py
```

[Oracle.cs](../../Experiments/FastId/Oracle.cs) generates the expected data, including signed extremes, every bit and its complement, seeded values, invalid spellings, Unicode whitespace, timestamp endpoints and malformed byte lengths. Clock-free composition uses the documented bit layout. GUID and string cases call the original C# migration methods directly. The test checks all replies by ID, including faults, on a restored model in checked and four-worker guided execution. It also builds a pinned module for a separate consumer and tests the linked and playground plans in the independent JavaScript reader.

The first run reproduced 4,609 service cases per mode and 3,231 pinned client cases per mode. The model preserved all 121,321 JSON bytes through a 28,155-byte listing and a 6,470-byte compact file. Of 388 deliberately edge-heavy values, 52 changed on a decimal-first round trip. All 388 decoded exactly when identified as encoded. The binary library variants matched the same C# expectations for 573 shuffle, GUID and digest cases per mode. These counts describe this test set only.

Add `--deploy` to check [Bits.gv](Bits.gv) on the checked host, .NET JIT, WebAssembly and Native AOT. On Apple Silicon with Homebrew .NET the native linker may need `LIBRARY_PATH=/opt/homebrew/opt/openssl@3/lib:/opt/homebrew/opt/brotli/lib` for that command. The [numeric target](../../Experiments/NumericHost/README.md) accepts the bit transpose. The full inspector uses string operations and currently requires the scalar runtime. This exercise checks behavior without timing the implementations.
