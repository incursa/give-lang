# Call C# from a compiled .msf library

Use the .NET 10 SDK and a POSIX shell from the repository root.

```sh
sh Experiments/ClrInterop/run.sh
```

The script builds [Quotes.msproj.json](Quotes/Quotes.msproj.json) into a fresh directory under `tmp/clr-interop/` and passes its path to [Consumer.csproj](Consumer/Consumer.csproj). The C# project references `Quotes.dll` and `Monad.Runtime.dll` by file. It starts a temporary Kestrel supplier on IPv4 loopback, prints the following comparison and runs the tests.

```text
JSON for 10 units    direct C# 140, generated PriceJson 140
Retail for 4 units   48 credits, 0 HTTP requests
HTTP for 10 units    direct C# 140, generated Price 140
Shared rate          294 credits for 10 and 11 units, 1 HTTP request
```

For just the comparison or just the checks, append `demo` or `test` to the command.

## Follow one price across the boundary

[Program.cs](Consumer/Program.cs) passes ordinary C# methods to generated static methods. The direct C# calculation is the baseline. Both paths reuse the same strict [System.Text.Json parser](Consumer/RateJson.cs).

```csharp
const string json = """{"rate":13}""";
int direct = DirectPrice(10, json);
int viaLibrary = Quotes.PriceJson(10, json, JsonRate: RateJson.Parse);
```

For ten units, C# calls `Acme.Quotes.PriceJson`, the compiled [pricing rule](Quotes/Quotes.msf) calls back into C# to parse 13, and the rule returns 10 × (13 + 1) to the caller. This synchronous method runs without an HTTP client. A retail order below ten units costs 12 per unit and skips parsing. All text arguments must still be valid UTF-16.

The asynchronous export takes an additional method and a cancellation token.

```csharp
var client = new RateClient(supplier.Client, TimeSpan.FromSeconds(5));
int bulk = await Quotes.Price(10, RateJson.Parse, client.Fetch, token);
```

The .msf source binds `Fetch(units)` before calling the pricing helper. A retail order never needs its value, so no request starts. For a bulk order, the injected [RateClient](Consumer/RateClient.cs) fetches a JSON response and the same pricing helper consumes it. Both HTTP comparisons make their own real request through the same reusable client.

## What the additional methods show

[Comparisons.msf](Quotes/Comparisons.msf) exposes three ways to consume supplier rates. The local service returns 13 below 20 units and 11 from 20 units onward.

| Method | Expected behavior |
| --- | --- |
| `Shared(10, …)` | Two prices use one fetched body. The total is 140 + 154. A separate invocation gets its own read. |
| `Pair(10, 20, …)` | Both lookups can start while the first response is held. The sum is 24. |
| `SerialPair(10, 20, …)` | The second lookup waits for the first fetch and parse to succeed. Either failure suppresses the second request. |

[Checks.cs](Consumer/Checks.cs) uses gates to verify overlap and serial admission. It also checks strict JSON, independent invocations, HTTP failure, fixed-length and streamed body bounds, caller cancellation and deadline expiry. A blocked response lets the test observe Kestrel receiving the disconnect.

## Host responsibilities

- The project declares two per-call delegates. `JsonRate` has type `Func<string, int>` and must be pure. `Fetch` has type `Func<int, CancellationToken, Task<string>>` and must represent all of the read's work. The caller supplies and owns the delegates.
- The only HTTP destination is the [local supplier](Consumer/LoopbackSupplier.cs). Proxies, redirects and cookies are disabled. The client accepts HTTP 200 with uncompressed UTF-8 JSON, limits headers to 8 KiB and reads at most 1,025 bytes to enforce a 1,024-byte body. The parser accepts exactly one field named `rate` containing a nonnegative Int32.
- Cancellation from the caller yields a canceled task. A host deadline expiring while waiting for headers or the body yields a `TimeoutException`. A disconnect alone cannot prove that work on an outside server has stopped.
- To build the consumer separately, copy the two matching DLLs into `Consumer/lib/` or set the MSBuild property `QuotesDir` to their absolute directory. Running this Kestrel example requires the ASP.NET Core 10 runtime. Prices are illustrative whole credits with wrapping Int32 arithmetic.
