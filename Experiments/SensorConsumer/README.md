# Decode one sensor reading from a C# span

The [Give function](Sensor.gv) accepts `bytes` and returns one `Reading`. It decides how many bytes belong to this reading. The [C# client](Program.cs) supplies a window of stack memory, checks the returned status and advances by `reading.consumed`. It can pass the remaining bytes straight to the next call.

## Run with .NET 10

From the repository root, run these commands in one shell. The two build steps create a checked plan and a managed DLL. The client references only that DLL.

```sh
work=$(mktemp -d)
./give plan Experiments/SensorConsumer/Sensor.gv > "$work/sensor.json"
./give build-record "$work/sensor.json" "$work/kernel"
dotnet run --project Experiments/SensorConsumer -c Release -p:KernelDir="$work/kernel"
```

Expected output

```text
Channel 5, value 65076, quality 240, consumed 4
Channel 2, value 7, quality absent, consumed 3
Truncated reading, status 3
```

## Follow the bytes

| Bytes (hex) | How Give interprets them |
| --- | --- |
| `85 34 FE F0` | The low seven header bits give channel 5. The high bit selects an extra quality byte. The little-endian measurement is `0xFE34` and quality is 240. |
| `02 07 00` | Channel 2 has no quality byte. Give returns measurement 7, `hasQuality = false` and a zero quality field without reading byte four. |
| `85 34 FE` | The first reading with its last byte outside the supplied span. The selected bracket read fails with status 3. All five output fields are cleared. |

The client passes a nonzero-offset slice from a larger buffer. The first call sees seven bytes, consumes four and leaves three. The last test keeps the missing byte in the backing storage to check that the supplied span sets the boundary.

## Use the generated method

```csharp
using Give.Generated;
using Give.Generated.Values;

ReadOnlySpan<byte> input = stackalloc byte[] { 0x85, 0x34, 0xFE, 0xF0 };
int status = Records.Run(input, out Reading reading);
if (status == 0)
    Console.WriteLine($"{reading.measurement} from {reading.consumed} bytes");
```

Keep the backing memory valid and unchanged until the synchronous call returns. The generated method reads directly through `ReadOnlySpan<byte>` and keeps no reference to it. The result is a value type. The caller owns the buffer and decides whether to advance. On failure leave the input in place. A subsequent call with complete data starts fresh.

The `consumed` field is ordinary Give code. Other applications may choose different result shapes. See [typed record exports](../NumericHost/README.md#borrowed-byte-input) for the supported operations and status codes.
