# Reading one variable-length word across chunks

[Chunked.gv](Chunked.gv) extends [VarInt.gv](VarInt.gv). No file or stream is
opened. The caller supplies the bytes and an explicit final-input signal.

Call `FeedVarUInt32(pending, chunk, offset, final)` or the 64-bit variant.
Start with empty pending bytes. Use the same width until the word completes.
The offset is relative to this chunk and can equal its length. A successful
call returns a VarUIntStep. Its next field is always the first unconsumed
offset in the current chunk.

| complete | end | Meaning |
| --- | --- | --- |
| true | false | Use value, including zero. Pending is empty. Start a fresh word at next. |
| false | false | Pass pending to the next call. This chunk is exhausted. |
| false | true | Clean final input with no word started. |

Final input with a partial word fails with Contract. A non-final empty chunk
preserves pending. Invalid offsets, a terminator in pending, a continuation
past the legal width, an excessive last group and redundant encodings fail
with Contract. Pending holds only continuation bytes, at most four for a
32-bit word and nine for a 64-bit word. A caller can supply a syntactically
valid prefix from another source. The library cannot establish its provenance.

For example, a non-final chunk containing AC yields pending AC and next 1.
A subsequent chunk 02 FF completes the word 300 at next 1, leaving FF
available for a different field. The final flag never consumes the tail.

[SplitFrame.gv](SplitFrame.gv) joins a bounded frame split across two owned
chunks and returns the payload and both cursors. The inclusive maximum must
be between zero and 1 MiB. The sample handles two payload chunks only. An
unbounded stream still needs a caller that owns input lifetime, backpressure
and cancellation.

After applying the binary library and this increment, run the focused checks
from the checkout root with .NET 10 and Python 3.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/TypesBcl/Binary/chunked_check.py
```

The tests include a cursor-only projection of malformed input and compare
source and pinned-module builds of the two-chunk consumer.
