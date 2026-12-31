# Quote callback parity

## What belongs to .NET

Give specifies which effects may run, their dependencies and the observable results and failures. The .NET host also accepts arbitrary CLR delegates. It must preserve how earlier CLR exports isolate those delegates, restore ambient state and report cancellation. A notification from an `AsyncLocal` can change what the next provider sees or cancel a call. This is a CLR interoperability constraint. Its tests and mitigations belong to the .NET emitter and runtime. It imposes no new rule on Give programs, the portable model, shared optimizations or other deployment targets.

## Reproduction

This non-timing check exercises the [service export](../../Benchmarks/MatchedNext/Service/Quote.msf) with local test callbacks. Build from the research root using .NET 10. Use a new directory for each revision to keep generated assemblies separate.

```sh
export DOTNET_PROCESSOR_COUNT=2
work=$(mktemp -d)
mkdir "$work/feed"
dotnet build Experiments/Library -c Release -m:2 -nr:false --source "$work/feed" -p:NuGetAudit=false
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll build \
  Benchmarks/MatchedNext/Service/Quote.msproj.json "$work/lib"
dotnet build Experiments/ServiceParity -c Release -m:2 -nr:false --source "$work/feed" \
  -p:NuGetAudit=false -p:RuleDir="$work/lib" --artifacts-path "$work/check"
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" > "$work/results.jsonl"
```

The check verifies the loaded DLL digests against the accompanying `api.json` and writes the digests to stderr. Keep the library directory, the source revision and the JSON lines together. Compare two successful runs with `cmp` on their results files. Check the process exit code first. A failure can leave a partial file.

The reference binds the original nine slots and three completion roots directly to `AsyncFrame`. A separate set of expected outcomes checks each implementation, including the unchecked addition in this CLR export. Each of 40 scenarios runs with tracing off and on. The observations cover gate decisions, factor and receipt arguments, faults and cancellation at each provider, task status, callback order and trace phases. An explicit pending task at each stage checks that no downstream call runs before release and that caller cancellation still drains an admitted callback. A later provider failure must retain its original exception. Additional assertions check synchronous null binding errors and isolation of overlapping invocations with identical arguments and providers.

These are bounded differential tests of this export. The reference and generated assembly use the runtime shipped together, so keep the earlier revision's output as an independent comparison. Passing cannot establish equivalence for all providers or prove that a particular lowering was selected.

## Cancellation and execution context

[Boundary checks](BoundaryChecks.cs) run before the 80 observations. A custom sequence requests cancellation immediately before calling each read API. The call must return a canceled value task without entering the provider or throwing synchronously. A matching provider cancellation must preserve the actual exception, including when thrown before a task is returned. Foreign cancellation must retain the cause inside an invalid-data failure.

These controls also observe the trace from an `AsyncLocal` change handler. On a completed callback, restoring the caller must expose the settlement phase. On a suspended callback, the initial restoration shows only the start. The provider's execution context must flow to the code that awaits its reply even when the provider changes the synchronization context. A one-shot notification cancels either on completed settlement or when the suspended provider context is re-entered. In both cases lookup and publication must remain dormant. This also runs without tracing for the suspended case. The test checks the caller's context directly and does not prescribe a thread or number of scheduler transitions.

An additional gate suspends without changing either ambient context. A foreign caller settles it. A one-shot notification writes 67 as the gate resumes. The following lookup and publication must still see their saved factor of 4, making `Quote(37)` return 3037. Two more cases request cancellation during that notification. The first returns a successful gate reply and forbids downstream calls. The other faults the gate with a matching cancellation and checks exception identity. All three cases run with tracing on and off and with both default and queued task continuations.

## CLR provider lifetime

After building as above, run the optional lifetime control in a separate process.

```sh
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" --lifetime
```

A gate returns a pending task without changing its ambient context. A foreign caller completes it. In the installation case an `AsyncLocal` notification sets a derived synchronization context as the gate resumes. A queued lookup waits until the original completion call unwinds. Each quote must return 3037.

The check observes eight provider targets through weak references after forced collections with completed export tasks held and again after dropping those tasks. Exit 0 means all targets were collected in both phases. Exit 2 identifies a full cohort retained only while the completed tasks are held. Other nonzero counts give exit 1 for review, since a worker can still be unwinding. Compare fresh processes against the reference on the same CLR. This observation concerns object lifetime on .NET. It makes no portable scheduling or cost claim.

## Interleaved context transfers

Run the optional transfer check in its own process after the same build.

```sh
dotnet "$work/check/bin/ServiceParity/release/ServiceParity.dll" --transfer
```

Each group of four requests suspends at all three providers. A foreign caller releases the holds in different orders. A one-shot notification changes the payload on each resumption and can install a synchronization context or suppress flow. Some lookups also change their own context. Publication succeeds, fails, faults with matching cancellation or replies after cancellation. The check observes inputs, caller isolation, pending work, exact provider exceptions and the complete trace. The wait limit detects stalled tests.

The 24 combinations of notification behavior, tracing and continuation options each run four groups, for 384 requests. Each output row reports live receivers, payloads, execution contexts and the three delegates in gate, lookup and publication order while completed tasks remain held. Any nonzero count exits with status 1 for review. A worker can still be unwinding, so replay in a fresh process on the same CLR before attributing retention to the generated code.
