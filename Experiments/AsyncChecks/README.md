# Compiled async export checks

Run from the repository root with a .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/AsyncChecks/run.sh
```

The runner builds the library CLI, emits `AsyncCases.dll` from [Cases.msf](Cases.msf), `MatchedFlows.dll` from [Flows](../../Benchmarks/MatchedMore/Flows.msf) and `Quoting.dll` from the [service Quote source](../../Benchmarks/MatchedNext/Service/Quote.msf), then compiles a C# consumer against those DLLs and the packaged `Monad.Runtime.dll`. It uses only local restore sources. Each run has a temporary build directory under `tmp`, removed on exit.

The nine general exports use one unary provider, `Supply(int, CancellationToken)`. Each gated call reports its argument and token, then waits for the test to release its own reply. The 32 cases check these observable rules.

- **Isolation.** Sixty-four overlapping calls share one export plan. They each get their own provider, argument, token, computation and trace. Canceling one in three leaves the others running.

- **Sharing and admission.** Reusing a value makes one call per invocation. Two independent calls with equal arguments both run. A consumer waits for its entire argument. A serial successor requires success even when it ignores the preceding value. An unselected supplier stays dormant, including one declared before the conditional.
- **Drain and failure.** Admitted siblings settle before the export finishes. A synchronous exception still permits independent work. Two failures produce an aggregate in operand order. The fixture declares the right operand first and releases providers in either order. Independent occurrences can throw the same exception instance. A shared failure reaching both sides of a diamond counts once.
- **Cancellation.** Only a requested invocation token acknowledges cancellation. Foreign tokens and unrequested cancellation preserve the cause inside an `InvalidDataException`. A late cleanup failure remains observable after caller cancellation. A stopped or failed predicate cannot authorize a branch.
- **Depth.** One parameter and 255 dependent reads fill the 256-slot graph limit. The 128th callback suspends. The test checks successful resumption and cancellation before its reply.
- **Caller restoration.** The [paired Balance measurements](../../Benchmarks/OperandSuspension/Slot33.md) cover both suspension patterns. The operand activation admits both providers and starts the join before suspending. Only the two tasks, awaiter and builder travel in its continuation. [BoundaryOrderChecks](BoundaryOrderChecks.cs) places the caller's sixth context restoration on each side of completion. Cancellation on that restoration must wait for admitted operations to drain and retain the caller's token. Completion first preserves the original value. The checks exercise each pending side and both release orders, with and without tracing, flow suppression and synchronization context changes. They control the order directly because an asynchronous release can otherwise race the caller's return.
- **Sequential service path.** Direct `AsyncSequence` controls check completed and pending providers, fault identity, cancellation after cleanup, trace order and isolation of synchronous provider changes to `ExecutionContext`. The emitted Quote export checks denial, three completed callbacks, suspension at lookup, read and arithmetic failure, and cancellation before publication.
- **Independent reads.** [PairShapes](PairShapes.msf) exercises separate and reversed operands. Guards, serial dependencies, extra completion roots and shared reads stay on their original paths. Balance checks both admissions, failure order, late faults, cancellation and tracing. Nested notifications during context restoration test cancellation and the ambient state visible to the caller and the second provider. Each export shares one immutable descriptor with its operation, import names and slot numbers. The checks verify its identity across completed and pending calls, use results outside the small integer task cache and exercise the original `AsyncIndependent.Run` entry point.

A 15-second watchdog per case detects stalls. No provider uses a delay or a network service. The cases exercise specific reply orders and task outcomes. They do not enumerate thread schedules, test every CLR signature, or measure transport cancellation.
