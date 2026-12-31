# Where a computation belongs

[A bounded stream](../Library/Streams.md) repeats a verified item plan. The model retains separate ordered resources for decision and commit. The runtime controls admission and worker policy. The [plan binding](../StreamExecution/StreamBinding.cs) executes independently authored plans without a compiler.

The test for a useful intermediate representation is whether another producer can describe the same work and another executor can respect it. The compiler can discard names and braces after binding. It must preserve which outcomes are observable, which operations may run and what happens if a prerequisite fails.

The [same greeting](../ModelLanguage/Text.md) can be written in Give, in the textual computation language or directly in bytes. In each case the string is a pure value. Printing it requires the same ordered host call and completion edge. The caller supplies the console.

## Two questions on one terminal

In [Conversation.msf](../Dialogue/Rules/Conversation.msf), the first answer is a value used in the greeting. It supplies no argument to the second prompt. Both prompts and both reads still participate in **one conversation**. The [project](../Dialogue/Rules/Dialogue.msproj.json) assigns both callbacks to the same ordered resource, `terminal`. A different pair of callbacks could share the same resource.

```text
terminal    prompt name → read name → prompt city → read city → display
values                        │                         │          ↑
                              └──→ format greeting ←────┘          │
                                       ↑       └───────────────────┘
independent   greeting lookup ─────────┘
```

The first row shows permissions. The lower rows show data. The greeting lookup can start while a person is thinking. The host must make a prompt visible before reporting success. [Terminal.cs](../Dialogue/Terminal.cs) flushes the writer and handles end of input. The plan cannot infer either behavior from a method name or a string type.

* Dropping the returned value of `ReadLine` must still consume one line. Try `Pause`, which returns a constant. The last ordered operation is an additional completion obligation.
* For ordered A, conditional B and ordered C on the same resource, skipping B must preserve A before C. A failed prompt must prevent the corresponding input attempt. A guard excludes the operation and its otherwise unused arguments.
* A second resource can progress independently. A `serial` region additionally requires success across its siblings even when they use different resources. The [order probes](../OrderChecks/Orders.msf) exercise this distinction.
* An ungrouped resource orders a single invocation. [Grouped methods](Resources.md) also use provider-owned scopes across invocations. A host sharing one terminal across concurrent sessions must route each session to its own streams or arbitrate entire conversations. Locking individual writes still permits two callers to consume each other's answers.
* Losing interest in a value does not reverse an emitted line, consume input on the user's behalf or prove a remote payment failed. Cancellation requests and external acknowledgment need separate evidence. The [recovery experiment](../RecoveryPilot/README.md) depends on retained receipts.

## Reading the common plan

[LibraryPlanning.Create](../../Compiler/LibraryPlanning.cs) translates a verified, expanded export. [Plan.Create](Plan.cs) accepts activities directly, without a source document. It derives a `Previous` link for ungrouped ordered effects and a set of `Predecessors` for grouped ones. The plan has one result and possibly several `Roots`. The result and the last occurrence on every ordered resource or group must all settle before the invocation returns. Shared roots count once.

`plan.ReachableSlots()` returns a conservative set of slot IDs in plan order. It starts at every completion root and follows inputs, both selection arms, signed guards, serial prerequisites, previous uses and grouped predecessors. The [entry registry](EntryRegistry.cs) can narrow value inputs at a verified call using the callee's required arguments. The [library emitter](../Library/Cil.Lowering.cs) uses the full structural closure. Every operation still needs a valid declaration and signature, even outside this set. A trace is needed to distinguish one invocation's selected work from the possible paths.

| Relationship | Question it answers |
| --- | --- |
| `Inputs` | Whose values must be available? A selection requires its predicate and one arm. |
| `Guards` | Is this occurrence enabled? Signed tests are resolved outermost first. |
| `After` | Which explicit serial predecessors must have succeeded or been skipped before this enabled step can proceed? |
| `Previous` | Which earlier use of this same resource must settle before testing this step's guards? This preserves the chain across skipped operations. |
| `Roots` | Which outcomes still matter even if no expression consumes them? |

The common model validates structure and visibility. An operation's name and type label alone cannot establish that a target has a correct implementation. Check signatures and capabilities before admitting effects. The [reference interpreter](../PlanRunner/PlanRunner.csproj) and the compiler depend separately on the model. The compiler retains file-local origins. A generated DLL can encode dependencies directly without linking the compiler or interpreting a syntax tree.

## From a plan to an application

| Scope | Lifetime | Owns |
| --- | --- | --- |
| Definition | One compiled revision | Verified plans, operation signatures, declared resource names and optional source maps. |
| Application | Host startup to shutdown | Entry points, capability bindings, actual resource identities, shared provider budgets and a policy for accepting new work. |
| Invocation | One terminal conversation or HTTP request | Arguments, per-occurrence results, pending operations, cancellation, trace and completion. |
| External system | Potentially beyond the process | Effects already observed elsewhere, receipts and any protocol for reconciliation. |

Today a C# host supplies the application layer. A console driver invokes one export. The [web experiment](../Web/README.md) maps requests to separate runs. A future application manifest could bind the same plan to a real terminal, a browser transcript or a scripted test host. It would need to declare whether two names can refer to the same underlying device. If separate resource names alias a device, a host must reconcile that alias before execution or reject the binding. The model sees only the declared identity. A host budget can delay a ready operation without declaring an artificial value dependency.

## What is separate today

| Layer | Concrete owner | Boundary |
| --- | --- | --- |
| Source | [SyntaxTree](../../Compiler/SyntaxTree.cs), [EditorModel](../../Compiler/EditorModel.cs) and binders | Parse incomplete buffers, resolve names, check types, attach diagnostics and produce verified occurrences. Only successful binding permits an executable plan. |
| Computation | [Monad.Computation](Monad.Computation.csproj) | Describe activities, their dependencies and their completion obligations. Assign a distinct occurrence to every expanded call. Two equal arguments do not make two reads the same operation. |
| BCL and platform | [Runtime library](../Runtime/Library.cs), [text adapter](../Text/Library.cs) and host callbacks | Supply codecs, representation limits, I/O and platform capabilities. A declared effect is a promise by the provider. |
| Execution | [CIL emitter](../Library/Cil.Async.cs), [invocation state](../Runtime/AsyncFrame.cs) and [Data host](../Data/DataRuntime.cs) | Decide which ready work to admit, how to memoize a shared occurrence and how to join admitted work. Never share invocation arguments, tokens or outcomes through a cached plan. |
| Tools | [Library inspection](../Editor/server/ExplainLibrary.cs), [callback traces](../Runtime/CallbackTrace.cs) and [app debugger](../Apps/DebugSession.cs) | Relate occurrences to source snapshots, report potential paths separately from observed transitions and never reissue effects during replay. |

The new plan is a common decision point for library scheduling. The repository still has multiple executable representations. Treat the following differences as migration tests.

| Existing representation | Information a translation must preserve |
| --- | --- |
| [Flow](../../Contracts.cs) | Named result ports, string occurrence IDs, guard polarity, success prerequisites and resource conflict order. [Simulator.Decide](../../Simulation/Simulator.cs) distinguishes waiting for settlement from requiring success. Mapping both to one edge changes failure behavior. |
| [TextPlan](../../Compiler/TextPlan.cs) | An implicit text input at slot zero and a straight-line sequence. Running every conversion can expose a fault that a deferred graph would omit. Compare an unused invalid conversion before changing execution policy. |
| [DataGraph](../../Compiler/DataGraph.cs) | Explicit signed guards, selected inputs and `After` permissions. The Data entry point uses slot zero. [LibraryFunction](../../Compiler/LibraryFunction.cs) uses explicit parameters instead. [Expansion](../../Compiler/DataCompiler.Expansion.cs) retains serial obligations even through a discarded helper result. |
| Generated libraries | Typed method and delegate signatures, bounds, array copies, stable provider positions and a task outcome. The CIL host consumes a compiled plan. Its callback recorder sees a subset of operations. An absent callback alone does not explain why it never ran. |

The legacy [Apps console](../Apps/Program.cs) collects prompt answers before execution. Its resource names denote manifest entries. It cannot establish the interleaved protocol by replaying that input array. The Data browser and .NET hosts implement their own demand rules. Adding an ordered import to a CIL library does not add that capability to either host.

## What to consolidate next

1. **Prove the semantics before expanding the instruction set.** Compare direct model construction with lowering from source. Run a shared corpus through independent executors. Compare returned values, admitted occurrences, per-resource sequences, selected failures and drain. Accept either event order for independent work. Include a hidden failing conversion, a shared input, a skipped middle step, a failed prompt, two resources and an ignored serial helper. Reject targets that cannot honor the required effects.
2. **Move operation contracts out of parser and scheduler policy.** [TextCatalog](../../Compiler/TextPlan.cs) and [DataCatalog](../../Compiler/DataGraph.cs) currently describe signatures while [DataRuntime](../Data/DataRuntime.cs) lists operations that may start early. A pure parse can fail. Exposing its speculative failure can change the outcome. Give the portable BCL a versioned operation table with signatures, failure behavior and limits. Bind named operations against that table. Each target supplies implementations and proves parity. Keep host capabilities such as console sessions and HTTP clients in the application binding.
3. **Separate domain identity from machine width.** [The health trial](../HealthPilot/README.md) exposes the first width requirement. Signed 32-bit ticks stop at 214.7483647 seconds. Choose checked or wrapping semantics for each wide operation before adding it to the binder, verifier, CIL, Wasm and diagnostics. Pin exact expiry and overflow tests. Preserve nominal `Duration` and `Instant` identities through binding even if both lower to signed 64-bit ticks. A clock read is a host effect. Comparing two supplied durations is pure. The [type bridge](../Types/README.md) and [generated adapters](../Adapters/README.md) illustrate where erasure currently loses identity.
4. **Expose the same decisions to tools.** Keep a versioned occurrence-to-source map with the function, caller path and file-local span. Join trace records by plan identity, invocation and occurrence. Use edge roles for “why did this wait?” and distinguish a guard skip, unused value, prerequisite failure and an acknowledged cancellation. [Static Data analysis](../Editor/server/ExplainData.cs) describes possible demand. A live debugger halt can change provider timing. A recorded trace describes just one execution.

## Enforced build boundary

Run `python3 Experiments/Computation/check.py` from the checkout root with the .NET 10 SDK. The check evaluates Release MSBuild references and linked source paths. The model and deployable runtime each stand alone. The compiler and the independent interpreter each reference only the model. The check then builds the [Stock host](../Preview/Stock/Program.cs) with an isolated output directory and local restore source, verifies both its DLL set and dependency manifest, moves the publication and executes it. That deployment contains the C# host, generated rules and runtime. Compiler tooling and editor assemblies stay in the build environment.

This check covers project dependencies and one deployed application. It cannot establish effect honesty, behavioral equivalence between backends or whether a framework API was placed in the right conceptual layer.
