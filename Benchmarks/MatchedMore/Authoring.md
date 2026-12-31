# What it took to author the three workflows

These observations come from [the source](Flows.msf), [its CLR manifest](Flows.msproj.json), [the host](Driver.cs) and [the measured graph](evidence/b5eb9f9.api.json). I used the existing .msf library emitter to exercise the exact CLR callback ABI under JIT and Native AOT. The [current Give service package](../../examples/service/Api.gv) already has source-level read and ordered declarations. The main friction was moving from a Give function to a safe, tested host binding.

## 1. Keep the provider names at the call site

Directory takes an account and calls Resolve, Fetch and Badge. All three have the identical CLR type `Func<int,CancellationToken,Task<int>>`. The generated method takes them in manifest order. A caller can swap two and still compile. The public source signature looks like a synchronous integer function. Whether it returns a Task and which delegates and token it needs are facts in the expanded manifest and emitted API. A helper edit can change the binding.

I declared five read signatures in JSON, wrote separate C# delegate signatures for Directory and Balance and mapped each callback position by hand. The independent Python model caught any difference in arguments and replies. A normal user should not need a second implementation for that.

**Suggested first change.** Carry named source-level provider declarations through to the compiled library tooling. Generate a typed binding or named-argument call example per export. Show the final signature, dormant providers and any signature change in editor inspection. Reuse the existing .gv declaration vocabulary. A useful acceptance case is to transpose Resolve and Fetch and have the typed binding reject the substitution before execution.

## 2. Make dependency and failure behavior visible in the authoring tools

Both async functions have four graph nodes and ordinary local variables. Resolve → Fetch → Badge is strictly dependent. Asset and Offset both consume the original account. Source order alone cannot tell a reader whether the second provider must wait, may overlap or is skipped after a fault. The graph does contain this information.

I used C# TaskCompletionSource to hold a result. On Directory only Resolve could have started. On Balance both reads had to start, even after one faulted. The held-left and held-right probes produced opposite failure arrival orders but both surfaced first+second. The C# reference had to explicitly retain both faults. An ordinary await on WhenAll exposes only one exception directly. The tests separately checked that a pre-cancelled call reached no provider.

**Suggested second change.** Add a compact dependency view alongside the existing compiler strategy. Explain the relevant source expressions, the values that gate a callback, which failures suppress later calls, and which obligations must finish before returning. A test-provider fixture could support hold, release, fail and assert-started operations without requiring users to write a CLR scheduler. Keep task construction and transport in the host.

## 3. Specify data and error boundaries where they affect the caller

Labels uses ordinary library operations. Matching its observable behavior required the C# reference to snapshot both public byte boundaries with Library.Validate, decode strictly, honor the library whitespace set, split CR/LF/CRLF, sort by UTF-16 ordinal order and join with LF. The Python oracle needed UTF-16 big-endian sort keys. Plain Unicode code-point ordering can disagree. The invalid UTF-8 and oversized cases surfaced as InvalidDataException text, so the host and oracle had to agree on exact messages.

**Suggested third change.** Include snapshot ownership, concrete limits, text ordering and stable failure identifiers in the export contract. Let tests assert an error identifier and source operation separately from display text. Keep the byte-for-byte output and unchanged-input checks. A short sample using mixed line endings, whitespace and non-BMP labels would demonstrate the contract.

## Limits of these findings

The selected CIL library path, service packages and record pipelines have different front ends. These observations do not imply that every Give profile lacks a feature. The benchmark loop, balanced process ordering, clocks, allocation counters and evidence hashing are laboratory concerns. They are excluded from the language recommendations. I did not exercise external I/O, server lifetimes or distributed cancellation.
