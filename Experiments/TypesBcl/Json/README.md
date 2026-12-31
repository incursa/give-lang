# Read and write JSON strings in Give

A scanner sends a quoted label. It might send a bicycle as a single
character or as two escapes, `\uD83D\uDEB2`. [LabelLine](LabelLine.gv)
accepts either spelling, then writes the label with a 16-digit parcel ID.
The code for reading, quoting and formatting is in Give.

## Try a label

From the checkout root with the .NET 10 SDK, pack both source files
for [Give.Radix](../Radix/README.md) and test the caller.

```sh
lib=Experiments/TypesBcl
work=$(mktemp -d)
./give pack Give.Radix "$lib/Radix/Radix.gv" "$lib/Radix/Hex.gv" > "$work/numbers.json"
numbers=$(shasum -a 256 "$work/numbers.json" | cut -d' ' -f1)
./give pack --module "$work/numbers.json" "$numbers" Give.Json "$lib/Json/JsonStrings.gv" > "$work/strings.json"
strings=$(shasum -a 256 "$work/strings.json" | cut -d' ' -f1)
./give test --component LabelLine.main --module "$work/numbers.json" "$numbers" --module "$work/strings.json" "$strings" "$lib/Json/LabelLine.gv"
```

All [16 cases](LabelLine.gv.tests.json) should pass. To inspect a single
token, send it to `TryParseString`. The outside quotes belong to the
component command. The inside quotes are part of the scanner input.

```sh
printf '%s\n' '"\"west \\uD83D\\uDEB2\""' | ./give run --component Give.Json.TryParseString --module "$work/numbers.json" "$numbers" "$lib/Json/JsonStrings.gv" -
printf '%s\n' '"\"west \\uD83D\""' | ./give run --component Give.Json.TryParseString --module "$work/numbers.json" "$numbers" "$lib/Json/JsonStrings.gv" -
```

The first record has `ok = true` and the value `west 🚲`. The second
has `ok = false`, an empty value and `error = 6`. That's the backslash
of the unpaired high surrogate. The opening quote is at position zero.

## Write a line

[LabelLine.Label](LabelLine.gv) calls `FormatHexUInt64(id, 16)` and
`Quote(text)`. The sample entry fixes the ID at 42 and requires a valid
token before writing anything.

```sh
printf '%s\n' '"\"west\""' | ./give run --component LabelLine.main --module "$work/numbers.json" "$numbers" --module "$work/strings.json" "$strings" "$lib/Json/LabelLine.gv" -
```

The returned string contains `{"id":"000000000000002a","label":"west"}`.
The terminal quotes that result for transport. A Give caller uses the
string directly.

## Give.Json reference

[JsonStrings.gv](JsonStrings.gv) handles one JSON string token. It
doesn't parse objects, numbers or arrays. All positions count Unicode
scalars. Use the [text cursor](../ScalarText/Cursor.md) for UTF-16
document offsets.

| Function | Behavior |
| --- | --- |
| `Escape(string text)` | Escape quotes, backslashes and U+0000 through U+001F. Keep other scalars, including supplementary characters. Omit the outer quotes. |
| `Quote(string text)` | Add the outer quotes around the escaped content. |
| `ReadEscape(string source, int start)` | Start at a backslash. On success an `EscapeRead` holds `ok`, one `symbol` and a `width` of 2, 6 or 12. An invalid start, truncated escape, invalid digit or unmatched surrogate gives `ok = false`, a zero character and width zero. |
| `TryParseString(string source)` | Read exactly one quoted string, with no leading or trailing data. On success a `ParsedString` holds `ok = true`, `value` and `error = -1`. On failure `value` is empty and `error` is the first bad scalar, the start of the malformed escape, or the end position for a missing closing quote. |

The [tests](../json_check.py) compare strings with Python's JSON writer,
check UTF-16 pairs and malformed inputs, compare editable and pinned
plans, then exercise exact iteration limits. A host limit stops the
call. An invalid token is an ordinary `ParsedString` result, which the
sample converts to `Contract`.
