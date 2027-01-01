# Bounded byte operations

Run the checks from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/BufferChecks
```

[BufferOperation](../Runtime/BufferOperation.cs) defines the host boundary for synchronous, per-item byte operations. Projection, transformation, ordered decisions and publication can share this representation. The caller determines demand, permission, cancellation and ordering separately.

## Portable contract

* A buffer is a contiguous sequence of octets with an exact logical length. A kernel borrows a read-only input and an exclusive writable destination for one call. It writes a prefix and returns its length. The caller must reject a negative length or a length greater than the destination before any consumer observes the output. Pass on only the written prefix. Never infer the amount written from the allocation size.
* For input length `n`, the destination limit is `fixed + ceil(n × numerator / denominator)`. Length, fixed term and numerator are nonnegative. The denominator is positive. A fixed-only projection can use a zero numerator. Validate the kernel binding and reject results above 2,147,483,647 bytes. The .NET adapter throws `InvalidDataException`. Its widened integer computation also accepts large intermediate products whose final result fits.
* A decision inspects a borrowed projection. Zero means false and every other integer means true. The caller maps the decision to a tag. A commit consumes the tag and borrowed payload and returns a receipt. A callback that needs bytes after returning must copy them into its own storage.
* Keep source storage stable and exclusively owned by the pipeline until all consumers settle. A duplicate can still need the projection for its payload. An error or cancellation request does not revoke a live borrow. Wait for active users before releasing storage, including on exceptional exits.

## .NET storage policy

`BufferLease.Charge` accepts 0 through 64 MiB. Empty buffers charge zero and do not rent. Positive lengths round up to a power of two with a 16-byte minimum. Reserve charges before rental, using wide arithmetic for sums. A valid operation bound can exceed this host's rental limit. The scheduler must validate both and preflight its entire worst-case reservation before advancing input.

`Rent` rejects and immediately returns a pool array outside the interval from requested length through charge. `Capacity` reports the actual bucket length. `Span` exposes only the requested length. A lease clears that region on acquisition because other pool clients can return dirty arrays. Disposal requests clearing of the full bucket and returns it once. Keep the lease in a using scope. Accessing the property after disposal throws `ObjectDisposedException`. Disposal cannot invalidate a span already handed out. The owner must exclude concurrent use and release.

The pressure fixture admits 4,096 synthetic requests into a 256 KiB FIFO budget, fills active spans with different patterns, checks them before release and reports peak and final capacity. The budget counts active rented array payloads only. Pool caches, object headers, lease objects, caller inputs and process RSS have separate costs. This fixture exercises lease accounting independently of the streaming scheduler.

The suite also checks 900 bound combinations against a quotient-and-remainder oracle, invalid contracts, all bucket edges, a real 64 MiB rental, dirty input storage, double disposal, exact-prefix consumption, retained copies and exception cleanup. It uses no external corpus or dependencies.
