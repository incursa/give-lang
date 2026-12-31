# Choosing and checking a computation model

Build with .NET 10 from the repository root. The optional Node check runs the browser host on a C# document with a single ordered callback. The empty Wasm module needs no kernel exports. Neither check uses a source language or compiler.

```sh
dotnet build -c Release -m:2 Experiments/ModelChecks
checks=Experiments/ModelChecks/bin/Release/net10.0/ModelChecks.dll
dotnet "$checks"
dotnet "$checks" --browser | node Experiments/ModelChecks/browser.cjs
```

[LineChecks](LineChecks.cs) and [ByteChecks](ByteChecks.cs) construct immutable
values directly. They change published arrays from concurrent callers and
host callbacks, then recheck the saved program. [Line framing](../ModelLanguage/Format.md#frozen-lines)
also covers an empty list, one blank item and failed admission of dormant data.

## Reading and writing a plan without reflection

Run `dotnet "$checks" --filter plan-document` in its own process. It disables
reflection-based JSON serialization and checks the generated metadata for
`monad.computation.v1` through `v8`. The same checks run with the normal
settings under `--filter independent`.

[PlanDocument](../Computation/PlanDocument.cs) writes verified bodies and
reconstructs the completion roots and ordered predecessors on read. The
legacy reader and writer keep producer-defined operation names opaque.
Use those entry points explicitly for a generic graph. A checked reader
must still reject a document that understates its required version.
The enclosing entry or scalar profile checks the operation signatures.

## Check a large compiler model without source

Run `dotnet "$checks" --filter compiler-scale`. This constructs a package
with the browser compiler's two ports, 1,025 reachable definitions, over
32,000 activities and 32 levels of owned records. The fixture echoes
UTF-8 so both runners can check the result without a reference compiler.
The full `independent` group includes this check.

The model sees a bounded tail transfer as a counted step and a generic use
as a call with concrete types. The check verifies visit exhaustion, a
length check in the last helper, nested field owners and a guarded optional
payload. It reads the tag without demanding the payload and observes a
division fault only on the selected path. Altered documents exercise
direct and mutual call cycles, mismatched specializations, stale owners,
invalid projections, guard escape and the record depth limit. An oversized
input checks the 16 MiB package limit.

This tests the saved representation. The source compiler must separately
recognize and lower the corresponding Give constructs.

## Verify a saved Give compiler

Use the two-export `browser.json` entry package from the Give browser
compiler experiment. This check uses the model reader and runners only.
It needs neither the compiler sources nor a reference compiler assembly.

```sh
dotnet "$checks" --filter compiler-model
dotnet "$checks" --verify-compiler browser.json
dotnet "$checks" --verify-compiler browser.json --exercise
dotnet "$checks" --verify-compiler browser.json --compare-samples
```

The first command builds a small independent fixture with the same ports.
It echoes UTF-8 through a guarded byte column and uses a counted step for
the diagnostic result. It checks ownership, selected and skipped failures,
recovery, incorrect signatures, hidden host calls and incomplete bodies.

The second command verifies the saved package without executing it. The
browser compiler uses a closed `give.entries.v20` package with two exports.
`Browser.main(text)` returns bytes and `Playground.ErrorOffset(text)` returns
an integer. Both must link without host bindings. Even private bodies must
be pure and reproduce their recorded fields when written again. JSON object
key order and whitespace can differ. This last check catches an omitted
effect label that the general reader could otherwise default to pure.

Add `--exercise` for a trusted package to run both exports in checked and
prepared execution. The check compares output bytes, the WebAssembly header,
UTF-16 error offsets and recovery after bad input.

Use `--compare-samples` on trusted build artifacts to replay the whole
sample set. If the browser compiler build supports `-ArtifactsPath`, keep
`browser.json`, `sources.json` and the emitted `.wasm` files together in
that directory. Each sample supplies source text, a local image filename
or null, and a UTF-16 offset. Both execution modes must reproduce the
saved bytes and return -1 for success. A refusal must return no bytes
and match the recorded offset. The check rejects missing, altered or
truncated images and image names that point outside the directory.
It checks the manifest for duplicate image names before opening any
image, including names that differ only by case.

All four commands disable JSON reflection. Neither execution check runs
the generated WebAssembly or proves the compiler correct. Run the browser
tests separately to check how the modules behave.

## Run language probes through a saved compiler

Use [compiler-language.cjs](compiler-language.cjs) with Node and a trusted
compiler package. The script needs the built ModelChecks executable and its
runtime dependencies. It supplies fresh Give programs and expected answers
itself. It needs no application sources, model-building compiler, saved
sample directory or browser host.

```sh
node Experiments/ModelChecks/compiler-language.cjs "$checks" browser.json
node Experiments/ModelChecks/compiler-language.cjs "$checks" browser.json recursion records
```

The first command requires all four groups and a combined program.
The second selects two groups for a narrower compiler. Each run checks a
control program before and after rejected edits. A refusal of a required
valid program fails the check.

| Group | Examples |
| --- | --- |
| `recursion` | A bounded tail call with 65,537 transfers, simultaneous argument updates, overflow and invalid cycles |
| `records` | Nested projections through a call, skipped and selected division faults, and incompatible nominal types |
| `generics` | Explicit and inferred arguments, distinct closed types and a body that assumes an undeclared operation |
| `optionals` | Absent and present values, present zero, a selected payload fault and invalid member access |

The script invokes `--verify-compiler FILE --compile-probes` with a JSON
array of source strings on standard input. The verifier checks all bodies
first. It compares checked and prepared bytes and UTF-16 offsets for each
string and writes one JSON array of `image` (base64) and `offset` values
after the batch succeeds. Node then validates the import-free modules and
checks both `run` and `main` against the expected values and faults.
The cases provide bounded evidence about the tested compiler.

## What can I compose?

| Model | Unit of work | Contract at the boundary |
| --- | --- | --- |
| [Plan](../Computation/Plan.cs) | One invocation of 1–256 topologically ordered activities | The host supplies the operation vocabulary, types, providers and scheduler. [PlanDocument](../Computation/PlanDocument.cs) checks derived roots and ordering edges. Group claims require v2. |
| [MapPlan](../Computation/MapPlan.cs) | One item Plan per input, results in input order | A closed pure integer graph or one synchronous unary pure or stable read capability. The host chooses workers and owns representations for nominal types. |
| [StreamPlan](../Computation/StreamPlan.cs) | One recognized nine-activity Plan per byte item | Four distinct providers. Pure projection and guarded transform surround an ordered decision. Commit uses a separate ordered resource. The runtime owns iteration and admission. |
| [PrefixSearchPlan](../Computation/PrefixSearchPlan.cs) | A three-argument Pair Plan and four-argument Decide Plan | Pure integer subset excluding division, remainder and After. The search engine checks actions as prefixes expand. [Search CIL](../Library/Cil.Search.cs) limits each rule to 32 slots and 64 expanded occurrences. |
| [RangePlan](../Computation/RangePlan.cs) | Two named pure prefix operations over stable bytes | Reset identifies independent regions. Cut returns positive record lengths within a region. Only its last record may be shorter than Minimum. The host must establish independence. |
| [SegmentPlan](../Computation/SegmentPlan.cs) | Borrowed fixed-width byte groups, reduction, maps and filters, optional Take and original output ordinals | Versioned binding, fixed tail policy and per-stage arithmetic. [Execution checks](../PipelineChecks/CollectionAdversary.cs). |
| [PipelinePlan](../PipelineChecks/) | One range source, decoder, ordered integer filters and maps, optional global Take and reduction | Borrowed synchronous operations and closed integer graphs. One result after successful completion of the demanded prefix. |

General application composition, shared typing and demand remain incomplete. Pipeline covers an ordered path from stable bytes to a sum or histogram. The [records host](../RecordRunner/) can partition this path at LF boundaries for two stateless decoders. The partition proof belongs to those bindings. Independent Map, Stream and Search plans still require host orchestration when used together.

## Before running a plan

1. Check structure and then bind the entire target vocabulary, including dormant arms. An integer Add with one operand can round-trip through PlanDocument. Map rejects it. A declared read must match the binding's effect. The host remains responsible for provider behavior, type representations and resource aliasing.
2. Demand the result and final ordered occurrences. Honor resource predecessors before testing guards, including on skipped paths. Check guards outermost first, then After. A skipped After predecessor is neutral. A failed one blocks progress. Select demands its predicate and chosen arm. Independent reads have no implied resource ordering. These rules govern one invocation. Separate calls need explicit shared coordination for mutual exclusion, and partial effects have no automatic rollback.
3. Verify target support. The [terminal interpreter](../PlanRunner/Interpreter.cs) takes int and text and rejects grouped bindings. The [browser](../PlanBrowser/browser.js) checks operation signatures and resource identifiers independently. Use simple ASCII identifiers up to 200 characters for portable ordered resources. In snapshot `05897e8`, ungrouped `disk-1` round-tripped in C# and failed browser preflight. The current regression runs `disk-1` on both. Ungrouped keys are opaque well-formed Unicode strings with at least one non-whitespace character. Grouped keys remain identifiers. The browser keeps those two namespaces distinct.
4. Keep range providers total and input stable through enumeration. Indexed execution can detect a later invalid cut before the first yield. Streaming can yield earlier valid records first. The test checks rejection on full enumeration. Failure timing for an invalid provider is outside the contract.

## Evidence and limits

The C# checks cover grouped fan-in and tampering, invalid arity, guard escape, skipped and failed prerequisites, branch demand, callback preflight, stream recognition and a missing transform guard. A seven-byte range runs at one and two workers with 0, 16 and 64 index bytes. Two dense 256-slot search rules round-trip within the 1 MiB read limit. The former indented writer produced 1,678,317 bytes for that input. Compact output uses 299,790 bytes.

The browser check also verifies that a forged predecessor fails before a second call. This is bounded conformance evidence. The suite checks recognition and serialization for Stream and Search, and executes Map, Range and the optional browser probe. It does not enumerate schedules, verify provider purity or establish equivalence across all backends.
