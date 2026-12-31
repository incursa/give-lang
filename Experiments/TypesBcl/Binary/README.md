# Read and update bits in Give

Start with [Flags.gv](Flags.gv). The working library uses a validated `Bit` record and the current integer types. The [language reference](../../DeveloperPreview/Language.md#integers-bits-and-characters) describes native `bit`, unsigned types and `word[i]`. [Toggle](../../NumericHost/examples/Toggle.gv) shows the same operation on a `ulong`. The `Bit` record here remains a separate library type.

```gv
var original = BitAt32(word, position);
var marked = WithBit32(word, position, Bit(1));
var toggled = WithBit32(word, position, original.Flipped());
return original.IsSet();
```

The last line observes the original value. Give can skip both unused updates. In `Flags.WasSet`, a closure observes the value before reassignment and a check forces the updated value too. A disabled edit never reads the bit.

## Walk variable-length records

[Pages](Pages.gv) counts payload bytes tagged `1`. Each record starts with
a one-byte width including its header, followed by the tag and its payload.
A zero width ends the page immediately. A width of one or a record that runs
past the end fails `Contract`, even after a valid prefix. The function returns
the count only after reaching the end or the terminator.

Run from the checkout root. The component command accepts the raw bytes as
a base64 string. These ten bytes contain two tagged records and one to skip.

```sh
page=Experiments/TypesBcl/Binary/Pages.gv
./give test --component Pages.main "$page"
printf '"BAEICQMABQMBBw=="\n' | ./give run --component Pages.main --iteration-limit 3 "$page" -
```

Expect 11 passing cases and `"3"`. The first record contributes two bytes,
the second contributes none and the last contributes one. Try a limit of
two. The command reports that it ran out of visits before the third record
and produces no count. See [cursor rules](../../DeveloperPreview/Language.md#advance-a-cursor)
and the [generated cases](../../ArrayChecks/components.py).

## Print the fields you need

[LabelPage.gv](LabelPage.gv) reads the same page format. A label printer
expects a one-byte field count followed by a sequence of lengths and UTF-8
values. Each length occupies one byte. The program writes a placeholder,
appends values in page order, then fills in the count.

Try the sample from the checkout root. The base64 argument represents
`04 01 41 42 04 02 00 ff`. The first field contains the item name `AB`.
The second is a tracking code that the printer should display as `00ff`.

```sh
binary=Experiments/TypesBcl/Binary
./give test --component LabelPage.main --source "$binary/TextFields.gv" "$binary/LabelPage.gv"
printf '"BAFBQgQCAP8="\n' | ./give run --component LabelPage.main \
  --source "$binary/TextFields.gv" "$binary/LabelPage.gv" -
```

The tests report 13 cases in both modes. The result `"AgJBQgQwMGZm"`
represents `02 02 41 42 04 30 30 66 66`. The leading `02` counts the
fields. The following `02` and the `04` count the encoded bytes in each.
Base64 is just the terminal representation. Both Give files work with
`bytes` and `string` values.

To use a saved copy of the library in the same terminal, run

```sh
dir=$(mktemp -d)
./give pack Give.Binary "$binary/TextFields.gv" > "$dir/fields.json"
sha=$(shasum -a 256 "$dir/fields.json" | cut -d' ' -f1)
./give test --component LabelPage.main --module "$dir/fields.json" "$sha" "$binary/LabelPage.gv"
```

The [library](TextFields.gv) exposes four functions in `Give.Binary`.

| Function | Meaning |
| --- | --- |
| `Utf8Field(data, offset, size)` | Decode exactly this range as strict UTF-8. Preserve a BOM and reject a split scalar. |
| `HexField(data, offset, size)` | Write two lowercase hex digits per byte. |
| `Base64Field(data, offset, size)` | Encode just these bytes as padded standard base64. |
| `AppendShortText(prefix, value)` | Append one byte of length and up to 255 UTF-8 bytes. Earlier prefixes remain usable. |

Offsets start at zero. The first three functions take byte counts. An
empty range at the end is valid. Negative or out-of-range arguments fail
`Contract`. Malformed selected UTF-8 fails `InvalidValue`. The same bytes
in a tracking code are legal, and unknown tags skip conversion entirely.
The printer applies `Trim` only to names. More than 255 fields or a printed
value above 255 bytes fails `Contract`. The usual one MiB limit still
applies to each owned byte buffer. No partial label sheet is published.

## Run a few examples

From the checkout root with .NET 10, run the following commands.

```sh
d=Experiments/TypesBcl/Binary
mkdir -p tmp
./give package "$d/Words.gv" "$d/Endian.gv" "$d/Flags.gv" >tmp/binary.json
./give serve tmp/binary.json --checked <<'REQUESTS'
{"id":"mark","entry":"Flags.Set8","args":["0","7","1"]}
{"id":"sign","entry":"Flags.Set64","args":["0","63","1"]}
{"id":"toggle","entry":"Flags.Toggle","args":["-9223372036854775808","63"]}
{"id":"skip","entry":"Flags.WasSet","args":["0","64",false]}
{"id":"bad","entry":"Flags.Set8","args":["0","8","1"]}
{"id":"transpose","entry":"Flags.Transpose","args":["2"]}
{"id":"little","entry":"Give.Binary.Read16LE","args":["AQI=","0"]}
{"id":"big","entry":"Give.Binary.Read16BE","args":["AQI=","0"]}
REQUESTS
```

Expect `128`, `-9223372036854775808`, `0`, `false`, a `Contract` failure, `256`, `513` and `258` respectively. The last two calls read the same two bytes 01 02. The host carries bytes as Base64 and integer values as decimal strings.

## What each width means

[Words.gv](Words.gv) numbers bits from zero at the least significant end. Each update returns a value. `Bit(0)` and `Bit(1)` succeed. Other digits fail validation. Passing `true` or an unwrapped integer as the replacement to `WithBit32` fails at compile time. The `Flags.Set*` service wrappers construct a validated bit from an integer.

| Width | Bit access and updates | [Endian.gv](Endian.gv) read and write |
| --- | --- | --- |
| 8 | `int` in 0…255 | Use ordinary byte indexing and `Byte` |
| 16 | `int` in 0…65535 | `int` in 0…65535 |
| 32 | All bit patterns of signed `int` | `long` in 0…4294967295 |
| 64 | All bit patterns of signed `long` | All bit patterns of signed `long` |

`Read32BE(data, offset)` returns the unsigned magnitude of four bytes in big-endian order. `Write32BE(word)` returns four new bytes. The LE variants reverse byte order. Reads check that the full window fits before adding offsets. Invalid windows, indices and values fail the library contract when demanded. The current helpers operate on owned bytes. An invalid native index fails with `Bounds`.

## Read a word with its declared type

Add [Reinterpret.gv](Reinterpret.gv) and [TypedEndian.gv](TypedEndian.gv) alongside [Endian.gv](Endian.gv). For a single byte use `ReadInt8` or `ReadUInt8`. For 16, 32 and 64 bits choose the signedness and byte order explicitly, for example `ReadInt16BE` or `WriteUInt64LE`. Reads take owned bytes and a zero-based offset. A short window or invalid offset fails the contract before any addition. A write returns a fresh byte sequence containing one word.

A checked conversion changes the type while preserving the number. For a change of signedness that preserves **bits**, use the named library function for the destination type.

```gv
var value = -1L;
var bits = ReinterpretUInt64(value);
var bytes = WriteUInt64BE(bits);
var original = ReadInt64BE(bytes, 0);
```

Here `bits` is 18446744073709551615, `bytes` contains eight FF octets and `original` is −1. The expression `(ulong)value` would overflow if demanded. Each `Reinterpret` function sets aside the high bit, checks the remaining value in the destination type and restores that bit. This works for both directions at 8, 16, 32 and 64 bits.

## Keep the same identifier across two systems

[Storage.gv](Storage.gv) returns both interpretations of one field, together with the canonical unsigned decimal and lowercase hex. It accepts a canonical decimal key for storage. Zero yields eight zero bytes. A bad spelling yields no bytes.

```sh
d=$(mktemp -d)
b=Experiments/TypesBcl/Binary
p=Experiments/TypesBcl/Parsing
./give package --record-entry Storage.Read --entry Storage.Store \
  "$b/Endian.gv" "$b/Reinterpret.gv" "$b/TypedEndian.gv" \
  "$p/Format.gv" "$p/Integers.gv" "$b/Storage.gv" >"$d/storage.json"
./give serve "$d/storage.json" --checked <<'REQUESTS'
{"id":"key","entry":"Storage.Read","args":["//////////8=","0"]}
{"id":"bytes","entry":"Storage.Store","args":["18446744073709551615"]}
{"id":"padded","entry":"Storage.Store","args":["01"]}
REQUESTS
```

The first response includes `signed` equal to `"-1"` and `hex` equal to `"ffffffffffffffff"`. The second returns the original bytes as base64. The last returns an empty string.

Run `python3 -B Experiments/TypesBcl/typed.py` for the [typed checks](../typed.py) with Node, Python 3.10+ and .NET 10. They exercise the [formatters](../Parsing/Format.gv), the two byte orders, both model encodings, independent JS clients, separate module pins and rejection of a stale pin on either dependency.

## Schedule a pulse across counter rollover

[Pulse](Pulse.gv) takes two samples from an unsigned 64-bit clock and a
period in ticks. The samples must be less than one full turn apart. It
returns the first scheduled tick at or after the current sample, expressed
on the same clock. If the samples agree, the start is already a match.
A zero period fails with `DivisionByZero` only when the program needs the
division.

[Wrapping](Wrapping.gv) provides `WrappingAdd`, `WrappingSubtract` and
`WrappingMultiply` with the width appended to each name. Use `8` for
`byte`, `16` for `ushort`, `32` for `uint` and `64` for `ulong`. Each
returns the low bits of the mathematical answer at that width. Ordinary
Give arithmetic still checks for overflow.

From the checkout root, pack the functions once and use the same pin for
the saved tests and the linked plan.

```sh
binary=Experiments/TypesBcl/Binary
dir=$(mktemp -d)
./give pack Give.Binary "$binary/Wrapping.gv" > "$dir/words.json"
sha=$(shasum -a 256 "$dir/words.json" | cut -d' ' -f1)
./give test --component Pulse.main --module "$dir/words.json" "$sha" "$binary/Pulse.gv"
./give link "$dir/words.json" "$sha" "$binary/Pulse.gv" > "$dir/pulse.json"
printf '18446744073709551610,1,10\n5,5,0\n5,6,0\n' | ./give batch "$dir/pulse.json"
./give explain-plan "$dir/pulse.json"
```

- The first timer starts six ticks before rollover. At tick 1 the
  elapsed time is seven ticks. The next pulse is at tick 4, so the
  first row is `0,4`.
- The second row is `0,5`. It skips the division.
- The third row is `2,0`. Status 2 means division by zero. The second
  column has no result on failure.

The [lowering report](../../NumericHost/README.md#explain-the-generated-code)
lists the subtraction, multiplication and addition in `numeric.wrappingWords`.
The portable Give functions express the arithmetic with widened values
and masks. The numeric backends can use a single word operation and keep
the low bits when they recognize the complete expression.

To [check the arithmetic](wrapping.py) after building the library and numeric
host above, run `python3 -IB Experiments/TypesBcl/Binary/wrapping.py`.
It checks every pair of bytes and samples wider inputs against integer
arithmetic. Add `--metal` after building the optional [Metal host](../../MetalHost/README.md)
to compare the same plans on a device.

## Bit counts, compact words and frames

These additional files are ordinary Give libraries in the Give.Binary namespace.
The width is always specified, independent of the machine word size.

| Source | Operations and guarantees |
| --- | --- |
| [BitOperations.gv](BitOperations.gv) | Append 32 or 64 to PopCount, LeadingZeroCount, TrailingZeroCount, ReverseBits, IsPowerOfTwo or RoundUpPowerOfTwo. The two zero counts return the width on zero. Rounding maps 0 and 1 to 1 and fails with Overflow above the highest settable bit. |
| [VarInt.gv](VarInt.gv) | ReadVarUInt32 and ReadVarUInt64 decode canonical unsigned LEB128. ReadVarInt32 and ReadVarInt64 apply ZigZag to decode signed values. Corresponding Write functions return fresh bytes. ZigZag32, ZigZag64, UnZigZag32 and UnZigZag64 cover both signed minima. |
| [Frames.gv](Frames.gv) | ReadVarFrame and WriteVarFrame use a canonical VarUInt32 payload length and a caller-supplied inclusive maximum. Zero length is valid. Include VarInt.gv in the same package. |

A word reader takes owned bytes and a zero-based offset and returns a typed
record with `value` and `next`. The latter is the absolute offset immediately
after the word. A ByteFrame has an owned `payload` and the same cursor convention.
The reader stops at a terminator. Malformed input, an invalid starting offset,
a negative maximum, excess length, a redundant high zero group, or a truncated
encoding fails with Contract. A 32-bit word uses at most five groups and the
last may contain at most 15. A 64-bit word uses at most ten and the last may
contain at most 1. Frame writes enforce the existing 1 MiB limit including
the prefix. Signed encoding uses ZigZag followed by unsigned LEB128.

[CompactMessage.gv](CompactMessage.gv) reads an ID followed by one framed body.
Its 64 KiB payload limit and rejection of trailing fields belong to this consumer.
The bytes `ac 02 02 48 69` represent ID 300 followed by the two bytes of `Hi`.

```sh
b=Experiments/TypesBcl/Binary
mkdir -p tmp
./give package --record-entry Samples.DecodeMessage --entry Samples.EncodeMessage \
  "$b/VarInt.gv" "$b/Frames.gv" "$b/CompactMessage.gv" >tmp/message.json
./give serve tmp/message.json --checked <<'REQUESTS'
{"id":"encode","entry":"Samples.EncodeMessage","args":["300","SGk="]}
{"id":"decode","entry":"Samples.DecodeMessage","args":["rAICSGk="]}
REQUESTS
```

Run the independent Python integer oracle, both .NET execution modes and the
source-versus-pinned-module comparison from the checkout root.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/Binary/compact_check.py
```

## Build and patch a buffer

[Buffer.gv](Buffer.gv) uses immutable owned bytes. Keep the return value
of each change. A saved original remains readable.

```give
var header = ConcatBytes(Write32LE(37), Write16BE(0));
var packet = AppendBytes(header, Utf8("io::🎸"), 256);
var complete = WriteBytesAt(packet, 4, Write16BE(ByteCount(packet) - 6));
var payload = ByteSlice(complete, 6, Read16BE(complete, 4));
```

The field at byte 4 changes from zero to eight. The length counts UTF-8
bytes. [LogPacket.gv](checks/LogPacket.gv) rejects both a short packet
and trailing bytes before decoding the message.

| Operation | Contract |
| --- | --- |
| `ByteSlice(data, offset, count)` | Retain an owned copy of the selected bytes. Use `Slice` for a local borrowed view. |
| `AppendBytes(prefix, suffix, maximum)` | Limit the combined size to the nonnegative maximum and the 1 MiB owned byte limit. |
| `WriteBytesAt(data, offset, value)` | Replace exactly the width of the value. The complete field must fit. The length stays the same. |

Offsets start at zero. Empty reads and writes at the end are valid.
An invalid window or size fails with `Contract` before any partial update.
Choose the word width and byte order with [Endian.gv](Endian.gv).

## Read one UTF-8 scalar or convert UTF-16 bytes

Include [Unicode.gv](Unicode.gv) and [Endian.gv](Endian.gv) in
`Give.Binary` with [Scalars.gv](../Characters/Scalars.gv) in
`Give.Characters`. `ReadUtf8Scalar(data, offset)` returns a `char`.
It decodes at most four bytes and ignores bytes outside the selected
scalar. An unavailable offset fails with `Contract`. A continuation
byte at the start, an overlong form, a surrogate, an out-of-range scalar
or a truncated sequence fails with `InvalidValue`.

`EncodeUtf16LE` and `EncodeUtf16BE` write two bytes per UTF-16 unit,
up to 524,288 units. They add no preamble. `DecodeUtf16LE` and
`DecodeUtf16BE` preserve a leading U+FEFF as data. Always select the
byte order explicitly. An odd byte count, an unpaired surrogate or
an oversized encoding fails with `Contract`.

The [text and binary checks](../text_binary_check.py) exercise both
byte orders, malformed inputs, extreme offsets, saved prefixes, write
limits and [two application callers](../ScalarText/README.md#check-both-callers).

## Encode fields with 32-bit operations

[ByteFields.gv](ByteFields.gv) can be used on its own. It needs only
signed 32-bit integers, text, owned bytes and ordinary control flow.
The signed and unsigned encodings differ even for small positive values.

| Call | Result |
| --- | --- |
| `WriteLebSize(64)` | `40`. A nonnegative count or index up to 2,147,483,647 uses one to five bytes. |
| `WriteSignedLeb32(64)` | `C0 00`. Signed output covers the full `int` range. |
| `SignedLebDigit(-65)` | `BF`. Bit seven requests another step after an arithmetic right shift by seven. |
| `WriteSizedBytes(payload)` | Minimal unsigned byte length followed by the unchanged payload. |
| `WriteTaggedFrame(7, payload)` | A single tag followed by the length and payload. The length excludes both the tag and the length itself. |
| `WriteSizedText("🎸")` | `04 F0 9F 8E B8`. The prefix measures the UTF-8 bytes. |
| `RepeatByte(127, 3)` | `7F 7F 7F`. Repetition doubles blocks, with at most one visit per count bit. |

A negative count, a byte outside 0 through 255 or a field larger than
the 1 MiB owned byte limit fails with `Contract`. Include the prefix in
the limit. The text encoder also enforces its own limit before framing.
Use `WriteVarUInt32` for an unsigned input above the signed maximum.

The [sensor example](checks/FieldUse.gv) writes a signed reading and a
UTF-8 station name. The [single-step entry](checks/FieldStep.gv) exposes
the same signed digit to the integer WebAssembly target. See
[checking a browser caller](#check-a-browser-caller) for the end-to-end comparison.

## Encode signed words and reserve fields

Include [ByteFields.gv](ByteFields.gv), [Leb128.gv](Leb128.gv), [VarInt.gv](VarInt.gv) and
[Reinterpret.gv](Reinterpret.gv) in `Give.Binary`. A signed LEB128
word carries its sign in bit six of the last seven-bit group. For
example, signed −1 is `7F`, −65 is `BF 7F`, and 64 is `C0 00`.
The existing ZigZag representation of −1 is `01`.

| Wire format | Write | Read |
| --- | --- | --- |
| Minimal unsigned | `WriteVarUInt32`, `WriteVarUInt64` | `ReadVarUInt32`, `ReadVarUInt64` require minimal input. |
| Signed LEB128 | `WriteSignedLeb32`, `WriteSignedLeb64` emit the shortest spelling. | `ReadSignedLeb32`, `ReadSignedLeb64` accept sign padding within the word width. |
| Unsigned LEB128 with padding | `WriteUnsignedLeb32Width`, `WriteUnsignedLeb64Width` | `ReadUnsignedLeb32`, `ReadUnsignedLeb64` accept zero padding within the word width. |
| Signed ZigZag followed by minimal unsigned | `WriteVarInt32`, `WriteVarInt64` | `ReadVarInt32`, `ReadVarInt64` |

`WriteSignedLeb32Width` and `WriteSignedLeb64Width` also accept an exact
field width. Widths count bytes. They must fit the value and stay within
1 to 5 for 32 bits or 1 to 10 for 64 bits. For example, writing −1 into
three bytes gives `FF FF 7F`. Each reader consumes one word at a zero-based
offset and returns `value` and the absolute offset `next`. A bad offset,
truncation, an excessive width or inconsistent unused high bits fails with
`Contract`, even if only `next` is used.

## Collect many byte fragments

Use [ByteSequence.gv](ByteSequence.gv) for a stream of pieces when the
host copies both arguments to `ConcatBytes`. The sequence only needs
ordinary Give records, integers and owned bytes.

```give
var header = AddBytePart(BeginByteSequence(6), Byte(42));
var item = AddBytePart(header, WriteSignedLeb32(-65));
var packet = FinishBytes(AddBytePart(item, WriteSizedText("Hi")));
```

The result is `2A BF 7F 02 48 69`. The earlier `header` still yields
`2A`. Set the maximum between zero and 1 MiB, inclusive. Each append
checks the remaining byte budget before combining the parts. Empty
appends are free and leave `count` unchanged. Read `length` for the byte
count and `count` for the number of nonempty appends. Invalid sizes,
inconsistent runs or insufficient capacity fail with `Contract`.

When the input controls the size, `TryAddBytePart(sequence, part)`
returns a `ByteAppend`. Check `ok` before moving to the next input.
On success, `output` includes the whole part. If the part doesn't fit,
`ok` is false and `output` preserves the original sequence. A caller can
finish that prefix and retry the same input in a fresh buffer. An empty
part succeeds even when all space is in use.

Each level collects up to 16 runs and passes a complete group to the
next level. Five levels cover the full 1 MiB limit, even for one-byte
appends. A byte can participate in at most 15 concatenations per level
and four more at the final join. The record keeps runs in separate
byte fields, so encoded array headers take none of the available space.
Finish once after a batch. Reading the full prefix on every step can
still copy a growing buffer.

[ScalarWords.gv](ScalarWords.gv) uses this sequence for
`WriteUtf32LE(text)`. It emits one four-byte little-endian word per
Unicode scalar, with no added byte order mark. A literal U+FEFF stays
in the data. The limit is 262,144 scalars. Use `AddUtf32LE(sequence, text)` to
append to an existing sequence and `AddInt32LE(sequence, value)` for
the four bytes of a signed word. Both check remaining capacity first.
For example, `WriteUtf32LE("🎸")` yields `B8 F3 01 00`.

For partial output, `AddUtf32LEPrefix(sequence, text, first)` starts at
a zero-based scalar position. It appends only complete words and returns
`output`, the first unwritten scalar index `next` and `complete`.
A negative start or a position past the end fails with `Contract`. With
less than four bytes left, a nonempty suffix makes no progress.

```give
var text = "a🎸b";
var first = AddUtf32LEPrefix(BeginByteSequence(9), text, 0);
var rest = AddUtf32LEPrefix(BeginByteSequence(4), text, first.next);
var data = ConcatBytes(FinishBytes(first.output), FinishBytes(rest.output));
```

The first buffer holds two words and has one unused byte. The next
position is 2, immediately after the guitar. The second buffer holds
the last word. The concatenated data equals `WriteUtf32LE(text)`.

Use `./Experiments/TypesBcl/encoding_check.ps1 -Group Sequences` for
[sequence checks](checks/SequenceUse.gv), including carry boundaries,
branching from a retained prefix, invalid records and full-size payloads.

## Write a bounded sequence

[ByteWriter.gv](ByteWriter.gv) uses [Buffer.gv](Buffer.gv) and
[ByteFields.gv](ByteFields.gv). Start with `BeginBytes(maximum)` or wrap an owned
prefix with `ByteWriter(prefix, maximum)`. The total budget includes
headers and padding. It must fit the prefix and cannot exceed 1 MiB.

```give
var start = PutByte(BeginBytes(16), 10);
var reserved = FillBytes(start, 5, 0);
var body = PutBytes(reserved, Unhex("41010B"));
var result = PatchBytes(body, 1, WriteUnsignedLeb32Width((uint)3, 5));
```

The result contains `0A 83 80 80 80 00 41 01 0B`. The original `body`
still has five zeros. `RemainingBytes(result)` is seven. Each operation
returns a new writer. Read `writer.data` to obtain its owned bytes.

- `PutByte` accepts 0 through 255. `PutBytes` appends a whole buffer.
- `FillBytes(writer, count, value)` repeats a byte by doubling blocks.
  `AlignBytes(writer, alignment, value)` pads to the next multiple of
  any positive alignment, adding nothing when already aligned.
- `PatchBytes(writer, offset, value)` overwrites existing bytes only.
  Empty patches are allowed at the end. The length stays fixed.
- `PutFrame(writer, payload)` appends a minimal unsigned byte length
  followed by the payload. `PutTaggedFrame` adds a one-byte tag first.

Invalid sizes, byte values, offsets or insufficient space fail with
`Contract`. The [constant function example](checks/ConstantModule.gv)
uses a compact header or patches a reserved section size. The
[log example](checks/DeltaLog.gv) combines signed changes with
length-prefixed UTF-8 lines.

With Release builds of Library and RequestHost, run
`./Experiments/TypesBcl/encoding_check.ps1` in PowerShell from the
repository root. Select `-Group Words`, `-Group Writers`, `-Group Text`
or `-Group Applications` for one group. Applications uses Node to execute
the emitted Wasm bytes and reject truncated modules. The
[checks](../encoding_check.ps1) compare source and pinned modules in
checked and prepared execution.

## Check a browser caller

Run `./Experiments/TypesBcl/encoding_check.ps1 -Group Portable` with
the Release Library and RequestHost builds. The [cases](../portable_cases.ps1)
compare pinned and source forms of the small binary and text libraries
against independent byte and UTF-16 calculations.

The [integration check](../browser_check.ps1) also needs a Release build
of PlanWasm, Node and the self-hosted browser compiler sources. Use the
path to a `WasmCompiler` directory with its matching lexer, assembler and
parser in the parent directory. It is read only. From the repository root
with the three Release projects built, run the following command.

```powershell
./Experiments/TypesBcl/browser_check.ps1 -CompilerDirectory ./Experiments/SelfHosting/WasmCompiler
```

The check builds the original browser entry and a separate [reply
example](checks/SourceReply.gv) against the same compiler. The example
wraps a successful image in a tag-1 frame. A tag-0 frame carries the
UTF-16 error offset, zero-based line and column as three unsigned lengths,
then the original line and scalar as two sized UTF-8 strings. End of input
has an empty spelling. The example protocol belongs to the caller.

The [Node checks](checks/browser-check.mjs) load the compiler's JavaScript
adapter, its PlanWasm integer operations and two ConsoleWasm digit modules.
They compare the original and library digit implementations, execute the
emitted programs and check refusal locations. They also compare the reply
bytes with checked and prepared managed execution. The browser compiler
continues to run as a package in the adapter. The digit module and emitted
programs run as WebAssembly. The script prints the temporary output directory.

The [source checks](checks/source-helpers.mjs) take whole declarations
for the signed digit, decimal parser and UTF-16 location scan and add a
small caller in one `Sample` namespace. Each compiler must emit identical
program bytes. The checks run those bytes against numeric limits, invalid
digits and all short UTF-16 ranges in mixed text. This exercises the
single-file compiler. Run `-Group Portable` separately for qualified
names, contracts, slices and pinned imports.

The following Give examples use the same entry signature. The
[telemetry caller](checks/ReadingBatch.gv) accepts signed decimal
changes separated by vertical bars and reports the first bad position.
It checks the remaining budget at each field, while the field's starting
position is available.

The [batch checks](checks/BulkUse.gv) exercise raw words, lengths, nested
frames, variable-width scalar values and split writes. They also pass the
finished bytes to an unrelated function. These cases catch stack growth
that can be hidden when a large loop result is returned directly.
Use `-BatchesOnly` to run the telemetry and batch checks without packaging
the source program and literal examples.

The [literal check](checks/LiteralUse.gv) compares the compiler's
`AddLiteral` output with two length words and the library's UTF-32LE
bytes. It needs a compiler version that exports `Playground.Wasm.AddLiteral`.
The program cases also execute scalar reads, compare UTF-16 and scalar
lengths, and check offsets on malformed escape sequences. The offset points
at the offending backslash in the original UTF-16 source. The framed reply
must preserve that column, the original line and the backslash itself.

To exercise the Wasm target as well, point `-BrowserBackend` at a matching
Library source directory with the browser backend. The check compiles
the supplied `BrowserTarget.cs` driver in the local build directory
and emits the two entry modules into temporary storage. Add
`-Standalone` to also check the import-free compiler. Both options
require the corresponding target sources. A requested target failure
stops the check.

```powershell
./Experiments/TypesBcl/browser_check.ps1 -CompilerDirectory ./Experiments/SelfHosting/WasmCompiler -BrowserBackend ./Experiments/Library -Standalone
```

## Check behavior

Run `python3 -B Experiments/TypesBcl/Binary/check.py` with Python 3.10+ and .NET 10. The [test](check.py) round-trips the package through the compact loops profile and compares both execution modes to Python. It also compiles a separate caller against a pinned module and checks the type errors above. The [FastId comparison](../../../examples/fastid/README.md#reproduce-the-comparison) tests the same helpers against the original .NET library.
