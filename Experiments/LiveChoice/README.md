# LiveChoice

A standalone .NET 10 experiment for observing a returned integer while independent work is still pending. Run from the repository root with the branch-return compiler and sample integrated.

```sh
dotnet run -c Release --project Experiments/LiveChoice -- examples/typed/branch-return.msf
dotnet run -c Release --project Experiments/LiveChoice -- examples/typed/branch-return.msf fail
dotnet run -c Release --project Experiments/LiveChoice -- --test
dotnet run -c Release --project Experiments/LiveChoice -- --test examples/typed/branch-return.msf examples/typed/branch-consumer.msf
```

The first command compiles the file with the repository compiler and verifies its graph. Each permitted read invokes an asynchronous host callback. The demo holds those callbacks on one shared task, prints the result and drain states, then releases the host with an integer (default 0) or a modeled failure (`fail`). There is no external I/O provider. A modeled failure is an observed program outcome and exits 0. Invalid files, unsupported graphs and assertion failures exit 1.

For the sample, `main/second` starts before the decision. The unmodified file publishes 1 while that read is unresolved. Its late failure stays in the drained report. Try changing the number to 10 in a copy of the file.

| Number | Host release | Before release | Final result | Drained failures |
| --- | --- | --- | --- | --- |
| 1 | fail | 1 | 1 | main/second |
| 10 | 41 | pending | 41 | none |
| 10 | 0 | pending | blocked | main/answer/validated |
| 10 | fail | pending | blocked | main/second |

## Scheduling and limits

`Execution.StartVerified` launches one task per topologically ordered occurrence. It accepts a verified Flow v1 with 1–256 nodes and one output named `result`. Supported operations are const, copy, wrapping add, signed less, check, fail, select and read. Unsupported operations (including write and opaque) and resource order edges are rejected before any read starts. Repeated reads on one resource therefore require a different runner. Keep the graph unchanged until drain.

Each task checks outer guards first. It waits for successful or skipped serial predecessors and the values it actually consumes. A select follows its condition and only the selected input. A known blocker can settle even while another dependency is pending. The graph's explicit success edges carry serial sequencing across branch bodies. The runner introduces no call-wide wait.

`Result` represents only the output producer. `Drained` waits for every node and retains all original failed occurrences sorted by ID. Host exceptions are observed and represented as failed reads. Blocked dependents do not duplicate those failures. A held read can keep drain pending indefinitely, so the host must settle each started task. This experiment has no cancellation or retry policy.

The first test command uses hand-built graphs and can run before the grammar changes are integrated. The second also exercises the compiled sample, varying the number literal in memory. Tests drive independent TaskCompletionSource gates with asynchronous continuations. Assertions inspect state before release or await explicit signals. A 30-second watchdog only catches hangs.

With both example paths, the test also compiles the downstream addition. It independently gates two reads, releases them in both orders and checks the result and retained faults across 24 cases. The ordinary demo uses one shared gate.
