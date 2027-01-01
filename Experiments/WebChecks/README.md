# Check the Kestrel host over HTTP

Run from the repository root on macOS or Linux with the .NET 10 SDK, ASP.NET Core runtime and Python 3.10 or newer. The client uses only the Python standard library.

```sh
python3 Experiments/WebChecks/check.py
```

The suite builds the Release host under a temporary directory in `tmp/`. It launches a separate process for each of `examples/apps/calculator.msf` and `examples/apps/quote.msf`. Each process compiles its program and binds to `127.0.0.1` on an OS-assigned port. No running server or fixed port is required.

- Seven concurrent calculator requests mix successful arithmetic with two zero-divisor failures. HTTP 422 must contain a drained failure report without a publication or output attempt. Invalid inputs instead produce HTTP 400, 413 or 415 problem details. The suite checks both sides of the 65,536-byte limit.
- Six concurrent quotes exercise two retail cancellations alongside four bulk requests that must retain their own supplier reads. The sum of the six reported run durations must exceed the elapsed client interval enclosing them. This detects overlapping requests, assuming accurate monotonic clocks. A heavily stalled test runner can obscure overlap. The comparison makes no throughput or CPU parallelism claim.
- Both hosts must exit successfully on SIGINT. For the final quote, the client waits for HTTP 100 Continue, signals the host and then sends the body. The admitted request must still return 56 with a complete trace. A forced cleanup cannot pass the shutdown check.

The checks cover the local HTTP contract and process lifetime. They use the example timer providers and do not exercise deployment infrastructure or live supplier services.
