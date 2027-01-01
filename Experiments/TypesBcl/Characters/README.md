# Character operations in Give

The primitive compiler uses Unicode scalar positions for single string indices. For `"A🎸e\u0301"`, index 1 reads the guitar, `^1` reads the combining accent and `^0` fails with Bounds. There are four scalars and five UTF-16 units. Use `CodePointCount` as the bound of an indexed traversal. `Length` still measures UTF-16 units.

[Characters.gv](Characters.gv) supplies ordinary Give functions in `Give.Characters`.

| Function | Rule |
| --- | --- |
| `ToUpperAscii`, `ToLowerAscii` | Change only ASCII letters. Preserve every other scalar. |
| `IsAsciiWhiteSpace` | Space or U+0009 through U+000D. |
| `IsWhiteSpace` | The Unicode White_Space set. U+200B and U+FEFF are excluded. |
| `AsciiDigitValue` | ASCII 0–9 map to 0–9 and A–Z or a–z to 10–35. Return −1 otherwise. A caller choosing a radix checks both bounds. |

For a single pass, add [Search.gv](Search.gv) to the source package. `Give.Characters.IndexOf(input, needle)` returns the zero-based position of the first matching Unicode scalar or −1. `Contains` returns a Boolean. Neither normalizes text. In `"A🎸!"`, the exclamation mark is at position 2. Each helper stops at the first match and skips the remaining characters. The [older indexed example](../../../examples/text/Search.gv) illustrates bracket syntax for a small alphabet. Repeated indexing can rescan prefixes.

```sh
out=$(mktemp -d)
./give package Experiments/TypesBcl/Characters/Characters.gv Experiments/TypesBcl/Characters/Search.gv > "$out/search.json"
printf '%s\n' '{"id":"a","entry":"Give.Characters.IndexOf","args":["🎸!suffix","!"]}' | ./give serve "$out/search.json" --iteration-limit 2
```

The [FastId caller](../../../examples/fastid/library/Parse.gv) uses direct digit arithmetic to avoid a second loop for every character. Only that caller knows the Crockford aliases or the excluded letter U.

Run `python3 -B Experiments/TypesBcl/Characters/check.py` from the checkout root. The checks compare ASCII, non-ASCII spaces, alternate alphabets, a supplementary symbol and the largest scalar with Python's Unicode categories and ASCII rules. See the [indexing checks](../../ExpressionChecks/Ranges.md) for bounds, demand and editor behavior.

## Classify Unicode scalars

Use [Scalars.gv](Scalars.gv) to check integer input with
`IsUnicodeScalar`, `IsHighSurrogate` and `IsLowSurrogate`. For a
`char`, `IsSupplementary` identifies scalars occupying two UTF-16 units
and `IsControl` tests Unicode category Cc. `IsAsciiLetter`, `IsAsciiDigit`
and `IsAsciiHexDigit` keep a protocol's alphabet explicit.

Add [Categories.gv](Categories.gv) and [ClassRanges.gv](ClassRanges.gv)
for Unicode 17.0.0. `IsLetter` and `IsMark` test category groups L and M.
`IsDecimalDigit` tests Nd. `DecimalDigitValue` returns 0 through 9 or
−1 for a nondecimal scalar. For example, `'٥'` has decimal value 5
and fails `IsAsciiDigit`. The superscript `'²'` has no decimal value.
These predicates do not normalize the text or change identifier rules.

```give
var digits = 0;
foreach (var symbol in text) {
    if (IsDecimalDigit(symbol)) { digits++; }
}
```

The immutable range table uses three bytes per change. Each entry
stores a starting code point and a two-bit class. Adjacent decimal
alphabets each have their own start. A lookup uses binary search.
The [generator](generate_ranges.py) reads Python's `unicodedata` and
checks the Unicode version. With version 17.0.0, run
`python3 -IB Experiments/TypesBcl/Characters/generate_ranges.py --check`
to compare the complete table. Omit `--check` to print the Give source.
See the [Unicode license](../../ConsolePortable/Unicode-LICENSE.txt).

After building the Release library and request host, run
`python3 -B Experiments/TypesBcl/unicode_ranges_check.py` with the same
Unicode version. The [range checks](../unicode_ranges_check.py) compare
every table assignment with Python and exercise the Give reader on both
sides of every transition and on every decimal digit. The
[application checks](../ScalarText/README.md#check-both-callers) only
require Python 3.9 or later.
