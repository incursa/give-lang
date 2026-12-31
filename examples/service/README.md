# A service with three independent Give entries

From the repository root with .NET 10, run

```sh
mkdir -p tmp
./give package examples/service/Math.gv examples/service/Api.gv > tmp/routes.json
./give inspect-route tmp/routes.json Store.Api.Total
./give inspect-route tmp/routes.json Store.Api.Sale
dotnet run -c Release --project Experiments/RequestHost -- tmp/routes.json < examples/service/requests.txt
```

The complete units are [the math library](Math.gv) and [the API](Api.gv).
A unit starts with one namespace. Direct imports bring in public functions by
short name. Other functions stay local. Imports must be unambiguous and acyclic.
The compiler checks each body once in a build and stores a separate plan for
each function, including private helpers. Visibility controls name lookup and
entry selection. Anyone who can read the package can inspect its contents.

The [host](../../Experiments/RequestHost/Program.cs) links the public routes once.
Each input line contains `route|policy|body|header`. The host frames and splits
the line eagerly, then parses integers only when the selected graph requests
them. The policy string exercises success, denial and cancellation. A real
server would supply its own admission policy, transport, request lifetime and
a shared identity for each ordered receiver. This fixture trusts its package and runs one request at
a time. It implements neither HTTP nor authentication.

| Route | Required work | Optional work |
| --- | --- | --- |
| Total | Authorize, read the body, compute twice the price plus five, publish | Quote ignores its second argument, so Header is absent from possible demand |
| Sale | Authorize, read the body and publish a successful result | Discount reads Header only for a price above 100 |
| Status | Run the ordered policy hook before returning 204 | Neither field is parsed |

In the [fixture](requests.txt) the first three results are 85, 65 and 108.
The fourth request is denied before either field is parsed. A malformed
demanded header and a cancelled request do not publish. The final request
returns 47 and advances the shared publication count to four.

## What crosses a call

The compiler records a call as one activity. Each parameter aliases a caller
value until demanded. A new invocation has its own slots, guards and failures.
A read can stay dormant. An ordered operation can owe completion even if its
value is unused. A guard still controls whether the operation occurs. Every
host signature must pass linking, including a read the library never demands.
Inspect the `requirements` and `hostCalls` arrays to see the difference.
Runtime authorization belongs in an explicit guard or ordered obligation.

This package path accepts built-in owned values, checked integer operations,
pure helper calls and directly declared entry hooks. An effectful function
cannot be reused as a pure helper. Use a [pinned module](../periods/) for retained record definitions or [a scalar library](../billing/) for validated record handoffs and refinements. The runner coordinates conflicting callbacks within one
link. Independent links sharing receivers must also share an effect domain. Package limits include 64 units, 1,024
declarations, 256 slots per plan, call depth 64 and 16 MiB on the wire.
Bounded graph size does not bound the total number of dynamic invocations.
There is no cross-request memoization or rollback of completed effects.

The [source checks](../../Experiments/LanguageChecks/PackageChecks.cs) cover incremental
builds, private names and serial completion. The [entry checks](../../Experiments/EntryChecks/)
exercise concurrent invocations. Run `python3 -B Experiments/RequestHost/check.py`
after building Library and RequestHost in Release for the end-to-end example.
