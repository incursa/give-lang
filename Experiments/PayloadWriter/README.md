# Write a variable-length message from C#

[Telemetry.gv](Telemetry.gv) defines the format, the channel range and the payload limit.
[Program.cs](Program.cs) lends it an input slice and space for the result. The generated
.NET 10 writer needs no Give runtime in the application. For a full 64-bit identifier,
[use the existing binary library](#write-a-compact-message).

## Try it

Run from the repository root in one shell with the .NET 10 SDK.

```sh
work=$(mktemp -d)
./give plan Experiments/PayloadWriter/Telemetry.gv > "$work/telemetry.json"
./give build-writer "$work/telemetry.json" "$work/writer"
dotnet run --project Experiments/PayloadWriter -c Release -p:WriterDir="$work/writer"
```

The application prints

```text
05024869
Wrote 65540 bytes including 65536 payload bytes.
```

Channel 5 followed by the two bytes of `Hi` gives `05 02 48 69`. The second byte counts
the payload only. Each length byte carries seven bits, low group first. A set high
bit means another group follows. The same writer handles these sizes.

| Payload bytes | Prefix on channel 5 | Total bytes |
| ---: | --- | ---: |
| 0 | `05 00` | 2 |
| 127 | `05 7F` | 129 |
| 128 | `05 80 01` | 131 |
| 16,384 | `05 80 80 01` | 16,388 |
| 65,536 | `05 80 80 04` | 65,540 |

## Call it

Reference the generated `GiveWriter.dll` as in [PayloadWriter.csproj](PayloadWriter.csproj).
The Give input is a record with `int channel` and `bytes payload`. The generated
`Message` value type holds the metadata. Its constructor omits the borrowed field.

```csharp
using Give.Generated;
using Give.Generated.WriterValues;

ReadOnlySpan<byte> input = stackalloc byte[] { 0, 0x48, 0x69, 0 };
Span<byte> output = stackalloc byte[8];
var metadata = new Message(channel: 5);
int status = Writer.Run(metadata, input[1..3], output[1..], out int written);
if (status == 0)
    Console.WriteLine(Convert.ToHexString(output.Slice(1, written)));
```

Both spans are borrowed for this synchronous call only. Keep the input stable,
give the writer exclusive access to the output prefix and store `written` outside
both spans. A successful call returns 0 and changes only the first `written`
bytes of the supplied destination slice. Every failure returns zero written and
leaves the entire destination untouched.

Checks take place in this order.

1. Validate the input. A payload above the Give limit of 1,048,576 bytes returns
   5 (`InvalidValue`) even if a branch would skip it.
2. Evaluate the selected Give operations in demand order. The usual statuses
   1–5 apply. Here a channel outside 0–127 or a valid Give payload larger than
   65,536 fails the contract (4). Each demanded concatenation must itself fit
   the Give limit (5). An unused branch cannot introduce a failure.
3. Return 6 if the selected result needs more space. Retry with a larger slice.
4. Return 7 if the entire supplied input window intersects the selected output
   prefix, even if the chosen expression omits the payload. Adjacent slices
   and overlap with only the unused destination tail are fine.

## Write a compact message

[Write.gv](Write.gv) adapts a public record to the existing
[EncodeMessage](../TypesBcl/Binary/CompactMessage.gv). The library prefixes the
payload with two unsigned integers, its identifier and its byte count. Both
use the [same loop](../TypesBcl/Binary/VarInt.gv). It stops as soon as all
significant bits have been emitted.

Run from the checkout root with .NET 10. The three library files and the caller
need adjacent project manifests for packing and linking. Make copies in one
temporary directory so the originals remain unchanged.

```sh
work=$(mktemp -d)
b=Experiments/TypesBcl/Binary
for file in "$b"/VarInt.gv "$b"/Frames.gv "$b"/CompactMessage.gv Experiments/PayloadWriter/Write.gv
do
    name=${file##*/}
    cp "$file" "$work/$name"
    printf '{"schema":"give.project.v3","source":"%s"}\n' "$name" > "$work/$name.json"
done
pin() { shasum -a 256 "$1" | cut -d' ' -f1; }
./give pack Give.Binary "$work/VarInt.gv" "$work/Frames.gv" > "$work/binary.json"
./give pack --module "$work/binary.json" "$(pin "$work/binary.json")" \
    Samples "$work/CompactMessage.gv" > "$work/sample.json"
./give link --module "$work/binary.json" "$(pin "$work/binary.json")" \
    "$work/sample.json" "$(pin "$work/sample.json")" "$work/Write.gv" > "$work/compact.json"
./give build-writer "$work/compact.json" "$work/compact"
dotnet run --project Experiments/PayloadWriter/Compact -c Release -p:WriterDir="$work/compact"
```

The [standalone C# caller](Compact/Program.cs) supplies an identifier and
two borrowed spans in one call.

```csharp
Span<byte> result = stackalloc byte[5];
int status = Writer.Run(new Envelope(id: 300UL), "Hi"u8, result, out int written);
```

The first two bytes, `AC 02`, encode 300. The next byte, `02`, precedes `48 69`
for the two payload bytes. The second example retries a short destination with
room for ten identifier bytes, three length bytes and the full 64 KiB payload.

```text
AC02024869
Wrote 65549 bytes for identifier 18446744073709551615.
```

## What the compiler learned

The number of bytes a Give program **generates** can be bounded separately
from the amount of data it **forwards**. The [writer](../Library/NumericTarget.Writer.cs)
tracks lengths, values and branch decisions as it evaluates the checked plan.
It can reject an oversized intermediate before evaluating a later faulty byte.
Only after all checks pass does it store the generated bytes and bulk-copy
each selected payload occurrence directly to its destination. There is no
intermediate payload array, second evaluation or generated instruction per input byte.

The `give.writer-cil.v2` manifest names the payload field. This export accepts
one top-level `bytes` field with numeric or Boolean metadata. Compose it with
`ByteCount`, `Byte`, `ConcatBytes`, `Utf8` of a text literal, conditions,
bindings, `Require` and counted loops with a literal integer bound. Each byte
string can include up to 256 generated bytes. Loop expansion and the emitted
schedule each have a 4,096 limit. A small loop can exceed the limit if it
duplicates enough work. Supply any subrange as the C# input slice.
Runtime loop bounds, folds, byte inspection, in-place writes, multiple borrowed
fields and retained slices remain outside this writer.

The [loop lowering](../Library/NumericTarget.WriterLoops.cs) gives each visit
its own values. A stopping visit still commits its update. A deferred field
stays lazy until it is projected. For plain appends, all exits share the prefix
and only the suffixes for visited iterations are selected. Extra prerequisites
or a second reader of the prefix keep the full visit history.

Run `dotnet run --project Experiments/PipelineChecks -c Release -- --writers`
for the [writer tests](../PipelineChecks/PayloadWriterChecks.cs) and
[loop checks](../PipelineChecks/PayloadWriterChecks.Loops.cs). They compare
each seven-bit identifier boundary with checked Give and an independent
encoder, and exercise early exits, competing faults, short destinations and
overlap. Run `python3 -B Experiments/PipelineChecks/check.py` with .NET 10 and
Node.js to include the standalone clients and numeric regressions.
