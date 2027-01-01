# Give · North Star

This extended vision preserves the original examples and proposed measures.
Start with the [current north star](docs/north-star.md), [roadmap](ROADMAP.md)
and [decision register](docs/decisions/README.md) for product direction.

**Give should make the simplest correct way to write a program a good way to run it in parallel.** A developer should be able to split a program into small functions, put them in libraries, and compose them into applications without accidentally forcing independent work to wait. The developer chooses what must happen, what may fail, and what must be ordered. Give can then choose where, when and how much work to do.

The product is a general-purpose, statically typed language, a portable computation model that other tools can also author, a family of compilers, and a development environment that can explain a running program. Success means a team would choose Give for its next library, command-line tool or long-running service and still be happy maintaining it years later.

This is a proposed destination. The [language ledger](Experiments/LanguageChecks/Language.md) describes today's semantics. The [implementation brief](PERSISTENT_MODE.md) records development history.

The [language design](LANGUAGE_DESIGN.md) and [behavior inventory](Experiments/LanguageBreadth/Surface.md) turn this direction into examples, testable rules and questions that remain open. Prioritize ordinary authoring and predictable behavior. Use performance measurements to detect mistakes and regressions during this phase.

## What should feel different

Consider a service that authorizes a request, reads only the information its selected endpoint uses, calculates a price, publishes a receipt and updates a shared account. A library author can add a costly optional calculation without slowing every client. A caller can use a price while an independent explanation is still being computed. A rejected request cannot publish a receipt. Two requests updating one account cannot silently lose each other's changes. A developer can ask why any of those things happened and get an answer tied to the source.

That single example captures the central promise. **A function is an abstraction boundary. Waiting for every input, completing every output, committing state and crossing a machine boundary are separate decisions.** The model must preserve those distinctions through library calls, optimization and execution.

## 1. The language we want to write

| Area | End state |
| --- | --- |
| Familiar expressions | A literal, field, local, property, call, indexed value or conditional producing the right type works in any corresponding value position. One grammar, type system and set of diagnostics across libraries, programs and targets. Useful local inference and explicit public contracts. |
| Organization | Namespaces and imports, multiple files per namespace, aliases, explicit exports and access control. Types own their fields, computed properties, constants, constructors, methods and private helpers inside their declarations. Free functions remain useful. A file can contain several types. Renaming it never changes their identity. |
| Domain types | Immutable records, discriminated unions, exhaustive matching, generic types and functions, constrained parameters, receiver-relative types, options and typed results. Structural shapes express capabilities. Explicit interfaces express deliberate conformance. Preserve nominal identity when identical layouts have different meanings. |
| Behavior and contracts | Shared implementations, required operations, defaults and overrides. Support static selection and data-dependent dispatch. Represent the selected body and its effects in the graph. Enforce shared requirements and guarantees across implementations. Support decidable refinements and runtime predicates with useful failures. Keep behavioral laws testable. |
| Numbers and low-level work | Booleans, signed and unsigned integer widths, floating point with specified exceptional behavior, checked arithmetic and narrowing by default, explicit modular arithmetic, shifts, rotations, masks, byte order and data layout. A generic checked operation requires checked semantics from its implementation. |
| Data and storage | Unicode text, bytes, records, tuples, arrays, slices, maps, sets, iterators and streams. Ownership, borrowing, retention, lifetime and bounded storage are expressible. Let analysis choose registers, stack, heap or pooling where unobservable. Offer explicit layout and allocation constraints for systems work, with diagnostics when a target cannot honor them. |
| Control and concurrency | Expressions, pattern matching, iteration, folds, recursion, higher-order functions, asynchronous operations and long-lived streams. Independent work can overlap. Explicit sequencing, cancellation, deadlines, bounded queues, backpressure, cleanup and failure recovery compose through ordinary functions. |
| State and interoperation | Immutable values by default. Explicit identity and controlled mutation for stateful objects, resources and services. Define construction, aliasing, authority and lifetime before adding class features that depend on them. Typed foreign calls identify effects, representations and failure behavior. |

**The standard library is a primary customer of the language.** Write portable algorithms in Give wherever possible. Include numerics and decimal arithmetic, UUIDs, calendars and durations, text and encodings, collections, parsing, formatting, serialization, buffers, streams, files, network protocols, concurrency and testing. Keep OS operations, clocks, entropy, hardware facilities and storage providers behind declared capabilities. A missing language feature discovered while writing the BCL deserves investigation before introducing a domain-specific compiler intrinsic.

Two implementations of one contract should be interchangeable when they pass its conformance suite. Preserve the distinction between a stable public contract, a selected implementation revision and its runtime resource identity.

## 2. The computation model is a product in its own right

A Give program is one producer of the model. A visual editor, library generator, another language or an analysis tool should be able to construct, validate, compose, inspect and transform the same model without generating Give source. A model can be useful before it is executable.

The model must answer six questions.

1. **What produces this value?** Typed inputs, projections, partial outputs, shared definitions, distinct call occurrences, provenance and exact representation. A library can contain reusable graphs and unresolved imports. Each invocation owns its own values, failures and permissions.
2. **What is actually needed?** Propagate demand through branches, fields, calls, loops, streams and selected outputs. Distinguish work that is impossible, conditionally possible, required and actually observed. A typed but unselected branch cannot expose a fault or an effect.
3. **What grants permission?** Represent data availability, guards, successful completion, resource order, and atomic publication independently. A ready value does not authorize a write. Track conflicting effects across concurrent invocations. State the host guarantees needed for atomicity, retries and durability.
4. **Where does analysis stop?** Libraries compute reusable summaries of types, demand, effects, possible failures, ownership, ranges and cost. Linking specializes them per entry. A long-lived service can have thousands of finite request roots sharing definitions and resource scopes. Summaries for opaque foreign calls must be conservative. An explicit handoff can demand a complete validated value. Ordinary calls can preserve partial readiness.
5. **What can be proved?** Carry facts through contracts, branches, loops and calls. Remove overflow, bounds, lifetime or contract checks only where a sound proof applies. Explain its assumptions. For 100 additions of five starting at zero, show the intermediate range and final 500. An unknown start retains the necessary check. Revalidate proofs when inputs, code or providers change. Bound analysis cost and fall back to safe execution.
6. **What changed?** Stable identities, versioned portable artifacts, dependency tracking, separate compilation, incremental invalidation and coherent publication. A one-library edit should invalidate affected clients without rebuilding unrelated entry points. A failed recomputation must never make an old value look current.

Use a small semantic core with composable representations for iteration, streaming, recursion, state and external effects. Preserve high-level structure long enough to analyze it. Avoid unrolling an application into one enormous graph. Machine-specific scheduling, storage strategy and instruction choice belong below the portable semantics.

The model needs a documented wire format, a builder API, a verifier, an independent reference evaluator, a simulator, a viewer and a transformation test suite. Every optimizer must preserve demanded results, failure behavior, allowed effect ordering and publication boundaries. Multiple legal schedules can produce different traces.

## 3. Compilers and deployment

The [compilation decision](docs/decisions/0001-compilation.md) separates source compilation from compilation of a verified model. The developer selects one of three targets. Reject unsupported features before publishing output.

| Destination | Role and ambition |
| --- | --- |
| .NET CIL | First production compiler. Emit CIL directly for libraries and applications, with idiomatic .NET interoperability, debugging information and normal JIT deployment. Handwritten C# may implement tools and host facilities. Ordinary Give control flow, iteration and concurrency should not require a C# rewrite. |
| Native AOT via .NET | First native deployment route for CLIs and services. Publish self-contained applications from the same generated CIL. Track startup, size, peak memory and sustained speed independently from JIT. |
| WebAssembly | First non-CLR compiled target. Support browser and standalone/WASI use with explicit host imports, portable libraries and source-level diagnostics. Grow beyond isolated kernels. |

Keep independent readers, including JavaScript, for conformance, tooling and interoperation. Preserve the [direct C experiment](docs/design/008-direct-c.md) outside the active toolchain. Apply [intrinsics, SIMD and dynamic CPU/GPU placement](docs/decisions/0005-placement.md) within the selected deployment when the computation and available hardware permit them.

Support Linux, macOS and Windows across the primary desktop/server toolchain. Define a portable core that every supported deployment can run, with explicit capability extensions. Publish which features work on which targets. Existing [target experiments](Experiments/Targets/) establish feasibility for limited subsets. They do not establish full language support.

## 4. What the developer experiences

- Install one toolchain. Create, build, run, test, inspect, benchmark, package and publish reusable libraries and applications with reproducible dependencies, versioning and compatibility checks. Preserve source locations through generated artifacts.
- Open a project in VS Code. Get correct completion, hover, navigation, rename, formatting, refactoring, diagnostics, tests, Run and Debug using the same project and type information as the compiler.
- Step through source or graph. Ask “Why is this waiting?”, “Why did this run?”, “Which check did we remove?”, “What changed after this edit?” and “What committed before the failure?” See demand, blocking inputs, resource owners and relevant proof assumptions. Distinguish a possible path from a recorded execution.
- Analyze a library without its clients. Link it into an application and inspect a single endpoint without loading every possible invocation. Author a model directly and use the same inspection, validation and execution tools.
- Upgrade safely. Document semantics, module boundaries, failure behavior, migration paths, supported targets and known gaps. Maintain clear ownership of the frontend, model, analysis, runtime, BCL, backends and tooling.

## 5. What good performance means

These are **proposed engineering targets**, not measured achievements. Agree on the workload set, machine class and measurement boundary before a campaign. Freeze those definitions for that comparison. Record each baseline and every miss. A target should motivate a better language, model or implementation. It never licenses weaker correctness.

| Question | Long-term target |
| --- | --- |
| Can I trust an optimization? | Zero unexplained semantic differences across the portable conformance suite, independent reference and supported backends. Zero known unsound check eliminations. Preserve minimized failures permanently. |
| Does Give compete on .NET? | On matched steady-state workloads, Give CIL JIT takes at most **1.10×** equivalent hand-written C# JIT time in at least **80%** of workload families. Apply the same target separately to Give Native AOT versus C# Native AOT. |
| Does it compete with native implementations? | Give native takes at most **1.25×** a matched optimized native reference in at least **80%** of eligible families. Investigate every repeatable result above **2×**. Track whole-process startup separately. Seek wins where demand or concurrency removes work. |
| Does portability cost too much? | Give Wasm takes at most **1.20×** an equivalent compiled Wasm implementation on the same engine in at least **80%** of supported families. Report host crossings and transferred bytes. |
| Does it scale efficiently? | On declared CPU-parallel workloads with enough independent work, reach **3× on four cores** and **5× on eight** versus the same one-worker implementation. Report process CPU, effective utilization, peak memory and the serial fraction. |
| Do we avoid unnecessary work and storage? | Zero calls to unused optional providers, zero reads beyond the declared read-ahead bound, and bounded live storage for bounded pipelines as input grows. Aim for peak working memory within **1.25×** the matched implementation in at least **80%** of comparable families. |
| Does editing stay responsive? | On a published 100,000-line, 100-entry project, p95 completion within **100 ms**, diagnostics after a local edit within **250 ms**, warm incremental build within **1 s** and clean frontend through verified model within **10 s**. Report native linking separately. Zero unrelated entry rebinds on a private body edit. |
| Does a deployed application feel fast? | On the designated desktop benchmark host, p95 launch-to-first-result within **50 ms** for a small warm-filesystem native CLI. For services, target p95 latency within **1.20×** the matched host at equal offered load and error rate. Report p99, throughput and CPU alongside it. |

### How to know whether we improved

Use the [scorecard](Benchmarks/Scorecard/) for elapsed time and the [benchmark lab](Benchmarks/) for protocols. One row per workload and clock, with reference, Give CIL JIT, Give Native AOT and other applicable targets. Let the reader select the deployment that colors a row. Light green means over 10% faster, yellow within 10%, light red over 10% slower, gray unavailable or incomparable. Label noisy results. Colors describe that comparison only.

A **regression** compares the same deployment against its own earlier revision with matching input, completed work, hardware, toolchain, worker policy and timing boundary. Flag a repeatable slowdown above 10% for investigation even if Give still beats the reference. A slower-than-native result can still be a major improvement over the last version.

- Keep separate views for compiler and editor costs, startup, warm execution, full application, memory, parallel scaling and semantic work avoided. Compare runtime-matched implementations to isolate code generation. Label differences in parsers, task partitions, libraries, providers and process startup.
- Cover regular and irregular compute, compression, search, parsing, early exit, media, aggregation, incremental builds, domain libraries and concurrent services. Include PARSEC, N-Queens, UTS, FFmpeg, jq, ripgrep, fclones, DuckDB and Ninja where applicable. Some are behavioral or whole-application controls. Only matched workloads enter the target ratios.
- For each eligible family use the median of its predeclared case ratios, with one vote per family. Use at least five independent families for a portfolio claim, show the full distribution and disclose all excluded cases. Require result and work validation, raw samples and repeat runs. Never count a missing target as a win. Collect enough independent observations for tail claims, at least 100 for p95 and 1,000 for p99.
- Lead each report with the user consequence, the baseline, the change, the confidence and the action. Graph size, proof counts and allocations help explain an outcome. They have no intrinsic score.

For example, the original [Period comparison](Experiments/IncursaTypes/) went from exceeding a 256-slot limit to fitting in 229 slots. **A previously rejected program now builds.** The Boolean version uses 143 slots and leaves 113 free. That tells us how much room remains for composition. Only an execution benchmark can tell us how quickly it answers a query.

## 6. How we decide what to build

Prioritize semantic correctness and clarity, then real expressiveness, portability and predictable resource use. Measure performance throughout. Favor improvements that transfer to multiple programs. A target-specific improvement is worthwhile when the evidence isolates that target and the change stays in its backend.

Use Incursa.Types to challenge domain modeling, the BCL and arithmetic. Use Incursa.Platform to challenge state, time, failure, cancellation and synchronization. Use independent applications and direct graph authors to challenge assumptions neither library exposes. Keep their business rules out of the compiler.

The ultimate test is whether a developer can refactor code into well-named, separately compiled libraries, change deployment targets, and gain concurrency or avoid work **without losing the ability to explain the program**.
