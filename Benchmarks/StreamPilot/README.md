# Route service latency incidents

The demo inspects synthetic batches of request latencies from two interleaved services. A sample of **250 ms or more** makes a batch slow. The first slow batch produces a summary. Each subsequent slow batch for that same service produces an incident until a fast batch resets its history. Other services do not reset it.

Run from the integrated repository root with .NET 10.

```sh
dotnet build Benchmarks/StreamPilot -c Release -m:2
dotnet run --project Benchmarks/StreamPilot -c Release --no-build
dotnet run --project Benchmarks/StreamPilot -c Release --no-build -- --test
```

The first incident depends on service 7's preceding batch in a different window. Brackets identify zero-based sample positions.

```text
service=7 batch=1 peak=250ms summary
service=9 batch=1 peak=380ms summary
service=7 batch=2 peak=410ms incident [0]=320ms [2]=410ms
service=9 batch=2 peak=249ms summary
service=7 batch=3 peak=20ms summary
service=9 batch=3 peak=270ms summary
service=9 batch=4 peak=300ms incident [1]=300ms
packets=7 details=2 summaries=5 windows=4
```

## Who owns each step

[Latency.msf](Rules/Latency.msf) supplies the per-packet decision and payload selection. The [manifest](Rules/Latency.msproj.json) separates ordered service history and ordered publication. The decision callback returns 2 for a continuing incident. The source maps nonzero to tag 1, so the runtime must normalize the callback result and use the opposite polarity from the Dedup example.

[StreamPilot.csproj](StreamPilot.csproj) opts into the recognized stream shape with `<MonadSharpStream>Route</MonadSharpStream>`. The build generates `Ops.Latency.RouteStream` in `LatencyRules.dll`. [LatencyHost.cs](LatencyHost.cs) binds the operations in one call.

```csharp
Ops.Latency.RouteStream(packets, options, Summary, new History().Escalate, Incident, publish, token);
```

The shared runtime owns window admission, worker limits, ordered decisions, conditional transforms and ordered commits. C# owns the lazy synthetic source, binary kernels, per-invocation sequence validation and history, and console formatting. It keeps one previous observation per service, at most 65,535 keys. This is an opt-in plan shape with synchronous callbacks. It does not implement general iteration syntax or persistent monitoring.

## Byte and lifetime contracts

All integers are unsigned little endian. A packet contains a nonzero 16-bit service ID, a 32-bit sequence starting at 1 and 1–4,096 16-bit latencies. The source supplies a separate stable array for each packet. Callbacks finish reading their spans before returning.

- Summaries contain the same six-byte identity plus three 16-bit fields for sample count, peak and slow count. Their bound is 12 bytes.
- Incidents include that summary and one four-byte index/latency pair per slow sample. For an input of length `n`, the upper bound is `12 + 4 × ((n − 6) / 2) = 2n`. The detail kernel re-reads the packet to produce its header. Only selected packets incur this work.
- At a 64-byte maximum, preflight reserves 64 raw bytes plus pool capacities of 16 and 128. A budget of 208 permits one worst-case packet. A budget of 207 fails before reading. Host state, test fixtures and runtime overhead are outside the buffer budget.
- The runtime decides a window before publishing it. Failed validation can suppress the entire window. A publication failure or cancellation preserves the previously published prefix. This example discards its private history after any exit. Retrying with an external sink would require a separate recovery policy.

## Evidence

[Checks.cs](Checks.cs) compares each tag and payload against a sequential C# reference with independent parsing and encoding. It covers thresholds, per-service history, maximum expansion, malformed packets, gaps, duplicate sequence numbers, source disposal, canceled and failed publication, and a rejected reservation. The larger generated fixture matches at one and two configured workers. It yields 4,097 packets, 818 incidents, 483 windows, 5,094 peak raw bytes and 19,358 peak reserved bytes. A window can cross its 4,096-byte raw threshold by its final packet. The independent SHA-256 over each tag byte, four-byte little-endian payload length and payload is `e81bb52aae1cb9ff5984b60ab43468cf00e87716268b47aa5aea92df6710caa2`.

This is a functional integration test with locally generated data. It makes no performance claim.
