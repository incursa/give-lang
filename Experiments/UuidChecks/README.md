# Deterministic UUID constructors

[Uuid.gv](../../examples/give/Uuid.gv) is ordinary Give source using the existing
module and scalar contracts. There are no UUID-specific compiler operations.
Run from the root with .NET 10.

```sh
dotnet build Experiments/UuidChecks -c Release -m:2
dotnet Experiments/UuidChecks/bin/Release/net10.0/UuidChecks.dll
```

- `CreateV4(entropy)` requires exactly 16 octets. It preserves 122 input bits.
- `CreateV7(unixMillis, entropy)` requires Unix milliseconds in
  0..281474976710655 and exactly 10 octets. The first six canonical bytes are
  the timestamp in network order. The last ten preserve 74 input bits.
- Both return an Identifier. `FormatUuid` and `ParseUuid` cover canonical
  hyphenated V4/V7 text. `UuidVersion` reads the version of an RFC-layout
  value. `V4Bytes`, `V7Bytes` and `UnixMillis` require their specific versions.
  A structural view works for unrelated records with a canonical bytes field.
- The host supplies entropy and time. Equal inputs produce equal outputs.
  The library enforces layout only. No freshness, uniqueness, clock accuracy,
  monotonic ordering within one millisecond or randomness can be inferred.

The checks load a pinned module and round-trip each scalar plan, then run
with and without proof-based check elimination. They compare with
[RFC 9562 Appendix A](https://www.rfc-editor.org/rfc/rfc9562.html#appendix-A),
independent big-endian encodings, boundaries and malformed inputs.
