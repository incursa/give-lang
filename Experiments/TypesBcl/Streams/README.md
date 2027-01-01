# Bounded transfer of Give binary frames

[Transfer.gv](Transfer.gv) uses [FeedVarUInt32](../Binary/Chunked.gv) to
decode a canonical unsigned length and [WriteVarFrame](../Binary/Frames.gv)
to serialize the payload. The prefix and payload checks are Give code.
[FramePump](FramePump.cs) coordinates one synchronous call at a time over
two caller-opened .NET streams. A FileStream works without passing a path.

Here is a complete caller for the adapter, given a reference to this project.

```csharp
using System;
using System.IO;
using Give.Streams;

using var input = new MemoryStream(new byte[] { 0, 2, 65, 66, 1, 90 });
using var output = new MemoryStream();
var result = FramePump.Copy(input, output, frameLimit: 2, maximum: 2, flush: true);
Console.WriteLine(result);
Console.WriteLine(Convert.ToHexString(output.ToArray()));
```

The result has two frames, two payload bytes and EndOfInput false. The
output is `00024142`. The next call starts at `015A`.

## Contract

* Borrow two distinct streams exclusively. The caller prevents underlying
  handle aliases and concurrent access, and owns closing both streams even
  on failure. The adapter never seeks or queries Length.
* Supply 0 through 65,536 frames and an inclusive maximum of 0 through
  1,048,573 payload bytes. Three more bytes fit the largest accepted prefix
  in Give's 1 MiB owned byte value. Clamping never occurs. The pump holds
  one frame at a time, with copies for serialization and host boundaries.
  Counts of payload bytes use a checked 64-bit accumulator.
* Each prefix request asks for one byte. Zero from a positive Read means
  EOF. A zero prefix is an empty frame and issues no payload read. Short
  positive reads accumulate. A temporary lack of data must block or fail
  at the stream boundary. The adapter cannot represent a would-block result.
* EndOfInput is true only after observing clean EOF between frames. Reaching
  the frame quota never probes for more bytes. Zero demand performs no
  stream reads or writes. Pass flush true to flush once after success,
  including zero demand. Flush makes no durability guarantee.
* Each Read or Write transfers at most 16 KiB. Each synchronous Write must
  accept the requested block or throw. The pump finishes all output for a
  frame before requesting the next prefix. These limits apply to calls on
  the supplied streams, whose implementations may buffer physical I/O.
* Overlong, overflowing, unfinished and over-limit prefixes fail with a Give
  Contract error before payload allocation or consumption. EOF inside a
  payload throws EndOfStreamException. The failed input frame emits no bytes.
  Transport failures propagate. Earlier frames and partially written blocks
  can remain visible. There is no rollback, automatic retry or error flush.
* Cancellation is cooperative around synchronous operations. A blocked
  stream must return before cancellation can be observed. Cancellation
  during a read, write or flush can leave that operation committed. Resume
  at a frame boundary only after a successful bounded return.

## Authority and focused checks

The adapter builds only the four embedded sources, round-trips their entry
package and links three roots against four exact, ungrouped, ordered host
signatures on one channel. It accepts no program, paths, ambient handles or
arbitrary callbacks. No production host registration is involved. The
caller supplies the stream objects and must trust their implementations.
The Give codecs are portable. Another host would need its own transport
and bounded driver. This experiment does not expose a portable handle type.

Apply the binary and chunked increments first. Run from the archive root
using .NET 10 and an existing private scratch directory for the file checks.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/TypesBcl/Streams -c Release -m:2 -nr:false
dotnet Experiments/TypesBcl/Streams/bin/Release/net10.0/Streams.dll "${TMPDIR:?set private scratch}"
```

[Checks](Checks.cs) creates a unique child directory for each file case and
removes it on exit. It also exercises nonseekable streams, independent wire
fixtures, invalid bindings and cancellation in ordinary and checked runs.
The parent library excludes this standalone driver from its build.
