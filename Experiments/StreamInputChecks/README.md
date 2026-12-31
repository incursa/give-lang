# Stream input ownership checks

From the repository root with .NET 10, run

```sh
dotnet run -c Release --project Experiments/StreamInputChecks
sh Benchmarks/Dedup/run.sh check
```

The first command links the real [scanner](../../Benchmarks/Dedup/Rabin.cs) and decoder chunk limit, using only generated data and no native codec calls. The second runs the broader [Dedup checks](../../Benchmarks/Dedup/README.md) on a supported system with zlib.

## Ownership and accounting

* [StreamInput.Copy](../Runtime/StreamInput.cs) snapshots the logical prefix into a [BufferLease](../Runtime/BufferOperation.cs). Use `BufferLease.Charge(maxLength)` for pooled input preflight before advancing the source. Account for the admitted item's actual `Capacity` until release. `Length` determines the bytes visible to kernels.
* `StreamInput.Borrow` wraps a non-null byte array without copying it. Keep that array stable until the consumer releases the wrapper. The original owner remains responsible for the array. Both paths support zero through 64 MiB.
* A successful yield transfers one wrapper to the consumer. Drain all readers before disposing each wrapper on commit, cancellation or failure. Disposal is idempotent. Both lengths survive disposal, but subsequent `Span` access throws. An already obtained span cannot be revoked. Never use one across release.
* `Rabin.Read` and `ReadOwned` share the same fine and coarse scan. At each cut the scanner supplies only the initialized prefix to the materializer. Each path copies once because the next chunk reuses scratch. The iterator checks cancellation before each read and handoff, including buffered cuts. It never closes the input stream or frees previously yielded data. Its separate 64 KiB read block, growing chunk scratch and coarse history remain outside admitted item accounting.

## Evidence and limits

The checks compare legacy arrays against pooled chunks from 97-byte short reads in both modes and keep up to 64 items live to detect overwritten storage. The 5,242,897-byte fixture takes the low byte of each successive xorshift32 word (seed 123456789, shifts 13, 17, 5). The SHA-256 digests of little-endian 32-bit chunk lengths in [Program.cs](Program.cs) came from the original fc35588 scanner. This independently pins 1,261 fine cuts and 1,222 two-level chunks even if a shared scanner regression affects both materializers. All bytes must also match the input in order. Additional checks cover cancellation before any read and between buffered cuts, early iterator disposal, mutation isolation, direct borrowing, size limits and repeated release.

The JSON includes five samples per path after one warmup. Every sample scans an in-memory fixture with fine cuts and one live item, consuming each pooled result immediately. The measurements include scanner setup, allocation, copying and disposal. They exclude fixture generation, verification, compression, the rolling scheduler and I/O. Capacity is summed over chunks and can count one reused bucket many times. Allocation uses current-thread managed bytes. Elapsed ticks use the reported Stopwatch frequency.

Illustrative .NET 10.0.10 Arm64 medians under shared load

| Fixture | Chunks | Array allocation | Pooled allocation | Array time | Pooled time |
| --- | ---: | ---: | ---: | ---: | ---: |
| Generated 5 MiB + 17 B | 1,261 | 5,400,808 B | 203,928 B | 10.96 ms | 10.92 ms |
| 64 KiB zeros | 2,048 | 188,712 B | 205,096 B | 0.142 ms | 0.258 ms |

Pooling avoids most new array allocation on larger chunks while still copying the data and clearing the lease. For 32-byte chunks the wrapper and lease objects together cost more than an exact array. These observations do not establish an end-to-end performance improvement.
