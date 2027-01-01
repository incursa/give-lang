# Sequential CLR tracing checks

Run these checks from the research root with the .NET 10 SDK.

```sh
dotnet build Experiments/SequenceTraceChecks -c Release -m:2 -nr:false
dotnet Experiments/SequenceTraceChecks/bin/Release/net10.0/SequenceTraceChecks.dll
```

The test compiles the service Quote and MatchedMore Directory and Balance sources together with a binary provider example. It compares two emitted images for determinism and exercises the generated delegates. Balance must retain its distinct [two-admission path](../ServiceParity/Dual/README.md). The sequential optimization cannot serialize these independent reads.

The IL check decodes instructions at their boundaries. Each sequential export captures the ambient observer once after validating every callback. The fast entry still loads the names needed by synchronous null checks. The export name is loaded only on the traced path. Each private frame carries two methods generated from the same plan. The untraced method has no string loads and its integer immediates match the traced method after excluding the trace slots. The test checks direct helper calls and, where present, their C# async state machines for trace dependencies. It does not inspect JIT or native code.

The two authorization distributions each use 2,048 requests with both trace settings. Directory changes tracing in a reentrant call and replaces the ambient scope before releasing the outer call. A binary provider suspends across cancellation and then fails or acknowledges cancellation. These bounded cases supplement the async export and service parity checks. New assemblies need the matching runtime. Existing implementations of IAsyncSequence keep their original entry point.
