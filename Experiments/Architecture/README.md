# Build boundaries

The [continuous check](../../.github/workflows/boundaries.yml) runs on pull requests, pushes to main and manual dispatch. Run `sh Experiments/Architecture/check.sh` for the combined offline regression suite. Use a POSIX shell, .NET 10, Python 3.10+ and Node. Some probes use Unix terminals and process accounting. The [language matrix](../LanguageChecks/) and [model guide](../ModelChecks/) explain the checks. The separate [editor host tests](../Editor/) also require VS Code.

Run `sh Experiments/Architecture/check.sh --list` to see the suites or pass
one name, such as `sh Experiments/Architecture/check.sh numeric`. CI reads
the same list and runs each suite in a fresh checkout. The `boundaries`
check requires the list and every suite to succeed. Run the combined command
sequentially in a shared checkout because the suites use the same build paths.

The `semantics` suite runs the [frontend checks](../FrontendChecks/README.md)
on parsed, constructed and edited trees, including reopened models.
The `numeric` suite runs the [standalone CIL checks](../NumericHost/CompiledChecks.cs)
with source removed. It checks the generated interface, the isolated host,
Console failures and execution with hardware intrinsics disabled. Run the
[Native AOT comparison](../Library/Cil.md) separately on a host with its linker installed.

Keep a generated file and every check that reads it in the same suite.
Build tools before the first probe that opens their DLLs directly. Verify a
new dependency in a clean checkout so a previous build cannot hide it.

The `semantics` suite runs the [semantic comparisons](../SemanticChecks/Program.cs)
and [lowering checks](../SemanticLoweringChecks/Program.cs). A failing case
stops the suite even if the same failure appeared in an earlier audit.
The report counts the [documented collection depth refusal](../ArrayChecks/Components.md#nesting-and-width-limits)
separately as unsupported. Run the semantic comparisons with `--strict` to
require support for every case as well.

Run `python3 -B Experiments/Architecture/check.py` from the repository root with Python 3.10+ and the .NET 10 SDK. The check asks MSBuild for evaluated Release items, including imports, globs and linked files. It does not restore packages, edit projects or launch applications. A nonzero exit identifies the project and broken rule.

| Owner | Responsibility | Direct project dependencies |
| --- | --- | --- |
| [Computation](../Computation/) | Language-independent plans, ordering, roots and validation | None |
| [Compiler](../../Compiler/) | Syntax, binding, semantic queries, diagnostics, origins and plan construction. The compiler also compiles the root Flow contracts, lowering and JSON format. Required build-time evaluation uses the checked executor with no host bindings. | Computation and MapExecution |
| [Simulation](../../Simulation/) | Flow verification, scheduling, pausing, replay and independent source evaluation | Compiler, which currently owns the Flow types |
| [Runtime](../Runtime/) | Invocation state, resource lifetimes, worker budgets, scheduling and traces for emitted libraries | None |
| [Library](../Library/) | CIL emission and the build-time compiler tool | Compiler and Runtime |
| [MapExecution](../MapExecution/) and [StreamExecution](../StreamExecution/) | Bind independently authored plans to runtime operations | Computation and Runtime |
| [Entry checks](../EntryChecks/) and [suspension checks](../SuspensionChecks/) | Check held reads, ordering, cancellation and drain against finite schedules | MapExecution |
| [Worker checks](../WorkerChecks/README.md) | Compare suspended supplier calls, bounded CPU work and ordered receiver cleanup | Compiler |
| [Fulfillment host](../Fulfillment/Host/) | Bind one application and reconcile receipts | MapExecution |
| [Local HTTP service](../Web/README.md) | Validate requests and run one compiled numeric program over loopback | ASP.NET Core and GiveNumeric in the published service. The separate sample and tests use Apps. |
| [Local HTTP debugger](../Editor/LocalHttp.md) | Hold one loopback POST at checked operation boundaries and return its actual result | Compiler, MapExecution and ASP.NET Core |
| [Local request tool](../LocalRequests/) | Run a [saved test suite](../Editor/LocalHttp.md#test-the-saved-pair), run the terminal or admit a registered in-memory host | Fulfillment host and Compiler. Shares the saved pair reader with the local HTTP debugger. |
| [Fulfillment tests](../Fulfillment/Checks/) | Check callers, receipt ownership and failure order | Fulfillment host |
| [Debugger protocol test](../Editor/tests/asyncHost/) | Inspect a held provider over private test pipes | Compiler and MapExecution |
| [Root CLI](../../Monad.csproj) | Commands, validation, test suites, generated witnesses and comparisons | Compiler and Simulation |
| [Embedded languages](../EmbeddedLanguages/) | Local services and decoded text mapping for annotated arguments | Compiler |
| [Scalar activation checks](../ScalarActivationChecks/) | Repeated loop visits, caller identity and recorded replay | Compiler and MapExecution |
| [Embedded checks](../EmbeddedChecks/) | Source maps, package edits and offline service controls | Compiler and Embedded languages |
| [Language server](../Editor/server/) | LSP snapshots and optional syntax advice | Compiler, Simulation and Embedded languages |
| [Apps](../Apps/) and [LiveChoice](../LiveChoice/) | Interactive execution and the held-read experiment | Compiler and Simulation |
| [PlanRunner](../PlanRunner/) and [benchmark scheduler](../../Benchmarks/Scheduler/) | Independent plan execution | Computation |
| [TaskBench](../../Benchmarks/TaskBench/) | Workload driver with a linked PlanRunner interpreter | Computation and optionally the benchmark scheduler |
| [Dedup](../../Benchmarks/Dedup/) | Host codecs and input/output for a generated stream | Library as a private build tool through [MonadSharp.targets](../BuildIntegration/MonadSharp.targets) |
| [Large-project probe](../../Benchmarks/Preview/Project/) | Verify source and model snapshots, edited callers and concurrent results | Compiler and MapExecution |
| [LanguageLab](../LanguageLab/) | Isolated source experiment and in-memory editor binding. Execution goes through the existing tools in a separate process. | Compiler |
| [StringConstants](../StringConstants/) | Isolated source adapter and execution controls. The standalone Python reader has no .NET dependencies. | Compiler and MapExecution |
| [FrozenModel](../FrozenModel/) | Whole-value checks on independently pinned nested records | MapExecution |
| [FrozenOwnership](../FrozenOwnership/) and [FrozenContracts](../FrozenContracts/) | Exclusive transfer and read or write permissions for private backing storage | Computation for ownership, FrozenOwnership for contracts |
| [FrozenEffects](../FrozenEffects/) | Inferred and declared effects with real host-call controls | MapExecution and FrozenContracts |
| [FrozenResources](../FrozenResources/) | Independent manifest and storage verification | None |
| [FrozenReads](../FrozenReads/) | Isolated large-table experiment linking the scalar engine and frozen storage sources | Compiler, Computation, Runtime and ModelLanguage |
| [NumericWasmChecks](../NumericWasmChecks/) | Standalone module identity and private immutable data checks | Library |
| [LanguageChecks](../LanguageChecks/) | Value substitution, type rules and compatibility tests | Apps and MapExecution |
| [BorrowChecks](../BorrowChecks/) | Lifetime and escape controls | Runtime |
| [Scoped borrow model](../ScopedBorrows/Model/) | Experimental private call and product verification, demand and lifetime checks | Computation |
| [Scoped borrow study](../ScopedBorrows/) | Trial Give syntax adapter, stack callback, suspension controls and portable model checks | Scoped borrow model, Compiler, ModelLanguage codec, MapExecution and Runtime |
| [IncrementalChecks](../IncrementalChecks/) | In-memory evaluation of a fixed plan with invocation history | MapExecution |
| [SegmentBclChecks](../SegmentBclChecks/) | Borrowing, lifetime, fragmentation and stopping tests | RecordBcl |
| [RecordBcl](../RecordBcl/) | Stateless, borrowed byte operations | None |
| [RecordRunner](../RecordRunner/) | Input ownership, exact BCL bindings and result formatting | MapExecution and RecordBcl |
| [LogScan](../../Benchmarks/LogScan/) | Input, provider bindings and report | Runtime and RecordBcl, with Library as a private build tool |
| [PipelineChecks](../PipelineChecks/) | Interpreter and generated code equivalence tests | MapExecution, Library and RecordBcl |

## Ownership details

- [Syntax.cs](../../Compiler/Syntax.cs) defines diagnostics and half-open UTF-16 spans. [SourceText.cs](../../Compiler/SourceText.cs) formats them. [Document.cs](../Editor/server/Document.cs) translates them to editor ranges, severity and display limits. The language server compares simulated observations with source evaluation. A held run has no completed reference comparison.
- [debugAdapter.js](../Editor/client/debugAdapter.js) translates debugger requests. [DebugSession.cs](../Apps/DebugSession.cs) controls the Apps host at transition boundaries. [DebugOrigins.cs](../Apps/DebugOrigins.cs) resolves source maps. The Apps scheduler is distinct from the Flow simulator and from the library runtime.
- The old editor and Apps references to `Monad.csproj` brought CLI and test code into both tools. Their project references now bypass it, and [Package.cs](../Apps/Package.cs) ships `Monad.Simulation.dll`. Rebuild existing consumers and create fresh packages after the assembly move. The three public types keep the `Monad` namespace.
- [Targets](../Targets/ChoiceChecks.cs) and [SpecAttest](../SpecAttest/SerialCase.cs) retain CLI test dependencies. [StreamInputChecks](../StreamInputChecks/StreamInputChecks.csproj) links Dedup sources for tests. These exceptions do not give production layers a dependency on benchmarks.

## Coverage

The `semantics` suite runs the [revision checks](../SemanticRevisionChecks/Program.cs)
against identifiers, projections, visit counts and compatibility profiles.
The token, text and stream cases load sources from the checkout.
Each [stack check](../SemanticRevisionChecks/HostStackChecks.cs) runs in a
fresh process with the default stack size. A crash, a missing result or an
unexpected diagnostic fails the suite.

The published Give HTTP project compiles only `Loopback.cs`, `GiveEndpoint.cs` and `GiveHttp.cs`. It directly references the selected numeric assembly and the two shared frameworks. The [HTTP checks](../Web/check.py) move the output before starting Kestrel, verify the plan and assembly hashes and compare responses with both independent arithmetic and checked execution.

The [project inventory and negative cases](check.py) define the full scope. The check evaluates TaskBench with scheduling both off and on, tests invalid changes on copies of the evaluated items and reports both counts. It rejects new project edges, package or assembly references, foreign source links and promotion of a compiler tool to an application dependency. It checks default SDK evaluation before targets run. It cannot inspect target-generated references, reflection, JavaScript imports, arbitrary build property overrides or the complete benchmark collection. [Computation/check.py](../Computation/check.py) separately tests published hosts.

## Scoped package checks

The `evidence` suite checks the manifest list and project routes. Run
`sh Experiments/Architecture/check.sh packages` to build the scoped projects
in the [numeric inventory](../NumericHost/README.md#check-the-repository-projects).
It compares source and pinned imports, checks module formats and direct
dependencies, rejects stale pins and runs the linked numeric programs.
The full inventory also covers standalone projects and the other module
groups. Use its `--aot` option on a host with a native linker.
