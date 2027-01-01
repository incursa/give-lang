# Check HTTP supplier lifetimes

Run from the repository root with the .NET 10 SDK and ASP.NET Core runtime.

```sh
dotnet run --project Experiments/RemoteChecks -c Release
```

The checks use the public `QuoteHost` API from [Remote](../Remote). The host compiles [slow-quote.msf](../../examples/apps/slow-quote.msf) and runs its CIL with a real HTTP supplier on an ephemeral IPv4 loopback port. No endpoint, credentials or other service are needed. The server supplies 13 by default, so a bulk order of 10 must return 140 including handling. Echoing the manifest's 8 would produce 90.

Task gates control the number decision, the supplier response and server cleanup. The 15-second waits guard against stalls. No sleep determines a winner.

- **Admission.** With one slot occupied by the number read, a retail order drops the queued lookup before sending HTTP. A bulk order starts it only after the number settles.
- **Concurrent requests.** Hold three Kestrel handlers at once. One observes an actual abort, one sends a different valid rate and one sends HTTP 503. Hold all cleanup gates until the client requests have ended. Release them individually and check the independent output, failure and cancellation histories.
- **Races.** Decide after the supplier has settled, then after body acceptance while cleanup is pending. A stop in the second interval preserves the response. A cleanup fault fails the scope while retaining the retail price.
- **Errors and recovery.** Reject invalid rates, duplicate or extra fields, malformed JSON, incorrect media and a 1,025-byte reply. Accept a valid 1,024-byte reply on the same host.
- **Shutdown.** Stop admission while the last supplier is cleaning up. A new quote must be rejected and the admitted quote must finish before shutdown completes.

A passing run covers 18 quotes and 17 HTTP requests. A separate listener checks .NET 10 `System.Net.Http` request starts and stops, the loopback destination and single-use rate paths. It assumes this executable makes no unrelated HTTP calls. The suite also checks server cleanup and graph drain independently. These results cover the selected interleavings and local supplier contract. They do not establish remote rollback or cancellation guarantees for other services.
