# Canonical integer text in Give

[Radix.gv](Radix.gv) accepts bases 2 through 36 and has no host calls.
The radix is an explicit caller contract. An invalid base fails with Contract.
The canonical alphabet is ASCII 0–9 followed by lowercase a–z.
A signed negative uses one leading minus and its magnitude. Zero is always
`0`. Leading zeros, negative zero, plus signs, whitespace, separators,
case variants and out-of-range values fail parsing. No prefixes are consumed.

| Give.Radix entry | Result |
| --- | --- |
| FormatRadixUInt64(ulong value, int radix) | Canonical text |
| FormatRadixInt64(long value, int radix) | Canonical text including the signed minimum |
| TryParseRadixUInt64(string input, int radix) | ParsedWord with bool ok and ulong value |
| TryParseRadixInt64(string input, int radix) | ParsedInteger with bool ok and long value |

Check `ok` before using the value. Failed parses return zero. The parser
rejects overlong input before iteration and checks the next digit against
the available range before multiplication. Formatting takes at most 64 steps.

[StorageKey.gv](StorageKey.gv) demonstrates a separate consumer. It accepts
exactly one spelling for each 64-bit key, for example `k-10` for ID 36.
The consumer treats a bad key as a contract failure.

From the checkout root, build the two tools and run the Python 3 checks.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/radix_check.py
```

The test compares both evaluators with a Python integer oracle, verifies
identical packages from source and a pinned module, and rejects a stale pin.

## Padded hexadecimal fields

Include [Hex.gv](Hex.gv) with Radix.gv when packing the module.
[Read a JSON string](../Json/README.md) gives the commands and uses the
same routines to decode escapes and to label a parcel.

| Function | Result |
| --- | --- |
| `HexValue(char symbol)` | Values 0 through 15 for ASCII digits and A through F in either case. Other characters give −1. |
| `ReadHexWord(string text, int start, int width)` | Read exactly 1 to 16 digits at a zero-based scalar position. Leading zeroes and mixed case are valid. A bad digit or a missing position gives `ParsedHexWord(false, 0UL)`. Digits outside the field are ignored. |
| `FormatHexUInt64(ulong word, int minimum)` | Lowercase hexadecimal with at least the requested number of digits. A minimum of zero still gives one digit for zero. No high digits are lost. |

A width outside 1 through 16 or a minimum outside 0 through 16 fails
with `Contract`. The canonical parsers in Radix.gv still reject leading
zeroes in multi-digit values and still use lowercase only.
