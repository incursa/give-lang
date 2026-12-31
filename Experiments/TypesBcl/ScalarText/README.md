# Scalar text in Give

Build a [log of characters and offsets](Cursor.md#build-a-log-with-ordinary-addition)
with ordinary string addition, integer formatting and slicing.

Use a [cursor and a source span](Cursor.md) when one pass needs both a
scalar position and a UTF-16 editor offset. The [field reader](checks/FirstField.gv)
can step over a doubled separator and stop at the first single one.

[Positions.gv](Positions.gv) can be packed by itself as `Give.Text`. The
[Give scanner](../../SelfHosting/Lexer.gv) uses it with Unicode scalar positions.
`Utf16Width('🎸')` returns 2 and `Utf16Width('a')` returns 1.
`IndexOfCharFrom("x🎸x", 'x', 1)` returns 2, or use
`StartsWithAt("x🎸x", "🎸x", 1)` for an exact prefix test. Both searches accept a
start from zero through the scalar count. An invalid start fails with
`Contract`. At the end of the text only an empty prefix matches and
character search returns `-1`, the same as any other miss.

[Ordinal.gv](Ordinal.gv) and [Fields.gv](Fields.gv) define six functions in
**Give.Text**. Give.Text imports **Give.Characters** for its existing
[whitespace predicate](../Characters/Characters.gv) and [single-pass search](../Characters/Search.gv).
Applications such as [Labels.gv](Labels.gv) import only Give.Text. Supplying
Give.Characters to the linker does not expose its names to the application.

| Function | Result |
| --- | --- |
| StartsWith, EndsWith | Exact, case-sensitive comparison. Empty matches every input. |
| StripPrefix, StripSuffix | Remove one matching occurrence. Keep the input on mismatch or empty affix. |
| SplitFirst | Split at one char. If absent, return false, the original text and an empty suffix. A trailing separator returns true and an empty suffix. |
| TrimWhiteSpace | Remove the existing IsWhiteSpace set at either edge. Preserve interior text, U+200B, U+FEFF and U+001C. |

To search a runtime substring, add [Substring.gv](Substring.gv). See [the search examples](Substring.md). For
[UTF-8 and UTF-16 offsets](Units.md) include [Units.gv](Units.gv). For a half-open slice at those offsets add [EncodedSlices.gv](EncodedSlices.gv) and see [the boundary examples](EncodedSlices.md).
Changing the set of source files creates a new module digest. The
two-file example below keeps the original digest.

Positions are Unicode scalars. Ranges can separate a combining mark from
its base. No case folding, culture selection or normalization occurs.
For example, precomposed é differs from e followed by U+0301.

[Labels.gv](Labels.gv) is a complete caller. Its maximum counts scalars in
the original line and rejects negative values or longer lines with Contract
before any loop. It removes outer whitespace, one optional literal `tag:`
and one trailing semicolon. It splits once on `=` and trims each side.
For `tag: 🎸 = x=y;` the key is 🎸 and the value is `x=y`. Both `flag` and
`flag=` have an empty value. Only the latter reports assigned true.

Run the caller from an archive with scalar ranges, pinned module imports and .NET 10.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
lib=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
host=Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll
c=Experiments/TypesBcl/Characters
t=Experiments/TypesBcl/ScalarText
plan=$(mktemp)
dotnet "$lib" package --record-entry Labels.Parse "$c/Characters.gv" "$c/Search.gv" \
  "$t/Ordinal.gv" "$t/Fields.gv" "$t/Labels.gv" > "$plan"
printf '%s\n' '{"id":"1","entry":"Labels.Parse","args":["tag: 🎸 = x=y;","13"]}' |
  dotnet "$host" --serve "$plan" --checked
rm "$plan"
python3 -B "$t/check.py"
```

StartsWith attempts only the forward prefix range. A shorter input gives
Bounds there and returns false. EndsWith guards its lower endpoint before
slicing. SplitFirst reuses IndexOf, stopping the search at the first
separator. Returning the suffix still entails a range traversal and can
copy the remaining text. TrimWhiteSpace makes one forward pass to find
both boundaries. Each helper uses a constant number of linear passes,
with no repeated indexing loop. Host iteration quotas count explicit loop
visits. They do not limit built-in range or count work.

## Build with independent pins

Using the shell variables above, run these commands from the same directory.
The temporary files supply v3 manifests for the original character sources.
The text sources have their own manifests here.

```sh
dir=$(mktemp -d)
for unit in Characters Search; do
  cp "$c/$unit.gv" "$dir/$unit.gv"
  printf '{"schema":"give.project.v3","source":"%s.gv"}\n' "$unit" > "$dir/$unit.gv.json"
done
dotnet "$lib" pack Give.Characters "$dir/Characters.gv" "$dir/Search.gv" > "$dir/chars.json"
chars=$(shasum -a 256 "$dir/chars.json" | cut -d' ' -f1)
dotnet "$lib" pack --module "$dir/chars.json" "$chars" Give.Text \
  "$t/Ordinal.gv" "$t/Fields.gv" > "$dir/text.json"
text=$(shasum -a 256 "$dir/text.json" | cut -d' ' -f1)
dotnet "$lib" package --module "$dir/text.json" "$text" --module "$dir/chars.json" "$chars" \
  --record-entry Labels.Parse "$t/Labels.gv" > "$dir/labels.json"
printf '%s\n' '{"id":"1","entry":"Labels.Parse","args":["tag: 🎸 = x=y;","13"]}' |
  dotnet "$host" --serve "$dir/labels.json" --checked
```

The [single-input client](checks/Key.gv) also works with the scalar linker.
The command takes Give.Text as its primary module.

```sh
dotnet "$lib" link --module "$dir/chars.json" "$chars" "$dir/text.json" "$text" \
  "$t/checks/Key.gv" > "$dir/key.json"
printf '%s\n' '{"id":"1","entry":"Key.main","args":[" 🎸 = x=y;"]}' |
  dotnet "$host" --serve "$dir/key.json" --scalar Key.main --checked
```

When building an entry package, supply both modules in either order. Replacing Give.Characters
requires rebuilding Give.Text against the new pin. The demo computes pins
from the local build. When consuming published modules, use expected pins
from a trusted build instead of hashing an untrusted download.

[check.py](check.py) requires Python 3.9 or later. It checks missing and
substituted dependencies, incorrect digests, import visibility and the
[minimal import](import-repro/Import.gv). It compares both module orders
and the source build byte for byte. The source and pinned packages run
against independent scalar oracles in checked and ordinary modes. The
[additional callers](checks/Caller.gv) exercise all six helpers including
an undemanded search with a zero iteration budget. These packages require
a host that supports CodePointRange.

## Select and edit a range

Use [Spans.gv](Spans.gv) with [Units.gv](Units.gv) and the existing
`TextSpan` definitions. [Lines.gv](Lines.gv) maps between scalar positions
and zero-based line and UTF-16 column numbers.

```give
var source = "A🎸\r\nB";
var selection = SpanFromUtf16(source, 1, 2);
var start = AtLineColumn(source, 1, 0);
var edited = ReplaceSpan(selection, "!");
```

The selection covers the guitar. The second line starts at scalar position
4 and UTF-16 offset 5. The edited text is `"A!\r\nB"`. The original
selection still refers to the original text.

| Operation | Units and boundaries |
| --- | --- |
| `AtUtf16(source, offset)`, `SpanFromUtf16(source, start, length)` | All numeric inputs count UTF-16 units. Both ends must be exact scalar boundaries, even for zero length. |
| `LineNumber(point)`, `Utf16Column(point)`, `AtLineColumn(source, line, column)` | CR, LF and CRLF end a line. Both units of CRLF belong to the preceding line. Only the last line includes the end of the text. |
| `LineSpan(source, line)` | Return the line without its terminator. A final terminator leaves an empty last line. |
| `WholeText(source)`, `Subspan(span, offset, count)` | Select the whole source or a range relative to the parent, measured in scalars. |
| `ContainsPosition(span, position)`, `ContainsSpan(outer, inner)` | An absolute scalar position must be in the half-open interval. An empty inner span may sit at either endpoint. |
| `Overlaps(a, b)`, `Intersection(a, b)`, `Cover(a, b)` | Overlap requires a shared scalar. Touching spans intersect at an empty boundary. A gap fails intersection but is included in the cover. |

An invalid range, a position inside a surrogate pair or a comparison of
spans with different source text fails with `Contract`. The comparison
uses exact text equality. Keep file identity separately when two files can
have identical contents. Line lookup scans from the start. Keep the
current position when processing a sequence of fields.

## Assemble and split text

[Assembly.gv](Assembly.gv) provides `RepeatText(value, count)` and
`ReplaceChar(text, target, replacement)`. Repetition doubles a block and
adds the blocks selected by the count. A negative count fails with
`Contract`. Replacement visits each original scalar once, appends
unchanged runs together and never searches the replacement.

[Joining.gv](Joining.gv) joins a `TextSpan[]` with a separator between
successive elements. Wrap a complete string with `WholeText`. Empty
fields keep their separators. An empty array yields `""`. Use the
[record array profile](../../LanguageChecks/Modules.md#record-arrays-between-modules)
with scalar entries. Omit this file for a package with record entries.
The managed evaluator can keep the pieces until the result is needed.
The array still stores each span's source. For many fields in one large
string, scan it directly instead of storing the source in every element.

[Delimiters.gv](Delimiters.gv) uses [Fields.gv](Fields.gv),
[Substring.gv](Substring.gv), [Positions.gv](Positions.gv) and the span
definitions. `SplitFirstText` and `SplitLastText` split at one exact,
nonempty separator. A miss leaves the input in `before` and sets
`found` to false. An empty separator fails with `Contract`. The
[substring searches](Substring.md) compare scalars directly, even when
the encoded text would exceed the byte limit. For one scalar
delimiter, `FieldSpan(start, separator)` returns the range up to the
delimiter or end without copying the suffix.

## Inspect source without throwing on an invalid selection

Use [TextWindow.gv](TextWindow.gv) with [Positions.gv](Positions.gv).
`TryTextWindow(source, offset, length)` accepts a zero-based UTF-16
offset and length. It reports both endpoints as scalar positions
`first` and `limit`, along with the starting `line` and UTF-16 `column`
counted from zero. `row` excludes the line terminator. `selection` keeps
the exact spelling, even across multiple lines. CR, LF and CRLF follow
the same rules as [line positions](#select-and-edit-a-range).

```give
var part = TryTextWindow("a🎸\r\nnext", 1, 2);
```

This selects the guitar at scalar range [1, 2), line 0, column 1.
An empty selection at the end of the input is valid. A negative or
out-of-bounds extent, or either endpoint inside a surrogate pair, gives
`ok = false`, four numeric fields of −1 and two empty strings. This
includes a zero-length request that splits a pair. Check `ok` before
using the offsets. The scan stops once the selection and its starting
line are complete.

If a caller only needs the coordinates, use `TryTextLocation` with the
same arguments. It returns `ok`, `first`, `limit`, `line` and `column`
without copying either string. Its half-open scalar range
[`rowFirst`, `rowLimit`) covers the starting line without its terminator.
For the guitar above the line spans [0, 2). The CR and LF of CRLF
belong to the preceding line, even for a selection starting at the LF.
On failure all six numeric fields are −1.

```give
var site = TryTextLocation("a🎸\r\nnext", 5, 0);
```

Here `line` is 1, `column` is 0 and the line spans [4, 8). A caller
drawing an underline can read these coordinates directly. A caller
displaying the text can use `TryTextWindow`, which uses the same scan.

[DecimalDigits.gv](DecimalDigits.gv) stands alone. Use
`ParseDecimalDigits(digits, negative)` when a separate field supplies
the sign. It accepts one or more ASCII digits, including leading zeros,
and rejects embedded signs, whitespace and digit separators. For example,
`ParseDecimalDigits("2147483648", true)` returns −2,147,483,648. With
`false` it reports failure at scalar 9. On success, `stop` is the digit
count. On failure, `stop` is the first invalid or overflowing scalar,
or zero for empty input, and `value` is zero. Check `ok` to distinguish
failure from a valid zero. The [callers](checks/WindowUse.gv) expose both
operations through a separately packed library.

## Walk from a saved position

Add [Navigation.gv](Navigation.gv) to the position, unit and span definitions
with [Characters.gv](../Characters/Characters.gv) for Unicode whitespace.
The [navigation examples](checks/NavigationUse.gv) read text directly from
the supplied position. The original point stays valid.

```give
var point = AtUtf16("A🎸\r\nB", 1);
var after = AdvanceUtf8(point, 4);
var symbol = SpanText(SpanBetween(point, after));
var row = ReadLine(after);
```

The guitar takes one scalar, two UTF-16 units and four UTF-8 bytes.
The line starting at the CR is empty. `row.next` points to B, past both
characters of CRLF. Calling `RetreatUtf16(after, 2)` returns to the guitar.

| Operation | Contract |
| --- | --- |
| `CanRead(point, count)` | Test whether that many scalars remain. Zero succeeds even at the end. A negative count fails. |
| `PeekAhead(point, distance)` | Read the scalar at a nonnegative relative distance without moving. Zero reads the current scalar. The end has no character. |
| `Retreat(point, count)` | Move back by a nonnegative scalar count. Use `Advance` for the other direction. |
| `AdvanceUtf8`, `RetreatUtf8`, `AdvanceUtf16`, `RetreatUtf16` | Move by a nonnegative number of encoded bytes or UTF-16 units. The result must be an exact scalar boundary. |
| `SpanBetween(first, end)` | Select the half-open range between ordered positions in equal source text. Equal positions give an empty span. |
| `SkipWhiteSpace(point)` | Skip Unicode White_Space, including line breaks. U+FEFF remains data. |
| `SkipPrefix(point, prefix)` | Match the entire nonempty prefix at the point. On a miss the original position is returned. |
| `ReadLine(point)` | Read the remaining line as `content` and return the point after its CR, LF or CRLF as `next`. A final unterminated line ends at the end of input. |

Invalid moves, reversed ranges, an empty prefix and reading a line at
end of input fail with `Contract`. Check `AtEnd` before each read.
Every successful line read advances. A final terminator ends that line.
Use `LineSpan` for the extra empty logical line used by editor coordinates.

Encoded moves count widths along the requested path. They do not create
a UTF-8 buffer or scan prior lines to compute an absolute byte offset.
See the [log reader and writer](../Binary/checks/DeltaLog.gv) for a caller
that keeps blank lines and writes byte lengths for multilingual text.

## Check both callers

[Highlight.gv](checks/Highlight.gv) passes source to the
[Give lexer](../../SelfHosting/Lexer.gv) and prints the first diagnostic's
one-based location, line and selected spelling. [LogPacket.gv](../Binary/checks/LogPacket.gv)
reads a length-prefixed message, splits the channel from the text and
escapes embedded line breaks.

With the Release library and request host built, run
`python3 -B Experiments/TypesBcl/text_binary_check.py` from the repository
root. The [checks](../text_binary_check.py) compare source and pinned
packages, then check exact results and failures in checked and prepared
execution. They include the same repetition at a sufficient visit budget
and one visit short.
