# Give

Give is an experimental programming language for writing calculations that can
skip unused work and run independent operations in parallel. Its name stands for
Graph of Inputs, Values and Effects.

[Try a shipping quote in your browser](https://givelang.org/playground/?example=Shipping).
Open `Carrier.gv` to change a rate, then switch to `Desk.gv` to see how
the caller uses it. The [walkthrough](Experiments/ShippingQuote/README.md)
shows how to trigger an overflow and still get a standard quote.

## Run a Give program

From the repository root, use a POSIX shell and the .NET 10 SDK.
The first run builds the compiler and runner. You can try
[Freight.gv](examples/learn/Freight.gv) without an editor extension.

```sh
printf 5 | ./give run examples/learn/Freight.gv -
```

Expect `"23"`. The first parcel costs 7 and the other four cost 4 each.
Try `printf 1` in the same pipeline and you’ll get `"7"`. The program first
needs the extra rate when it reaches the second parcel.
[Language 101](examples/learn/Language%20101.md)
shows how to test that by putting a failing calculation in the unused field.

With Python 3.10 or later available as `python3`, run the
[saved cases](examples/learn/Freight.gv.tests.json) with
`./give test examples/learn/Freight.gv`.

## Explore the language

For a guided editor session, start with [Welcome.gv](examples/learn/Welcome.gv).
On a Mac with the extension installed, double-click
[Open Give 101.command](examples/learn/Open%20Give%20101.command) and press
**⌘K V** in the guide for a formatted view. The
[offline walkthrough](GIVE_ROADMAP.md#language-basics) includes a
debugger exercise and a way to create a new project.

[Language reference](Experiments/DeveloperPreview/Language.md) · [Library API guide](Experiments/DeveloperPreview/Libraries.md) · [Debugger guide](Experiments/Editor/DEBUGGING.md) · [Language contract](Experiments/LanguageChecks/Language.md) · [Test requirements](Experiments/LanguageChecks/README.md#library-and-compiler-recording-requirements)

[Choose CIL, Native AOT or WebAssembly](Experiments/OfflineKit/README.md#build-the-shop-from-a-checkout) for the same two-file print shop.
You can also [compile a saved model](Experiments/OfflineKit/README.md#compile-a-saved-model) without the original source.
See the [compiler command contract](docs/decisions/0001-compilation.md#command-compatibility) for target selection and migration.

[Current implementation scorecard](GIVE_SCORECARD.md) · language coverage, performance, owners, evidence and next checks.

See the [roadmap](ROADMAP.md) for priorities, the [north star](docs/north-star.md)
for long-term direction, and [design notes](docs/design/) for open questions.
The [decision register](docs/decisions/README.md) connects settled choices to examples and tests.
The [application and scheduling log](GIVE_ROADMAP.md) keeps detailed results and limitations.

Try the [Console library lesson](examples/learn/ConsoleLibrary/README.md) to share a calculation across three programs. Save expected output and check what changes after editing the library.

Build [a library and its app](Experiments/LibraryDesk/README.md) to pin a stock lookup, check saved cases against your own data and debug a pending request in VS Code.

Try a [shipping quote](Experiments/ShippingQuote/README.md) to step through a library edit, inspect a pending read and cancel one of two requests.

Older examples and tools use the Give name. Existing assembly names,
wire schemas and `.msf` sources remain in use for compatibility.

The [extended vision](NORTH_STAR.md) includes proposed performance goals. The [Developer Preview brief](PERSISTENT_MODE.md) explains how to check a change.

Follow the [Developer Preview walkthrough](Experiments/DeveloperPreview/) to build, inspect and test a project, verify its portable bundle, and use a library in a service. See the [Give source reference](Experiments/DeveloperPreview/Language.md) for the rules. [Verify the preview from a clean copy](Experiments/DeveloperPreview/Release.md) or [rebuild the offline scorecard](Benchmarks/Preview/).

[Quote a print job](examples/learn/LabelStudio/README.md) to see why reading one field can succeed when computing the whole result would overflow. [Start a local service in VS Code](examples/learn/LabelStudio/README.md#run-the-vs-code-task) with **Tasks: Run Task** → **Give: Run Local HTTP**. Type `13` to send a request, change the price in a copy and rerun the task. The [HTTP guide](Experiments/Web/README.md) also covers pinned libraries.

Use `.gv` for new Give source files. The launcher looks for a matching `.gv.json` project beside the file. Older `.give` projects and the existing `.msf` research tools remain supported.

Try `./give analyze examples/give/Hundred.gv` to inspect a bounded fold and the overflow checks Give can prove redundant. [Run, trace and link Give programs](examples/give/), including checked decimal and UUID helpers. [Try record state and typed failures](examples/give/Window.gv) or [explore checked contracts](Experiments/RefinementChecks/). [Debug a scalar replay](Experiments/Editor/client/) in VS Code.

[Run the default and override example](Experiments/LanguageChecks/Dispatch.md), [check the Give Decimal library](Experiments/DecimalChecks/) or [inspect the benchmark history](Benchmarks/History/). The [migration checker](Experiments/LanguageChecks/Migration.md) identifies arithmetic changes before switching older projects to v3.

[Compose entry points from reusable graphs](Experiments/Computation/ApplicationBoundaries.md), [try receiver-relative operations](examples/give/Amounts.gv), [publish an owned record](Experiments/LanguageChecks/RecordPublication.md) or [build the offline performance scorecard](Benchmarks/Scorecard/).

Try the [Incursa.Types period and pricing ports](Experiments/IncursaTypes/), the [calendar and fixed-duration library](Experiments/TypesBcl/) or the [Platform lease and idempotency study](Experiments/PlatformStudy/).

[Run a service with independent routes](examples/service/), [connect Decimal functions with typed record ports](Experiments/RecordInputChecks/) or [combine both in a billing route](examples/billing/) and inspect which checks each call needs.

Read the [language contract and implementation ledger](Experiments/LanguageChecks/Language.md) for expression substitution, arithmetic, borrowing, effects and result validity. For new programs use [Give v3](examples/unified/). One binder checks scalar, text, record and collection helpers before the compiler chooses a plan. Signed arithmetic is checked by default. Older manifests and plans retain their arithmetic.

```sh
printf '12' | ./give run examples/unified/Bill.gv -
```

This prints `"3000"`. [Compare the same calculation with text input](examples/unified/Label.gv).

Try [a Give program](examples/records/Total.gv) from the repository root with .NET 10 and a POSIX shell.

```sh
printf '2\n-1\n8\n' | ./give run examples/records/Total.gv -
```

Expect `["20"]`. See [project profiles and portable record pipelines](Experiments/RecordRunner/) to export a plan, run it in JavaScript with optional WebAssembly stages or emit a CIL library. The [LogScan example](Benchmarks/LogScan/LogScan.gv) declares the whole classification pipeline in Give.

[Frames.gv](Benchmarks/Discovery/Frames.gv) groups a byte stream into fixed-width frames and returns the ordinal and percentage of each accepted frame. [Telemetry.gv](examples/segments/Telemetry.gv) applies the same borrowing contract to four-byte packets. [Packets.gv](examples/segments/Packets.gv) reads length-prefixed payloads, borrows a subrange and publishes the first two pairs. See [segments and checked arithmetic](Experiments/RecordRunner/#fixed-width-byte-segments) and [incremental plan checks](Experiments/IncrementalChecks/).

**Build the [VS Code extension](Experiments/Editor/README.md) locally.** With .NET 10, Node, npm and VS Code installed,
run `sh Experiments/Editor/try.command --calculator` from the checkout.
In a trusted workspace, click Run Console App, accept the three defaults and expect 42.
Press Q to exit. Debug App stops at the first input.

- [Project boundaries](Experiments/Architecture/) and the [cross-layer check](Experiments/Architecture/check.sh)
- [Language compatibility matrix](Experiments/LanguageChecks/) and [source-independent model guide](Experiments/ModelChecks/)
- [Log scan](Benchmarks/LogScan/) uses a [portable pipeline](Experiments/PipelineChecks/) with an ordered reduction emitted directly to CIL.
- [Traversal viewer](Experiments/PlanViewer/README.md#traversal-timelines) shows measured ranges, index memory and recursive work transfers.

Explore the [offline plan viewer](Experiments/PlanViewer/) with source-free plan JSON or run `inspect PROJECT [--stream EXPORT]` in the library CLI for source links and compiler decisions. The preview ZIP includes ready-to-open pages under `Plans/`.

Try `dotnet run -c Release --project Benchmarks/StreamPilot` for a [bounded stream](Experiments/Library/Streams.md) with two ordered resources. [PARSEC Dedup](Benchmarks/Dedup/) uses the same generated driver for classification and conditional compression.

Run from the repository root with the .NET 10 SDK. The console has no external package or service dependencies. The base evaluator uses an in-memory world. The application host adds console and browser input and output.

[Work areas](docs/work/README.md) · [Source notation](Experiments/DeveloperPreview/Language.md) · [Execution rules](docs/specs/execution.md) · [Validation](Experiments/LanguageChecks/README.md)

## Run the boundary and regression suites

`dotnet run -c Release --project Give.csproj -- test` runs the ten boundary
and adversarial suites alongside the existing checks. For a focused run use
`test-boundaries` or `test-boundaries --stress` as the final arguments.
The stress pass expands Unicode, damaged syntax, typing, effect, resource
history and graph tests. Keep minimized regressions in the normal pass.

## Run the CPU and application benchmarks

Read the [benchmark guide](Benchmarks/README.md) before running comparisons.
It describes the inputs, dependencies and publication restrictions for results.

- [PARSEC encoder clocks](Benchmarks/DedupReference/README.md#matched-encoder-regions) compare identical archives and verify the timer records independently.
- [N-Queens](Benchmarks/Queens/) compares [direct CIL traversal](Experiments/Library/PrefixSearch.md), generated predicates, C# and BOTS.
- [Managed](Benchmarks/DedupProfile/) and [upstream](Benchmarks/DedupNativeProfile/) stage probes explain how chunk discovery overlaps compression.
- [Stream traces](Benchmarks/StreamTrace/) attach observed work and buffer lifetimes to a compiled plan.
- [Map plans](Experiments/MapChecks/) exercise source-free pure and read-only collection operations. [File grouping](Benchmarks/Fclones/) binds these plans to real providers.

Run `dotnet run -c Release --project Benchmarks/Cpu -- --trace` for a generated CIL pair. [The lab guide](Benchmarks/README.md) covers the cross-language controls, offline trace viewer, checked PARSEC Dedup and read-only duplicate-file applications, upstream sources and attribution.

## Share an object across parallel calls

Run `dotnet run -c Release --project Experiments/ResourcePilot`. The [two-cursor library](Experiments/ResourcePilot/README.md) calls methods on one receiver. Two advances proceed independently. A snapshot claims both positions together. [Provider scopes](Experiments/Computation/Resources.md) enforce the same constraints when different invocations call the same object. A shared console can instead reserve a whole conversation.

Inspect a grouped callback in VS Code with **Give: Inspect CLR Calls** or run `dotnet run -c Release --project Experiments/Library -- plan Experiments/ResourcePilot/Rules/Cursors.msproj.json`. Look for `inputs`, `groups`, `predecessors` and `roots`. Try the [standalone scope tests](Experiments/ResourceChecks/README.md), [metadata checks](Experiments/ResourceContract/check.py) and [compiled Wasm checks](Experiments/PlanGroupChecks/README.md).

## Try the conversation

Run `dotnet run -c Release --project Experiments/Dialogue -- --trace` and enter a name and a city. The [rule](Experiments/Dialogue/Rules/Conversation.msf) has no serial block. Its [manifest](Experiments/Dialogue/Rules/Dialogue.msproj.json) places prompts and replies on the same ordered terminal. The greeting lookup can finish while you type.

Run `python3 Experiments/Preview/package.py` and open `tmp/Conversation.html` offline. Turn on **Hold lookup** and press **Restart**. Enter both answers, then release the lookup. The final message needs both answers and the greeting. Expand **View source** to see the program. With Playwright and Chromium installed, run `node Experiments/Preview/dialogue-test.cjs` to test the packaged page.

The [computation model](Experiments/Computation/Boundaries.md) separates values, branch conditions, permissions and completion. The library CLI emits a JSON plan. A [second producer and interpreter](Experiments/PlanRunner/README.md) can create and execute a plan without the language compiler. The [browser host](Experiments/PlanBrowser/README.md) schedules the graph and handles text. The [Wasm emitter](Experiments/PlanWasm/README.md) compiles integer operations. The [trace inspector](Experiments/PlanTrace/README.md) relates recorded callbacks to source. These are library experiments. Earlier application profiles still use their own graphs.

## Try the .NET preview

Run `python3 Experiments/Preview/package.py` and extract `tmp/Give-Preview.zip`. In that folder run `dotnet run -c Release --project Host`. [Edit a pricing rule](Experiments/Preview/QuickStart.md) and run again. The SDK project compiles changes to the library and links it into the C# batch processor. To run the same workload from this checkout, use `sh Experiments/BatchPilot/run.sh`.

The Health and Incursa.Types comparisons below require separate .NET assemblies.
You can run the Freight example and the [serial permission check](Experiments/SpecAttest/README.md) without those assemblies.

| Goal | Example |
| --- | --- |
| Watch two independent reads overlap, then compare serial | [Stock rule](Experiments/Preview/Stock/Rules/Stock.msf) · `dotnet run -c Release --project Experiments/Preview/Stock` |
| Generate a typed C# caller with distinct IDs and nullable inputs | [C# adapters](Experiments/Adapters/README.md) |
| Compare a real cache policy with Incursa.Platform.Health | [Health check trial](Experiments/HealthPilot/README.md) |
| Recover after losing a receipt | [Recovery across processes](Experiments/RecoveryPilot/README.md) |
| Build rules as part of a C# app | [MSBuild integration](Experiments/BuildIntegration/README.md) |
| Review a local .NET assembly for matching methods | [Metadata discovery](Experiments/ClrDiscovery/README.md) |
| Inspect per-order execution or trace a shared read | [Batch processor](Experiments/BatchPilot/README.md) and [callback trace](Experiments/ClrTrace/README.md) |
| Keep record types and nullable fields in C# | [Delivery](Experiments/RecordPilot/README.md) and [Incursa.Types](Experiments/TypesPilot/README.md) |
| Exercise local writes, retry and acknowledgment loss | [Write pilot](Experiments/WritePilot/README.md) |
| Compare async paths and check failure ordering | [Measurements](Experiments/AsyncBench/README.md) and [checks](Experiments/AsyncChecks/README.md) |

## Call across C# and Give

Run `sh Experiments/ClrInterop/run.sh` for a [two-way example](Experiments/ClrInterop/README.md). C# calls a compiled [pricing rule](Experiments/ClrInterop/Quotes/Quotes.msf) and supplies a JSON parser and an HTTP client method. A four-unit order skips both callbacks. Ten units need one local HTTP request. Compare `Pair` with `SerialPair` to see how ordering affects admission.

For a standalone .NET 10 project, run `python3 Experiments/Interop/package.py --quotes`. Extract `tmp/Quotes.zip` and run `dotnet run -c Release` inside the extracted folder. To measure a synchronous round trip against direct C#, run the [callback benchmark](Experiments/ClrBench/README.md).

### Call a self-contained pricing rule

Run `sh Experiments/Interop/run.sh`. The [shipping project](Experiments/Interop/Shipping/Shipping.msproj.json) compiles three source files into a .NET 10 library. A [C# app](Experiments/Interop/Consumer/Program.cs) references the resulting DLL and its small runtime. The first order costs 48 with a pending supplier rate. The second costs 140 with the supplied bulk rate. [Reuse the DLL](Experiments/Interop/README.md) or [inspect its export graphs](Experiments/Library/README.md).

To try the C# consumer outside this repository, run `python3 Experiments/Interop/package.py`. It creates and tests `tmp/Shipping.zip`. Extract the ZIP and run `dotnet run -c Release` there. Both the original Give sources and the C# caller are included.

## Watch a computation choose what it needs

Run `sh Experiments/DataLab/build.sh` with the .NET 10 SDK and Node.js. Open `tmp/data-lab/index.html` offline. Select **Quote · Parse outside** with Source `4`, Rate `bad` and Delay `900`. Compare Deferred, Prefetch and Eager. All three publish 48. Only Eager tries the bad conversion and fails at drain. For overlapping reads choose **Postage · Two suppliers** with Prefetch and select **Show cancellation**. Add Tokyo on a new line to see both suppliers finish.

[Browse the data programs](Experiments/Data/README.md) · [Use the browser inspector](Experiments/DataLab/README.md) · [Record a trace in VS Code](Experiments/Editor/DEBUGGING.md) · [Run against local HTTP](Experiments/DataRemote/README.md)

## Try a text program

Build the [offline Text Lab](Experiments/TextLab/README.md) with `sh Experiments/TextLab/build.sh` and open `tmp/text-lab/index.html`. Pick **Sort & deduplicate** and choose **View source** to compare the source with the operations in its WebAssembly module. Run the [same program on .NET](Experiments/Text/README.md) from the shell or the VS Code command **Give: Run Text Program**.

## Follow a real HTTP request

Run `dotnet run -c Release --project Experiments/Remote -- demo 4` to see the quote publish 48 while a [local HTTP supplier](Experiments/Remote/README.md) is still working. Repeat with 10 units to see why the supplier must finish. The [file experiment](Experiments/CommitBoundary/README.md) shows why canceling an acknowledgment cannot undo a committed write.

## Write and debug a program

[Launch VS Code](Experiments/Editor/README.md) and open [trip.msf](examples/apps/trip.msf). Try completing a half-written call. Then set a breakpoint on the car lookup and choose **Give: Debug App**. The [debugging guide](Experiments/Editor/DEBUGGING.md) explains the active reads, dependency jumps and how to inspect an uninterrupted recording.

## Try the same code in the browser and over HTTP

Run `sh Experiments/Toolbox/build.sh` and open `tmp/toolbox/index.html`. The [offline toolbox](Experiments/Toolbox/README.md) uses [four Give programs](Experiments/ComputedCloud/README.md) to convert colors and Unix permissions. JavaScript handles the UI and text conventions. The compiled programs perform the integer conversions.

Serve the same RGB conversion locally with [ASP.NET Core and Kestrel](Experiments/Web/README.md).

```sh
dotnet run -c Release --project Experiments/Web -- serve Experiments/ComputedCloud/rgb-pack.msf --port 5088
```

From a second terminal run

```sh
curl -sS -H 'Content-Type: application/json' -d '{"red":14,"green":165,"blue":233}' http://127.0.0.1:5088/run
```

The result is 959977, the packed value of #0EA5E9. Stop the server with Ctrl+C. It is a local research host. Each response includes execution details.

For a composed library example, build the [brightness tool](Experiments/Bcl/README.md). It calls ordinary typed helpers from [Core.msf](Experiments/Bcl/Core.msf). The generated file works in VS Code, the browser and the same web host.

## Run eight applications

```sh
sh Experiments/Apps/build.sh
dotnet tmp/apps/calculator/Apps.dll
```

Open `tmp/apps/index.html` to run the same applications in a browser. Start with Trip cost and watch the three one-second reads overlap in the live source. Try a two-read limit, then compare with the serial version. In Slow supplier quote, switch from 4 to 10 units to see when a five-second lookup can stop. See [console, browser and cancellation instructions](Experiments/Apps/README.md) or use the [macOS launcher](Experiments/Apps/try.command).

## Return before an input arrives

Open [branch-return.msf](examples/typed/branch-return.msf). Hold the caller's read, then try the same program with a failed read. Change the first number from 1 to 10 and repeat.

```sh
dotnet build -c Release
cli=bin/Release/net10.0/Give.dll
dotnet "$cli" pause examples/typed/branch-return.msf main/second
dotnet "$cli" explain examples/typed/branch-return.msf main/second
dotnet "$cli" pause examples/typed/branch-local.msf main/answer/second
dotnet "$cli" pause examples/typed/branch-consumer.msf main/second
dotnet "$cli" explore examples/typed/branch-consumer.msf 100000 2
dotnet run -c Release --project Experiments/LiveChoice -- examples/typed/branch-return.msf fail
dotnet run -c Release --project Experiments/Targets -- choice examples/typed/branch-return.msf tmp/choice
```

Open `tmp/choice/decision.html` locally to run the compiled decision in WebAssembly. The page lets you change either input, including a read that stays pending. See [Targets](Experiments/Targets/README.md) for the CIL and LLVM outputs, [LiveChoice](Experiments/LiveChoice/README.md) for a host with asynchronous reads, and [offline conformance](Experiments/SpecAttest/Choice/README.md) for the executable checks.

| Example at its initial number | Result while held | Outstanding work |
|---|---|---|
| [Caller starts the read](examples/typed/branch-return.msf) | 1 | Read still pending. A later failure remains observable. |
| [Read inside else](examples/typed/branch-local.msf) | 1 | None. The read was skipped. |
| [Caller adds 41](examples/typed/branch-consumer.msf) | 42 | Remote read pending. The modeled local read supplied 0. |

A typed function can end in `if (x < 10) { return 1; } else { return check(y); }`. The comparison takes an int reference on the left and either a signed integer literal or another int reference on the right, as in `elapsed < limit`. A bare int reference tests nonzero. Both arms require braces, can contain statements, and end in a scalar reference, integer or invocation. Both are type checked. Only the selected arm runs. Typed returns also accept signed integer arithmetic. General early exits and nested unlabelled returns are unsupported.

The graph represents the condition and both alternatives as explicit operands of `select`. A result needs the condition and the chosen value, plus any enclosing permissions. A serial caller can require the read to succeed before the call. `pause` withholds one modeled read and prints the trace and observations so far. Skipped and blocked reads settle even when held. Each command starts fresh. A partial schedule has no final reference comparison.

## Try three parameter contracts

Open [contacts.msf](examples/typed/contacts.msf). The same call syntax works for each contract. The sample returns 21.

| Parameter | Customer | Employee | Rule |
|---|---|---|---|
| Contact | Accepted | Accepted | A shape checks the required field names and exact scalar types |
| IVerified | Accepted | Rejected | A record must declare the interface and provide its fields |
| Customer | Accepted | Rejected | Only the named record qualifies |

Use one or more leading declarations such as `shape Contact { int Email; }`, `interface IVerified { int Email; }` and `record Customer implements IVerified { int Id; int Email; }`. Records are immutable. Supply references to their constructor in declaration order. Parameter projection uses member names, so an argument may have extra fields or a different field order. Field access uses `p.Email`. Views are read-only and expose only their declared fields. Each declaration supports 1 to 64 fields of type int or an int-backed nominal type. Record and view returns, methods, generics, mutation and nested records are outside this experiment.

In [independent-fields.msf](examples/typed/independent-fields.msf) fail the number lookup and inspect the separate mail write. Add `serial` to main and compare. To build an interactive offline demo and executable outputs for pure code, see [Targets](Experiments/Targets/README.md). The [offline parameter tests](Experiments/SpecAttest/Views/README.md) check the CLI against draft rules.

```sh
dotnet run -c Release -- explain examples/typed/independent-fields.msf main/number
dotnet run -c Release --project Experiments/Targets -- emit examples/typed/contacts.msf tmp/contacts raw
dotnet run -c Release --project Experiments/Targets -- demo tmp/contacts.html
```

## Compile text

Use UTF-8 files ending in `.msf` for the experimental frontend. Source commands also accept v0 JSON. See the [typed examples](#try-the-typed-examples-and-serial-ordering) for the syntax and execution rules.

```sh
dotnet build -c Release
mkdir -p tmp
dotnet bin/Release/net10.0/Give.dll tokens examples/text/sample.msf > tmp/tokens.json
dotnet bin/Release/net10.0/Give.dll syntax examples/text/sample.msf > tmp/syntax.json
dotnet bin/Release/net10.0/Give.dll check examples/text/sample.msf
dotnet bin/Release/net10.0/Give.dll compile examples/text/sample.msf > tmp/text-flow.json
dotnet bin/Release/net10.0/Give.dll verify tmp/text-flow.json sample.json
dotnet bin/Release/net10.0/Give.dll schedule examples/text/sample.msf fixtures/early-order.json
dotnet bin/Release/net10.0/Give.dll generate 20261211 4096 tmp/witnesses
dotnet bin/Release/net10.0/Give.dll replay tmp/witnesses/generated-v1-seed20261211-disabled-port.json
dotnet bin/Release/net10.0/Give.dll replay tmp/witnesses/generated-v1-seed20261211-missing-success.json
dotnet run -c Release --project Experiments/Lifetimes/Lifetimes.csproj
```

Start with [the sample](examples/text/sample.msf). Use `let` for named operations, `call` for helpers, and `return { field = binding };` for results. Write resources as literal names, as in `write(audit, pair.early)`. See [branches](examples/text/guard.msf) and [concurrent groups](examples/text/frontend-sharing.msf). Identifiers use ASCII letters, digits and underscores and cannot start with a digit. Keywords are `fn let call serial par if else return`.

`tokens` emits the original token stream with leading comments and whitespace. `syntax` adds the typed tree, recovery insertions and diagnostics. These inspection commands still emit JSON on input errors and exit 1. `check` and `compile` require clean syntax and binding, then lower and verify the graph. A compilation error leaves stdout empty. Spans are zero-based UTF-16 offsets. Displayed lines and columns start at one. `explain` and `schedule` include source positions for text inputs.

Reference `Compiler/Give.Compiler.csproj` from .NET 10 and import `Give.Compiler`. Use `SyntaxTree.ParseText(text, path)`, then `new Compilation(tree).Emit()`. Check `Success` before using `Source` or `Graph`. The CLI performs structural verification separately. Each emission owns fresh DTOs.

The [generated checks](Generated/README.md) write reduced negative controls to the requested directory. The [lifetime experiment](Experiments/Lifetimes/README.md) runs separately.

## Try the typed examples and serial ordering

Run from the repository root after the Release build.

```sh
dotnet bin/Release/net10.0/Give.dll explore examples/typed/order-summary.msf 1000 0
dotnet bin/Release/net10.0/Give.dll effects examples/typed/process-order.msf
dotnet bin/Release/net10.0/Give.dll explain examples/typed/process-order.msf main/receipt/validation/paid
dotnet bin/Release/net10.0/Give.dll explore examples/typed/process-order.msf 1000 3
dotnet bin/Release/net10.0/Give.dll query examples/typed/process-order.msf 11 25
mkdir -p tmp
bash Experiments/SpecAttest/Order/run.sh bin/Release/net10.0/Give.dll > tmp/order.evidence.json
dotnet run -c Release --project Experiments/ImportEffects/ImportEffects.csproj
```

[Order summary](examples/typed/order-summary.msf) uses three independent calculations. The 70 schedules include all six completion orders and give 21. The test suite swaps the goods and tax declarations and compares the complete sets of schedules.

[ProcessOrder](examples/typed/process-order.msf) uses three fallible writes to distinct in-memory resources. The injected payment failure must block shipping and confirmation. In a copy of the example, delete just the `serial` modifier and repeat the explanation. Now all three writes can be attempted independently. No payment, shipment, email or external call takes place.

- Prefix a typed function or a v0 `fn` with `serial` to require successful completion of each immediate statement before its successor. A named `serial steps { ... }` region applies that rule locally. A nested ordinary helper or `par` region retains its internal dependencies. A ready output can escape before the whole function finishes. A failed predecessor suppresses later attempts without rolling back existing writes. A same-resource ordering edge only requires settlement.
- Use one declaration style per file. The experimental typed form accepts leading declarations such as `type OrderId(int);`, return-type-first signatures, typed parameters and `var` bindings. Call helpers directly, without `call`. Pass references as arguments and use a plain or conditional return. The bound source names the scalar port `result`. The original `fn` form still supports multiple result ports.
- The only backing type is a signed 32-bit `int`. Wrap an integer reference with `OrderId(raw)` and extract with `value(order)`. The conversions become one-input `copy` operations after binding. Wrapping does no value validation. Nominal identity is checked in text before emission and erased in JSON. Run `check fixtures/typed/swapped-ids.msf` to see two expected MS3040 diagnostics. The syntax is provisional.
- `effects` lists each function's declared serial modifier, possible reads, writes, opaque effects and possible failure. It includes both branch arms and transitive calls. An opaque effect may touch additional resources. For text, this query stops after binding and works beyond the graph expansion budget. JSON inputs undergo their normal source validation. These summaries do not authorize reordering.
- The Bash runner checks all eight fault subsets in the unmarked, serial function and serial block variants. It writes evidence for seven [order requirements](Experiments/SpecAttest/Order/Case.csx) to stdout and leaves SpecAttest untouched. It expects the checked-in sample and uses the built CLI assemblies. Pass `--json` as the second argument to check the erased fixture separately. The [external effects experiment](Experiments/ImportEffects/README.md) tests host-reviewed metadata, completion and inaccurate providers in isolation.

## Inspect an unsaved edit

Run these commands after the Release build. `query` accepts **one-based** line and column numbers in the resulting document. Positions count UTF-16 code units. The optional edit file uses **zero-based** offsets and lengths in the original document. The command leaves both files unchanged.

```sh
dotnet bin/Release/net10.0/Give.dll query examples/text/sample.msf 9 38
dotnet bin/Release/net10.0/Give.dll query examples/text/sample.msf 10 38 fixtures/edits/insert-line.json
```

The first query resolves `pair.early` to the output declaration on line 16, column 14. [The edit](fixtures/edits/insert-line.json) inserts one comment line. The same reference then resolves to line 17, column 14. A literal resource, trivia, punctuation or EOF has no definition. Invalid source returns diagnostics with the syntax location, a null definition and exit code 1.

For library callers, use `tree.WithChanges(changes)` with ordered, nonoverlapping `TextChange` spans. Insertions at an identical start retain their order and precede a replacement there. Each edit batch fully reparses a fresh snapshot. Use `tree.FindNode(offset)` to inspect syntax. Reuse `SemanticModel.Create(tree)` for repeated `GetSymbolInfo(offset)` calls on that same snapshot. These APIs work without graph expansion.

## Run extended validation

```sh
dotnet bin/Release/net10.0/Give.dll stress-edits 20261211 10000
dotnet bin/Release/net10.0/Give.dll generate-text 20261211 4096
dotnet run -c Release --project Experiments/CompilerBench -- --check
dotnet run -c Release --project Experiments/CompilerBench -- --retention
```

The edit check compares each batch with independently reconstructed source and a fresh analysis. Generated text checks use two renderings per case, including varied whitespace and comments. Counts include repeated programs. The [benchmark instructions](Experiments/CompilerBench/README.md) describe the full phase measurements.

Run the [serial permission check](Experiments/SpecAttest/README.md) separately with `bash Experiments/SpecAttest/run.sh`. It compares the simulator with the reference interpreter and checks that removing a dependency lets a blocked write through.

## Run the original JSON demonstration

```sh
dotnet build -c Release
dotnet bin/Release/net10.0/Give.dll test
mkdir -p tmp
dotnet bin/Release/net10.0/Give.dll compile sample.json > tmp/flow.json
dotnet bin/Release/net10.0/Give.dll verify tmp/flow.json sample.json
dotnet bin/Release/net10.0/Give.dll schedule sample.json fixtures/early-order.json
dotnet bin/Release/net10.0/Give.dll explain examples/frontend-disabled-port.json
dotnet bin/Release/net10.0/Give.dll run examples/permissions.json main/steps/auth
dotnet bin/Release/net10.0/Give.dll explore examples/frontend-gates.json 100000 6
dotnet bin/Release/net10.0/Give.dll counterexample sample.json main/commit/save main/commit/gate tmp/broken.json main/delay
dotnet bin/Release/net10.0/Give.dll replay tmp/broken.json
```

The selected schedule publishes `early` before `main/delay`. The negative control removes the success requirement from the audit write. Replay should report `reproduced=true`, `canonical=false` and `matchesSource=false`. The write of 2 appears only in the mutated graph. A saved witness is also available at `fixtures/counterexample.json`.

## Supply inputs and interpret results

- Start with `sample.json` or a file in `examples/`. Use exact camelCase keys and unique identifiers. The entry function is `main` with no parameters. Name earlier bindings directly or use `callId.port`. Results are flat maps of signed 32-bit integers. Addition wraps.
- Use `const`, `copy`, `add`, `check`, `fail`, `read`, `write`, `opaque`, `call`, `if`, `serial` and `par`. Set `"serial": true` on a JSON function to order its immediate body. The default is false. A zero check fails. A nonzero condition selects the body. Branch locals stay private. Resource names are identifiers. Reads default to zero.
- Supply effect occurrence IDs after the input to inject failures. Use `schedule` with an ordered JSON array containing every node ID once, including blocked and skipped nodes. The default schedule takes the first eligible transition.
- `verify GRAPH` checks structure. Add the source path to check canonical lowering too. Output-map key order is ignored. Node and dependency order must match. `run` and `explore` compare observations with the source evaluator. `explain` shows one physical trace followed by the normalized observation.
- `explore SOURCE TOTAL_RUN_LIMIT MAX_FAULTS [WITNESS_FILE]` tries subsets of effect IDs in increasing size, then schedules depth first per subset. A complete result covers only those subsets for that source. Limits apply across all subsets. An optional output file records the first mismatch.
- Source expansion is capped at 1,024 steps and aliases per definition and expanded depth 128. Standalone JSON input depth is limited to 96. Witnesses allow depth 320 to accommodate nested text programs. Text parsing accepts at most 128 nested blocks. Schedule counts can grow factorially. Keep inputs small.
- Exit 0 indicates command success, including expected modeled failures and faithful replay of a negative control. Exit 1 indicates an input or execution error, 2 an unexpected semantic mismatch and 3 incomplete exploration. Test assertion failures also exit nonzero. Use `dotnet run -- --help` for all commands.

## Contributing

If you used an earlier toolchain, follow the [identifier migration](docs/decisions/0008-give-identifiers.md#migration)
before reusing build artifacts or editor settings.

Read [how to contribute](CONTRIBUTING.md) and the
[contributor agreement](CONTRIBUTOR-AGREEMENT.md) before sending a patch.
See the [code of conduct](CODE_OF_CONDUCT.md) and
[private security reporting instructions](SECURITY.md).

## License

The original Give code is licensed under the [Apache License 2.0](LICENSE).
See [NOTICE](NOTICE) for attribution and [third-party sources and notices](docs/third-party.md)
for the terms that apply to bundled data, adapted examples and other third-party material.
