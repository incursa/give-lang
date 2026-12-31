# Checked parsing in Give

[Integers.gv](Integers.gv) and [Scalars.gv](Scalars.gv) are ordinary Give v3 source units in `Incursa.Parsing`. Use either or both. From the checkout root run the following with Python 3 and the .NET 10 SDK.

```sh
python3 -B Experiments/TypesBcl/Parsing/check.py
d=$(mktemp -d)
./give package --record-entry Incursa.Parsing.TryParseInt64 Experiments/TypesBcl/Parsing/Integers.gv > "$d/parse.json"
printf '%s\n' '{"id":"1","entry":"Incursa.Parsing.TryParseInt64","args":["-9223372036854775808"]}' | ./give serve "$d/parse.json"
```

A Give consumer can use `import Incursa.Parsing;`, then `var n = TryParseInt64(input);`. Test `n.ok` before using `n.value`. Each parser returns a typed record such as `ParsedInt64 { bool ok; long value; }`. Malformed and out-of-range text produce `ok=false` and the type's default value (empty bytes for Hex, U+0000 for Char). Zero and empty bytes can be valid. The host encodes integer and bit values as decimal strings, bytes as base64, and bool as a JSON Boolean. Invalid transport, null, cancellation, quotas and runtime value limits remain distinct host or evaluation failures. The integer parser visits Unicode scalars directly. The hex parser observes one checked decode into owned bytes. Neither parser needs a temporary UTF-8 input buffer.

## Format an owned value

[Format.gv](Format.gv) supplies the inverse spellings. `FormatInt8`, `FormatUInt8` and the other widths through `FormatUInt64` produce one invariant decimal form without separators, extra zeros or padding. Even the signed minimum passes through its corresponding strict parser. `FormatBit` returns `"0"` or `"1"`. `FormatBool` returns lowercase `"true"` or `"false"`. `FormatChar` preserves exactly one Unicode scalar, including U+0000. `FormatHex` writes two lowercase hex digits per byte.

See [the two-library example](../Binary/README.md#keep-the-same-identifier-across-two-systems) for a checked reader and writer using the same decimal spelling. Run `python3 -B Experiments/TypesBcl/typed.py` for format and bit-preservation checks.

## Policy by type

| Functions or family | Policy and status |
| --- | --- |
| `TryParseInt8`, `TryParseUInt8` and corresponding 16, 32, 64 | Implemented. Invariant decimal with the grammar below. Results use sbyte/byte, short/ushort, int/uint and long/ulong respectively. |
| Same eight names with `Strict` appended | Implemented. Canonical decimal only. Exactly `0` or nonzero-leading ASCII digits, optionally preceded by minus for a signed nonzero result. No plus, leading zeros, negative zero or padding. |
| `TryParseBit`, `TryParseBool` | Implemented. Exact `0` or `1` for bit, exact lowercase `true` or `false` for bool. No numeric truthiness or trimming. |
| `TryParseChar` | Implemented. One Unicode scalar, including supplementary and NUL. No normalization. A combining sequence with two scalars fails. |
| `TryParseHex` | Implemented. Complete pairs of ASCII hex digits of either case, including the empty sequence. No separators or prefixes. Decodes to owned bytes. |
| Fixed decimal | Proposed. Require explicit precision and scale, optional minus, ASCII integral digits and an optional dot with fractional digits. Reject excess scale and overflow without rounding. Preserve the coefficient and scale. |
| Future floats | Proposed. Separate decimal exponent grammar, invariant decimal point, correctly rounded ties to even, preserve signed zero. Require an explicit policy for infinities, NaN, overflow and underflow before shipping. |
| Dates and durations | Keep explicit grammars per domain. See [calendar and duration subset](../README.md) for existing year, month and tick limits. Avoid local time zone defaults. |
| IDs and extensions | Let the owner select parsers and fallback order. For example, FastId attempts decimal first and otherwise tries its encoded form. No alphabet, trimming or aliases from that domain enter this library. Add a typed parser with its own documented input grammar, defaults and independent cases. |

The default integer grammar permits ASCII space and U+0009 through U+000D around the number, an optional ASCII sign immediately before at least one ASCII digit, and zero or more U+0000 **after** trailing whitespace. It accepts leading zeros and unsigned `-0`. Whitespace after a NUL, exponents, grouping and non-ASCII digits fail. The shared scanner checks the next digit against the width-specific limit before multiplying. The negative signed limit has one extra unit of magnitude, and the signed 64-bit minimum has a separate conversion.

[check.py](check.py) compares 792 spellings across 20 routes. [Oracle.fsx](Oracle.fsx) calls each actual .NET integer type with `NumberStyles.Integer` and invariant culture. Strict mode also requires the formatted result to equal the source. Python checks the other four types. The suite runs checked JSON and guided execution after a byte-identical JSON → text → compact → JSON round trip. A separate pinned consumer links Int64, rejects an incorrect digest and exercises both runners with two extra long inputs.

## Compiler observations

The parsers use [exact string equality and Unicode iteration](../../DeveloperPreview/Language.md#compare-and-scan-strings). The integer scanner reads `char` items directly and stops at the first invalid scalar. The bit and character parsers index a single scalar. The Boolean parser uses the same comparison as this example.

```give
namespace Check;
public bool Same(string input) { return input == "true"; }
```

The original primitive compiler reported MS5108 on this comparison. The current compiler accepts it. Convert a package using scalar iteration and no retained recovery with `./give model characters`. The full parser package includes hex recovery and uses `./give model recovery`. Repack source modules and update their exact pins when adopting the new library sources.

The hex parser uses the same operation as this retained entry.

```give
namespace Check;
public bool Valid(string input) {
    var decoded = Attempt(Unhex(input));
    return decoded.ok != 0;
}
```

This used to fail with GV4003. Both modes now share the attempted decode, including when a caller reads both `ok` and `value`. `TryParseHex("")` succeeds with empty bytes. `TryParseHex("FFg")` reports false with empty bytes. The parser explicitly compares the integer status to zero for its Boolean result. See [HexInput](../../../examples/text/HexInput.gv) for an executable example and the [retained computation rules](../../ModelLanguage/Format.md#retained-value-recovery) for the limits of recovery.
