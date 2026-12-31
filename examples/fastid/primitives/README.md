# FastId with numeric indexing and Unicode characters

This is a second implementation for the Give compiler with primitive support. The [original library](../README.md) remains runnable on the previous preview. Both implementations use the same [service adapter](../Api.gv), [inspection client](../Inspect.gv), [numeric client](../Bits.gv) and C# reference. Compile one implementation at a time because both own the same namespace.

## What got simpler

The [original shuffle](../Codec.gv) isolated a bit with a logical shift and mask, shifted it again, then combined it with the partial result. The [new shuffle](Codec.gv) expresses the transpose directly.

```gv
public long Shuffle(long value) {
    var result = 0L;
    for (var i = 0; i < 64; i++) {
        result[(i % 8) * 8 + i / 8] = value[i];
    }
    return result;
}
```

The right side has type `bit`. Bit zero is the low bit and bit 63 is the sign bit. Reading a negative ID this way preserves its entire bit pattern. A checked cast from `-1L` to `ulong` would overflow. The ID remains a signed `long` at the public boundary.

[Parsing](Parse.gv) now says `c == 'O'` and `c == 'I' || c == 'L'`. The old code used 79, 73 and 76. Unsigned magnitude accumulation makes the two decimal limits explicit. The extra negative magnitude still needs a special case before conversion. [Generation](Generation.gv) uses a named `uint` mask and a 64-bit literal for the timestamp limit. The byte reader still takes the same number of lines.

### First side-by-side run

These results come from a development build of the primitive compiler. Both sides used that same compiler. Count nonblank source lines excluding whole-line comments, including braces. Exclude the unchanged clients. Inlining the old private number result and folding small helpers into their single callers account for part of the reduction.

| Measure | Original | Primitive rewrite |
| --- | ---: | ---: |
| Codec | 25 | 20 |
| Parse | 89 | 81 |
| Generation | 23 | 23 |
| Total library lines | 137 | 124 |
| Full package activity slots | 666 | 707 |
| Full package compact bytes | 6,470 | 6,557 |
| Two record routes compact bytes | 5,140 | 5,219 |

Source shrank by 9.5%. The full compact model grew by 1.3%. The new graph includes 59 checked casts, of which 38 turn literal integers into characters. Inspect these before deciding whether to fold typed literals. A graph count cannot tell us how many activities run on any input or how fast they execute.

### Where Give still adds work

1. **Parsing.** Signs, whitespace, trailing NULs, overflow and the signed minimum still need handwritten code. A reusable invariant `TryParseInt64` with an explicit policy would let FastId focus on choosing decimal or Base32. Preserve the C# behavior for ambiguous `"80"`. It parses as eighty or decodes as two according to the caller's choice.
2. **Early exits.** Returning `TryDecode(input)` directly at a bad digit inside the decimal loop produced `GV2044` because that loop can return only a scalar. The rewrite still carries a validity flag, breaks, then returns the record after the loop.
3. **Characters and lookup.** `CodePointAt` returns an integer, so the source needs a cast to get a character. The decimal grammar accepts only ASCII. Decoding the Base32 text uses scalar positions, while the C# input length check deliberately measures UTF-16 units. A shared character lookup and ASCII case conversion would remove several casts and manual alphabet offsets. A trial loop over all 32 letters made `Migration.DecodeId("Z")` consume 97 visits, up from 65. The direct mapping keeps the original 65.
4. **Binary operations.** [Read64LE](../../../Experiments/TypesBcl/Binary/Endian.gv) works in the [multi-namespace variant](../../../Experiments/FastId/Binary.gv). The self-contained library still implements the eight-byte read to preserve the same single-module distribution. A shared dependency should work as naturally for a packed library as for an application.
5. **Deployment.** In the first run, the original shuffle passed numeric eligibility. The new one hit `GV3010` at `BitAt` in its loop. Keep the original deployment available until the typed index read and update pass the same checked, JIT, AOT and Wasm cases. This comparison makes no speed claim.

## After the first trial

At `06dd7be`, both versions passed the same reference cases. Encoding small typed literals directly removed all 38 conversions from constant integers to characters. The complete implementation used 660 activities and the typed service used 526, compared with 666 and 533 in the original. This second version stays in place for comparison.

[The third version](../library/README.md) uses scalar text indexing, early returns of records from loops, and separate [integer parsing](../../../Experiments/TypesBcl/Parsing/README.md), [character](../../../Experiments/TypesBcl/Characters/README.md) and [binary](../../../Experiments/TypesBcl/Binary/README.md) functions. It contains 84 nonblank application lines excluding shared code.

## Deploy the shuffle

[The numeric target](../../../Experiments/NumericHost/#givenumericv2) accepts the indexed loop. The original keeps `give.numeric.v1`. The rewrite reports `give.numeric.v2` with explicit `BitAt` and `WithBit` checks in the loop. Both take and return signed `long` IDs. Run `python3 -B Experiments/NumericHost/check.py --aot` for a self-contained comparison over 4,228 inputs per version, including every single set or cleared bit and signed limits. This deploys the shuffle alone. Parsing, formatting and typed service replies still use the portable model.

## Reproduce

From the repository root use Python 3.10+, .NET 10, Node and the adjacent Incursa.Types Git checkout described in the [original comparison](../README.md#reproduce-the-comparison). Use a Give checkout that supports primitive packages, typed record entries and their model profiles.

```sh
python3 -B Experiments/FastId/rewrite.py
```

Add `--deploy` to execute both shuffles on the 388 reference values through checked .NET, JIT, Native AOT and standalone Wasm. Pass `--compiler /path/to/other/give/checkout` to build both sides with another compiler checkout and its matching runtime, model tool and JS reader. Use `--types /path/to/types` for a different location of the pinned C# source.

[The replay](../../../Experiments/FastId/rewrite.py) builds the C# reference once. For each Give implementation, it restores both packages through readable and compact models and checks byte identity. It compares 4,609 full-service replies, 3,096 typed parse replies and 3,231 pinned-client replies per execution mode, including invalid inputs. These sets overlap. A linked client also checks 388 values per JS mode. The final report separates numeric eligibility from execution correctness.
