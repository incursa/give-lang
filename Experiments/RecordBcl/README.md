# Give record operations v1

For fixed-width byte collections use the [versioned segment provider](../SegmentBclChecks/) and [segments profile](../RecordRunner/#fixed-width-byte-segments).

The record operations below borrow a stable byte span for one call. They perform no I/O,
decode no Unicode, retain no data and have no file size limit of their own.
The .NET entry points are static methods on `Give.Bcl.Records`. The portable
names below identify operations independently of the implementing library.

| Operation | Result |
| --- | --- |
| `Lines.NextLine` | Byte count through the first LF (0A), inclusive, or the entire length if absent. CR never cuts a line. |
| `Lines.NextBlock` | Byte count through the first LF **at or beyond zero-based offset 32768**, inclusive, or the entire length if absent. Even an LF at 32767 is skipped. |
| `Http.Status` | Integer 100 through 599 from exactly three ASCII digits, optionally followed by one ASCII space and any bytes, including no bytes. |
| `Numbers.Int32` | Canonical ASCII signed decimal integer in [-2147483648, 2147483647]. The entire payload must match `0` or `-?[1-9][0-9]*`. No plus, negative zero, leading zeros, whitespace or other trailing data. |

Both prefix operations return zero only on empty input. Repeatedly consume
positive counts until empty. A final LF produces no extra record. On .NET
both operations take a cancellation token and check it on entry, including
empty input. Cancellation throws `OperationCanceledException` with that token.

Pass a single record, including any terminator, to each decoder. Remove one
final LF if present, then one final CR if present. This accepts LF, CRLF,
a final bare CR and an unterminated last record, matching LogScan's status
decoder. The status message is opaque even for direct calls with embedded LF.
Empty or malformed records and integer overflow are `invalid-data` failures
(`InvalidDataException` on .NET). There is no prefix parse of an integer,
wrapping, sentinel or replacement decoding.

[Shared vectors](vectors.json) use schema `give.record-bcl.v1`. For each
entry in `cases`, prepend `prefixZeros` zero bytes (default 0) to the bytes
decoded from `hex`. Invoke `op` on that entire span. Expect exactly one of
`value` (integer) or `error` (`invalid-data`). Cancellation is tested
separately by the .NET checks.

## Verify

From the repository root with the .NET 10 SDK, run

```sh
dotnet build Experiments/RecordBclChecks -c Release -m:2
dotnet Experiments/RecordBclChecks/bin/Release/net10.0/RecordBclChecks.dll
```

The library has no project or package dependencies. The separate check
executable reads the shared fixture, verifies prefix offsets and cancellation,
compares mutations of a status line against the LogScan parser and round-trips
signed values with invariant decimal formatting. The prefix methods check
cancellation before scanning. A caller that needs to observe cancellation
during a scan should also check on return, as the range runtime does.
