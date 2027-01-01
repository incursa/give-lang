# A mixed quote with a real HTTP rate

Run from the repository root with the .NET 10 SDK. Only an admitted read starts a temporary Kestrel listener on IPv4 loopback. There is no external setup or configurable URL.

```sh
dotnet run -c Release --project Experiments/DataRemote -- demo 4
dotnet run -c Release --project Experiments/DataRemote -- demo 4 --demand prefetch
dotnet run -c Release --project Experiments/DataRemote -- demo 4 --demand eager
dotnet run -c Release --project Experiments/DataRemote -- demo 10
dotnet run -c Release --project Experiments/DataRemote -- demo 4 --serial --json
dotnet run -c Release --project Experiments/DataRemote -- test
```

The build copies [quote.msf](../Data/examples/quote.msf) and [serial.msf](../Data/examples/serial.msf). The demo compiles the selected file with `DataCompiler.Analyze`, verifies its graph and passes the HTTP provider to `DataRuntime.RunAsync`. The graph handles decimal conversion, choice, arithmetic and formatting. The supplier sends the UTF-8 text `13` after a 900 ms delay.

| Command | Text result | Expected behavior |
| --- | --- | --- |
| `demo 4` | `48` | Deferred skips the read. No HTTP listener or request is needed. |
| `demo 4 --demand eager` | `48` | The rate finishes before drain even though the price was published earlier. |
| `demo 4 --demand prefetch` | `48` | Retail computes 4 × 12, publishes and requests cancellation of the unused rate. |
| `demo 10` | `140` | Bulk waits for the rate and computes 10 × (13 + 1). |
| `demo 4 --serial` | `48` | The serial main function requires the read to settle successfully before continuing. |

Use canonical nonnegative Int32 unit counts without a sign, whitespace or leading zeroes. Arithmetic wraps as in the Data runtime. With `--json`, `report` is the graph report and `trace` includes the HTTP events. Check `report.success` separately from `report.result` because late failures preserve an already published result. Exit codes are 0 for success, 1 for command or host errors and 2 for a failed graph.

## Why cancellation and cleanup are separate

The read issues a single GET to a per-run path. The order size is already available, so the graph can publish and request a stop while the request is still reaching Kestrel. For this read-only demo the client allows that admission through response headers, then applies the graph token to the body read. A five-second deadline bounds the HTTP exchange. This choice makes an actual disconnect observable even for a very fast retail decision.

- `cancel-request` records lost graph demand. `client-canceled` means the client stopped reading. Only `server-canceled` records Kestrel's request token interrupting supplier work. Client and server events can race.
- `client-response` records a complete, decoded body. A later stop during cleanup leaves it intact. `server-drain` records the end of tracked supplier work and cleanup, which can precede client receipt.
- The handler and client compete to claim or close a single reservation. If the client closes it first, `unclaimed` prevents later work. Otherwise the provider joins the supplier's completion signal before returning or throwing. The graph waits for this settlement before `drain`.

The client disables redirects, proxies and cookies. It accepts only HTTP 200 with uncompressed UTF-8 plain text, bounds headers to 8 KiB and reads at most 12 bytes to enforce a 1–11 byte body. The compiled `ParseInt` step validates the rate only when its branch runs.

This experiment relies on a completion signal inside the same process. An HTTP disconnect alone cannot prove that an outside service finished or that a write was undone. The HTTP timeout cannot release unfinished cleanup. A supplier that never settles can hold drain indefinitely.

Tests use real loopback requests and gates to place a stop during a pending body read and after a complete response. They hold cleanup open, inject late failures and check independent invocations. Only tests pause a graph observer to force a particular interleaving. Watchdogs catch stalled runs without imposing timing assertions.
