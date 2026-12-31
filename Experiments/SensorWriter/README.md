# Write a reading into a C# buffer

[Encode.gv](Encode.gv) defines the encoding. The [C# host](Program.cs) supplies space, receives the number of bytes written and passes those bytes to the existing [Give reader](../SensorConsumer/Sensor.gv). Both DLLs run in the same .NET 10 application.

## Try it

Run these commands from the repository root in one shell. Use fresh output directories.

```sh
work=$(mktemp -d)
./give plan Experiments/SensorWriter/Encode.gv > "$work/encode.json"
./give build-writer "$work/encode.json" "$work/writer"
./give plan Experiments/SensorConsumer/Sensor.gv > "$work/read.json"
./give build-record "$work/read.json" "$work/reader"
dotnet run --project Experiments/SensorWriter -c Release \
    -p:WriterDir="$work/writer" -p:ReaderDir="$work/reader"
```

Expected output

```text
8534FEF0020700
Read back 65076 and 7
Short buffer and invalid readings left storage unchanged. Retry succeeded.
```

## What belongs in Give?

The channel must fit in seven bits. A quality value adds the high header bit and a fourth byte. The measurement occupies two bytes, low byte first. All three decisions live in the Give function. Try tracing each of these cases through the last `if` in [Encode.gv](Encode.gv).

| Sample | Expected bytes or failure |
| --- | --- |
| Channel 5, measurement 65076, quality 240 | `85 34 FE F0` |
| Channel 2, measurement 7, quality absent | `02 07 00` even if the unused quality is −1 |
| Channel 128, quality present and −1 | Channel contract fails first, status 4 |
| Channel 5, quality present and 256 | The last `Byte` overflows, status 1 |
| Valid four-byte reading with three bytes of space | Status 6 |

The client checks literal expected bytes and untouched surrounding bytes before decoding. A writer and reader that both swapped the measurement bytes would otherwise agree with each other.

## Call the writer

Reference `GiveWriter.dll` as in the [sample project](SensorWriter.csproj). The reader DLL is only needed to decode the result.

```csharp
using Give.Generated;
using Give.Generated.WriterValues;

Span<byte> destination = stackalloc byte[4];
var sample = new Sample(channel: 5, measurement: 65076, hasQuality: true, quality: 240);
int status = Writer.Run(sample, destination, out int written);
if (status == 0)
    Console.WriteLine(Convert.ToHexString(destination[..written]));
```

Pass a slice to start at any position in a larger buffer. Keep the buffer exclusively available during the call and store `written` separately from it. Success replaces exactly the first `written` bytes of the slice. On failure, `written` is zero and the entire buffer is unchanged. Status 6 means the selected result needs more space. Retry with a larger slice. A Give failure takes priority even with zero space.

## Why the buffer stays unchanged

Give still computes a pure `bytes` value. The [writer lowering](../Library/NumericTarget.Writer.cs) evaluates the required operands once, checking each selected byte at the point Give demands it. A concatenation adds lengths. A conditional selects a length. After all checks pass, the generated method compares that length with the span and writes the already computed bytes using the saved branch choices.

That distinction matters when rewriting real logic. Converting the optional quality byte eagerly would fail the second example. Writing the header immediately could corrupt the buffer in the fourth example. Neither change preserves the behavior of the Give expression.

The first [writer export](../NumericHost/README.md#caller-owned-byte-output) accepts bounded compositions of bytes, up to 256 bytes. It uses no intermediate byte arrays. The generated method returns synchronously. Buffer allocation, advancing to the next slice and deciding when to retry belong to the caller.
