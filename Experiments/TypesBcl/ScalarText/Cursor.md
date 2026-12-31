# Walk text and keep source spans

[FirstField.gv](checks/FirstField.gv) measures the first delimited field
in UTF-16 units so an editor can select it. Two consecutive bars are an
escaped bar. In `🎸||A|rest`, the first field occupies four scalar positions
and five UTF-16 units. The single bar ends it.

The scan uses a [bounded cursor loop](../../DeveloperPreview/Language.md#advance-a-cursor).
`Length(line)` is a cheap upper bound in UTF-16 units. `AtEnd` checks
whether the scalar position has reached the actual end. A doubled bar
advances the position by two. Reading an ordinary scalar advances it by
one even when that scalar occupies two UTF-16 units.

[Cursor.gv](Cursor.gv) is a pure Give library. A cursor holds the source
and a scalar position. A span holds the source and two scalar boundaries.
Both values are immutable. Saving a position before advancing gives you a
bookmark in the original text.

```give
var start = StartCursor("A🎸e\u0301");
var afterA = Advance(start, 1);
var read = ReadChar(afterA);
var span = SpanTo(afterA, read.next.position);
```

`read.symbol` is the guitar. The span starts at UTF-16 offset 1, covers
two units, and ends at scalar position 2. The combining mark after the
letter e has its own scalar position. CR and LF each count once.

| Call | Contract |
| --- | --- |
| `StartCursor(source)` or `TextCursor(source, position)` | Start at zero or at any valid scalar boundary, including the end. |
| `AtEnd(cursor)` | True exactly at the end. It also works for empty input. |
| `PeekChar(cursor)`, `ReadChar(cursor)` | Peek returns the current character. Read returns a `TextRead` with `symbol` and `next`. Both require a character. |
| `Advance(cursor, count)` | Move by zero or more scalars without going past the end. The original cursor stays valid. |
| `Utf16Position(cursor)` | Count UTF-16 units from the start. |
| `SpanTo(cursor, limit)`, `TextSpan(source, first, limit)` | Use absolute scalar endpoints. Require `0 <= first <= limit <= CodePointCount(source)`. |
| `Utf16Start(span)`, `Utf16Length(span)` | Measure the start and length in editor units. |
| `SpanText(span)` | Return the selected text, excluding the upper endpoint. |

Invalid cursor and span calls fail with `Contract`. Raw indexing and slicing
still use `Bounds`. The host validates the entire input string before calling
Give, even for an early exit. It rejects malformed UTF-16. There is no implicit
normalization or grapheme segmentation.

## Try the caller

From this checkout with the .NET 10 SDK, test the editable library and
pass the first line as a JSON string. Expect six passing cases and `"5"`.

```sh
t=Experiments/TypesBcl/ScalarText
./give test --component FirstField.main --source "$t/Cursor.gv" "$t/checks/FirstField.gv"
printf '"🎸||A|rest"\n' | ./give run --component FirstField.main --source "$t/Cursor.gv" "$t/checks/FirstField.gv" -
```

See [component inputs and limits](../../ArrayChecks/Components.md#run-and-test-a-function-from-the-checkout)
for other argument types. To compare the retained application with a pinned
library, use the lower-level request host.

```sh
dotnet build Experiments/Library -c Release -m:1 -nr:false
dotnet build Experiments/RequestHost -c Release -m:1 -nr:false
t=Experiments/TypesBcl/ScalarText
host=Experiments/RequestHost/bin/Release/net10.0/RequestHost.dll
lib=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
work=$(mktemp -d)
dotnet "$lib" pack Give.Text "$t/Cursor.gv" > "$work/text.json"
pin=$(shasum -a 256 "$work/text.json" | cut -d' ' -f1)
dotnet "$lib" package --module "$work/text.json" "$pin" --entry FirstField.main "$t/checks/FirstField.gv" > "$work/fields.json"
printf '%s\n' '{"id":"1","entry":"FirstField.main","args":["🎸||A|rest"]}' | dotnet "$host" --serve "$work/fields.json" --checked
python3 -B "$t/cursor_check.py"
```

Expect `"value":"5"` and no calls. The [checks](cursor_check.py) compare
the package built directly from source with the pin, then exercise both
the retained and linked paths. The loop has a finite upper bound. Each
visit consumes at least one scalar or stops, including at a doubled bar.
A host can set a smaller visit budget. Exhaustion reports `IterationLimit`
without returning a prefix.

## What gets reused

The [managed](../../MapExecution/ScalarRunner.Text.cs) and
[JavaScript](../../PipelineJS/scalar.js) evaluators track the position of the
last read and save one UTF-16 offset every 64 scalars. They keep at most
four indexed strings per invocation. Reading a prefix leaves the rest of the
index unbuilt. A request for the total scalar count fills the index. Random
access within a visited prefix starts at a nearby checkpoint.

For `Length(source[first..limit])`, if every consumer of the range is
`Length`, the evaluator can subtract the two offsets. It still checks both
boundaries. Returning the substring or passing it to another function keeps
the ordinary value. Managed trace and metered execution retain the substring
and its original data charges. See the [direct checks](../../ScalarActivationChecks/TextIndexChecks.cs)
and [JavaScript checks](../../PipelineJS/text-ranges.cjs).

A stored cursor or span keeps the source alive. Keep only the extracted
text when a small selection should outlive a large input. See also
[encoded offsets](Units.md) for UTF-8 and UTF-16 conversions.

## Build a log with ordinary addition

[FieldLog.gv](../../../examples/text/FieldLog.gv) records the UTF-16 offset
and text of each non-space character. The code keeps the original line and
builds a second string. It needs no batching or mutable builder.

```give
var offset = Length(line[..first]);
log = log + '[' + FormatInt(offset) + "] " + line[first..index] + '\n';
```

```sh
./give test examples/text/FieldLog.gv
printf '"a📐 b"\n' | ./give run --component FieldLog.main examples/text/FieldLog.gv -
```

Read the second result as a JSON string. After decoding it, you get three
lines. The ruler occupies two UTF-16 units and the space occupies one.

```text
[0] a
[1] 📐
[4] b
```

The managed evaluator can join immutable pieces. It copies at most 32
UTF-16 units into a short suffix per addition. A long prefix stays
available to other readers. Asking for the final length alone can avoid
copying the characters entirely. A consumer that needs them, such as the
terminal, gets a normal string. This works best when each visit appends
and the caller reads the complete output at the end. Reading every
growing prefix can still cost much more.

The [construction checks](../../ScalarActivationChecks/TextBuildChecks.cs)
exercise an input of 16,384 scalars. Its output needed 61,440 joins,
1,074,451 units of short fragment copying and a single final copy of
120,310 units. These counts cover joins and the final string. Slicing and
formatting have separate costs. The JavaScript evaluator checks the
combined length and leaves the representation to its host.

Each addition still checks the 1,048,576-unit text limit. A demanded
over-limit expression fails with `InvalidValue`, even inside `Length`.
Recording, work metering and host callbacks keep their original observable
values. The managed optimization requires an eligible execution session.
It does not change any saved plan.
