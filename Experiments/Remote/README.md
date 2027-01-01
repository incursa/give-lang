# A quote from a loopback HTTP supplier

Use the .NET 10 SDK from the repository root. Each command starts and stops its own Kestrel listener on an OS-assigned IPv4 loopback port. No separate service or network configuration is needed.

```sh
dotnet run -c Release --project Experiments/Remote -- demo 4
dotnet run -c Release --project Experiments/Remote -- demo 10
dotnet run -c Release --project Experiments/Remote -- demo 4 --max-reads 1 --json
dotnet run -c Release --project Experiments/Remote -- test
```

The host compiles [slow-quote.msf](../../examples/apps/slow-quote.msf) once and loads the emitted CIL. It uses the Apps scheduler for each invocation. The order size arrives after the manifest's 1.2-second delay. The remote read uses a real asynchronous HTTP request. The supplier waits five seconds and returns a base rate of 13, independently of the manifest's sample value of 8.

| Run | Expected result | What happens |
| --- | --- | --- |
| 4 units | 48 | Both reads start. Once the order size selects retail pricing, the graph publishes 4 × 12 and requests cancellation of the unused lookup. |
| 10 units | 140 | The selected bulk calculation waits for the rate. The helper adds 1 per unit, giving 10 × (13 + 1). |
| 4 units, one slot | 48 | The lookup waits in the queue and loses demand before admission. No HTTP request starts. |
| 10 units, one slot | 140 | The lookup starts after the order size settles. The two delays no longer overlap. |

The CLI takes a nonnegative signed 32-bit unit count. The optional `--max-reads` value ranges from 1 to 256 per run, default 256. The compiled app uses wrapping integer arithmetic. With `--json`, inspect `report.result`, `report.success`, the graph's `report.events` and the combined `trace`. Exit codes are 0 for success, 1 for command or host errors and 2 for a failed graph.

## Read the trace

- `client-send` initiates the GET. `server-start` means Kestrel claimed the single-use request ID. If the client finishes first, `unclaimed` closes admission and a late handler cannot start work.
- `publish` records a result. `cancel-request` is the graph's advisory stop. `client-canceled` records the canceled HTTP task. Only `server-canceled` indicates observation of the disconnect via Kestrel's request token. Client and server events can arrive in either order.
- `client-response` means the entire price was received and validated. A stop during subsequent cleanup leaves that price intact. `server-drain` means the handler's tracked work and cleanup have settled, including any failure. A server or cleanup fault produces `remote-failed` even after a client cancellation or a valid response.
- The provider returns to the graph only after the HTTP outcome and any admitted supplier work settle. The Apps provider interface has a single terminal task, so a required rate waits for cleanup. Independent retail pricing can still publish early. At `drain`, check scope success separately from the published value.

## Limits and tests

The only target is the host's own `GET /rate/{guid}`. The client disables proxies, redirects and cookies. It limits response headers to 8 KiB, the buffered body to 1,024 bytes and the HTTP exchange to 15 seconds. Only HTTP 200, UTF-8 JSON and exactly one `rate` field containing a nonnegative signed 32-bit integer are accepted.

This local, read-only supplier and the client share an in-process completion signal per admitted call. A general HTTP disconnect cannot establish a remote service's settlement or reverse side effects. Extending this policy to another service would require independent evidence of its lifetime and cancellation contract. The HTTP timeout does not release admitted cleanup. An uncooperative handler can hold drain and host disposal indefinitely.

The test command uses the real loopback transport. In-process `Probe` gates control order size, server work, cleanup and response fixtures. The checks cover overlap and queue admission, disconnect before a reply, a stop after receipt, a completed response before the price decision, late failures, strict reply handling, invocation isolation and shutdown. Watchdogs bound stalled tests. No elapsed-time threshold determines correctness.
