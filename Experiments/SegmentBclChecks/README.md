# Fixed-width segments and length-prefixed packets

[Give.Bcl.Segments](../RecordBcl/Segments.cs) identifies both `Visit`
overloads as `Give.Segments.Fixed.v1`. Supply a stable byte span or a
readable stream, a width of 1 through 1,048,576 bytes, a visitor and
optionally a cancellation token.

The visitor receives exactly one complete segment and its zero-based
signed 64-bit index. Calls run synchronously in input order. The span
overload slices the caller's original storage. The stream overload uses
one width-sized buffer, reads forward from the current position and
requests only the bytes still missing from the current segment. The
visitor can borrow those bytes for the duration of the call. The caller
retains ownership of the input throughout.

Returning `false` stops immediately, leaving any suffix unread and
unchecked. Returning `true` requests another segment. Clean EOF succeeds,
including empty input. A demanded short tail throws `InvalidDataException`
with the starting byte offset relative to the beginning of this visit.
For example, at width 2, input `abcde` yields `ab` at index 0 and `cd`
at index 1. Continuing reports byte offset 4. Stopping after `cd` leaves
`e` available on the stream. Index increments and error offsets use checked
64-bit arithmetic.

Cancellation is checked at entry and before and after each synchronous
read and callback, including a callback returning `false`. A blocked read
or callback must return before cancellation can be observed. Exceptions
from reads and callbacks propagate. Consumed bytes stay consumed.

## Length-prefixed packets

[Give.Bcl.Packets](../RecordBcl/Packets.cs) implements
`Give.Segments.Packets.v1` with the same two visitor overloads and borrowing,
stopping and cancellation rules. Here `width` is an inclusive maximum from
1 through 1,048,576 bytes. Each packet has a four-byte unsigned little-endian
payload length followed by exactly that many bytes. The visitor sees only
the payload. A zero length produces one empty visit. An empty input produces
none. No padding or alignment bytes separate packets.

The stream reader finishes the header and validates the unsigned length
before requesting payload bytes. An oversized length reports the header's
byte offset. A short field reports both the field's starting byte offset and
the first missing byte (EOF). For example, `00 00 00 00 02 00 00 00 FF`
yields one empty payload. Continuing raises `InvalidDataException` for a
payload starting at offset 8 with EOF at offset 9. Stopping after the empty
payload leaves the second header unread.

## Run the checks

From the repository root with .NET 10, run

```sh
dotnet build Experiments/SegmentBclChecks -c Release -m:2
dotnet Experiments/SegmentBclChecks/bin/Release/net10.0/SegmentBclChecks.dll
```

The checks compare exact bytes and backing storage, enforce read request
boundaries with a fragmented forward-only stream, exercise cancellation,
faults and ownership, and generate over 4 GiB in bounded memory to verify
the offset of a short tail. They require no input files.
