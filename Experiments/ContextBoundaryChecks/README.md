# CLR provider context checks

Run from the repository root with the .NET 10 SDK.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/ContextBoundaryChecks -c Release -m:2 -nr:false
dotnet Experiments/ContextBoundaryChecks/bin/Release/net10.0/ContextBoundaryChecks.dll
```

The test drives the public integer sequence API, including the inline success branch of a generated caller. Run ServiceParity separately for emitted Quote code. Both the original sequence and the isolated activation variant should pass this suite.

## Deployment choice

The unobserved helper checks `RuntimeFeature.IsDynamicCodeCompiled`. On the measured .NET JIT it uses explicit provider activation. Native AOT uses an ordinary async provider method. Both preserve a provider boundary and a separate export continuation. Neither consults the provider name, rate of completed calls or apparent absence of ambient data. [The deployment probe](../../Benchmarks/ServiceVariants/Tier20/) records which implementation actually ran.

## What can be removed

Each emitted call has a fixed arity. Unary activation needs one typed reader and one operand. Binary activation needs one typed reader and two operands. Once that reader has returned its task, the untraced settlement code needs only the task and invocation token. The activation variant encodes this distinction in the types. The settlement method has no reader, import name, slot or export parameter and cannot issue a second call. The task, captured context or enclosing export can still retain provider state.

Trace availability, task completion, foreign cancellation, and whether admission remains allowed are runtime facts. The activation variant uses the .NET async builder to isolate the synchronous part, even with suppressed flow. It classifies immediate outcomes before restoration and starts the ordinary async settlement method inside the provider context for a pending read. It leaves the export continuation, traced path and independent admissions intact. No declaration of purity or apparent absence of ambient state licenses removal of a late-bound delegate's context boundary.

## Falsification controls

* Removing per-read isolation lets a callback change a sibling's synchronization context and local value, even when execution flow is suppressed. Restoration can request cancellation only after the unisolated export already succeeded.
* Directly awaiting an unchanged provider's raw task lets a notification during foreign completion mutate a second local visible to the next provider. The separate settlement continuation absorbs that mutation.

Both intentionally wrong lowerings are private test code. Further cases cover nested calls, pre-admission cancellation, cancellation at restoration and re-entry, held reads, null tasks, synchronous throws, settled and pending failures, and matching, foreign or unrequested cancellation. Assertions cover observable values, task status, exception identity, and trace order. These are bounded .NET 10 checks. They establish neither portable optimizer rules nor a performance improvement.
