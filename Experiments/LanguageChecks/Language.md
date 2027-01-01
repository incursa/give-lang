# Give language contract

For the shipped subset, start with the [Developer Preview source reference](../DeveloperPreview/Language.md). This page records the target for source authors and implementers. The table below separates the target from the capabilities of the current profiles. Use the [executable language matrix](README.md) for a specific entry point.

## Values first

A value position asks for a type. A literal, local, field, call, grouped expression or selected branch producing that type has the same rights there. This applies to initializers, arguments, return values, tests, operator operands, sizes and indexes. Parentheses only group expressions. A call does not gain extra authority by appearing inside another expression.

For example, with `int Score(int x)` returning `x + 1`, these tests choose the same arm.

```text
if (4 < limit) { return 1; } else { return 0; }
if (Score(3) < limit) { return 1; } else { return 0; }
if (record.score < limit) { return 1; } else { return 0; }
```

The field example assumes a profile with records and a field equal to four. Substitution also has to preserve effects. Binding a call once and using its result twice shares that computation. Writing two calls creates two occurrences. Source order, guards and successful completion determine which calls have permission to start. An operation receiving a ready argument can still be waiting on an earlier effect. A dormant arm must type-check, but its arithmetic, reads and writes stay dormant.

Some positions ask for more than a type. Distinguish the following constraints in diagnostics.

| Position | Additional constraint | Example |
| --- | --- | --- |
| Value | Compatible value type, available under the current guard | `Score(n) + 1` |
| Plan bound | Closed, pure, checked expression independent of runtime input | `Take(items, Twice(5))` |
| Operation | A named capability or a function with a checked signature and effects | `Map(items, Score)` passes the function |
| Resource | Statically identifiable claim, with declared access and ordering | The resource in a read or write |
| Borrow | Lifetime ends at the consumer, with no escape through a returned value or callback | `Slice(frames, 1, 2)` |

A future runtime-dependent size must appear as an explicit dependency with a range check before allocation. It cannot be obtained by running arbitrary user code during compilation.

## Numbers

The target default for signed arithmetic is checked at each demanded operation, including intermediate results in helpers and comparisons. Overflow fails the computation. Testing a wrapped subtraction in place of comparison can change the answer. Compare the operands directly. A wider destination never repairs a narrower intermediate. Widening preserves sign and value. Narrowing must be explicit and range checked. Modular arithmetic must be requested explicitly and stay visible in the plan.

For current collection projects, `int` is signed 32-bit. An unsigned byte widens to the integer 0 through 255. Integer division truncates toward zero. In checked mode minimum divided by negative one fails. Its remainder is zero. Zero divisors fail in both modes. Long sums use checked signed 64-bit arithmetic. Indexed pairs contain a nonnegative 64-bit ordinal and a signed 64-bit value. JSON uses decimal strings for these fields.

## Collections and ownership

A collection describes ordered values. A slice uses a zero-based offset and a length, excludes its upper endpoint and never clips silently. A zero-length slice at the end is valid. Borrowing permits observation during the current call. Retention requires an owned copy. Map preserves identity by source position. Filter preserves the positions of survivors. Take counts survivors globally. Zero demand validates the plan and bindings but never examines a record. No rejected suffix may fail a completed prefix. A reset point for a stateful decoder must be known before partitioning input.

### Nested units in retained applications

A record's identity includes the namespace that declares it. Private storage does not transfer that identity. In the [inventory example](../../examples/collections/inventory/README.md), constructing an `Inches` uses `Length`'s validator even if `Stock` defines its own predicate with the same name. Projecting a stored length returns a `Length` value. A `Millimetres` with the same fields is a type error. A descriptor identifies a layout and cannot establish that validation succeeded.

Ordinary demand, guards, completion edges and recovery still apply. Looking up an occupied slot skips the fallback. A private constant must complete all its fields before freezing, including a slot the caller will never request. Budget exhaustion remains a build failure. See [source restrictions](../GenericScopeChecks/README.md), [reference cases](../GenericForeachChecks/InventoryChecks.Validators.cs) and the [wire checks](../EntryChecks/PrivateFieldChecks.cs).

An application can [import a scalar lookup](../../examples/collections/inventory/reuse/README.md) without importing the element type, page or their constructors. A forwarding library exposes only its own public declarations. Replacing the lookup pin requires updating each dependent pin before the new behavior can reach that application.

## Results and effects

A buffered operation exposes its result after success. An explicit streaming operation can expose an acknowledged prefix before failure. Sinks own their effects and must define retry and deduplication if needed. A caller must check completion as well as the bytes received. A filesystem object that exists after a failed write can be stale or partially replaced.

For repeated evaluation, distinguish invocation, operation occurrence, implementation revision, input identities and publication. Reuse demands the same meaning and ordered input values. A successful replacement with equal output can spare its consumers. A failed replacement blocks dependent results in this invocation. Older publications remain history. A coherent multi-output result needs one publication boundary. Unrelated successful targets can remain current.

## Projection and completion

In [Label Studio](../../examples/learn/LabelStudio/README.md), `Quote(labels)` returns both a count and a price. The ordinary caller that selects only `.sheets` can return 26,843,546 for 322,122,541 labels. A `serial` caller evaluating `return Quote(labels).sheets;` must complete the whole quote in that statement. Pricing those sheets fails `Overflow`. Both callers must enforce the input contract.

Preserve those completion requirements when specializing or inlining a call. Moving a projection inside a separate ordinary helper can hide a failure that the original statement required. Verify the result or first failure, including its effect on later work.

The [local HTTP deployment](../Web/README.md) uses the selected program's checked numeric interface. Each valid request supplies one signed 32-bit `input` and receives a signed integer or a named Give failure. The JSON transport and host input checks add no language sequencing rules.

The [private HTTP debugger](../Editor/LocalHttp.md) evaluates one saved, pure integer program for each admitted POST. An operation stop happens **after** the operation has produced a value or raised a failure, **before** evaluation resumes. Inspecting a stop does not demand another operand or complete a record. A recovered failure can still yield success. Skipped operations and propagated faults are not new evaluations of the originating operation. A debugger interruption has no Give failure kind and cannot select a `Recover` fallback. Only an actual completed result or escaping Give failure supplies the normal reply. Keep the compiled service and separate recordings consistent for the same inputs and program.

## Console callers and imported constants

A saved v3 Console caller owns `Give.Console` and its effects. It can import ordinary pure libraries selected explicitly as source files or pinned modules. The compiler must check visibility, library purity including dormant host declarations, and every required dependency and digest before starting the application. A sealed dependency requires its pinned closure. Selecting a library grants no host authority.

A successful write is observable even if a later operation fails. A serial caller must finish each statement before admitting the next. Within a single statement, an ordered write can publish its argument before an independent sibling field fails. Validate in a preceding serial statement when failure must prevent output. See [serial call compatibility](Modules.md#serial-call-compatibility). A prompt must be flushed before waiting for its line. On Unix, inherited file descriptors retain their shared positions. Use LF between records shared by successive processes. A lone CR must complete the read without waiting for another byte. The same process consumes a following LF on its next read, so a process exiting after CR may leave the LF for a successor.

The compiler may record evaluation of constants in a scalar or Console caller and one directly imported, self-contained, single-source pure library. Recording must preserve the ordinary bind result, checked arithmetic, short-circuit behavior and build budget. It stops before selecting an entry. It must neither consume program input nor perform a Console operation, invoke a provider or publish an executable.

An observation has a distinct operation site and initializer site when known. Document identity is part of each coordinate. Coincident filenames, offsets or slots do not identify a source. An unavailable operation location cannot be replaced with the initializer location. A recording limit bounds retained history only. Success or the first diagnostic must survive truncation, including failure after the last recorded operation. See [test requirements](README.md#library-and-compiler-recording-requirements).

A bound editor replay must use the same saved inputs as the two-document compiler recording. Each operation belongs to one recorded event and document, with any initializer location kept separately. A compiler location alone establishes neither a runtime activation nor a call stack. The editor must verify the physical selection, adjacent project files including an absent library project, raw file identities, decoded text and any module digest. An edit, replacement, close or rebind must retire the old selection, including a pending capture. A failed or stale selection must never cause a fallback to a standalone check.

## Named constants

Give v3 checks top-level `const` declarations during binding, including unused
ones. A constant can hold a Boolean, integer, bit, Unicode scalar, string, byte sequence, [lines](../DeveloperPreview/Language.md#frozen-lines) or fully owned record. Refer to it by name without
parentheses. The initializer is a closed expression. It obeys the same
checked integer rules and short-circuit demand as run-time values. For example,
the following complete program returns the last representable UTC tick.

```gv
const long TicksPerDay = Widen(86400) * 10000000;
const long MaxTick = TicksPerDay * 3652059 - 1;
long main() { return MaxTick; }
```

An initializer may use forward references, ordinary pure functions, checked
loops, recovery and verified source imports. A pure serial helper preserves
its ordering obligations. A host callback, including one declared pure,
cannot supply a build value. Cycles and borrowed results are invalid. A
demanded, unrecovered overflow fails compilation even if the constant has
no callers. Evaluation preserves ordinary guards. Publishing an entire record
checks every field and validator. The [pricing example](../../examples/pricing/README.md)
shows the difference between a projection and full publication.

The compiler keeps the resulting typed data and removes build-only helpers.
An independently exported helper remains available. See the [limits and
diagnostics](../DeveloperPreview/Language.md#required-constants).

```gv
const string Greeting = Trim("  Hi ") + ", ";
const string Sign = "💡";
const int Limit = CodePointCount(Sign + ".");
string main() { return Greeting + Sign + " " + FormatInt(Limit); }
```

The result is `"Hi, 💡 2"`. `Trim` removes the outer whitespace.
The [constant evaluator](../../Compiler/DataCompiler.Constants.cs)
supports conditional selection, string concatenation, `Trim`, `ParseInt`,
`FormatInt`, `CodePoint`, `CodePointAt`, `CodePointCount` and `Length` in
addition to closed numeric and Boolean operations. `ParseInt` requires
canonical signed decimal spelling. Invalid demanded operations report
`GV2015`. An invalid Unicode literal is rejected even in a dormant arm.

Use a named integer like `Limit` above when a streaming operator needs
a closed count. Direct streaming bounds still admit only integer and
Boolean operations. [Tests](TextConstantChecks.cs) cover this distinction,
invalid values, folded and inlined sizes, linkage and [legacy reproduction](../ModelLanguage/Text.md).

## Boolean values and record composition

Give v3 uses `bool`, `true` and `false`. Ordering compares signed numbers after
widening. Equality accepts two numbers or two Booleans. A comparison produces a
Boolean anywhere a value is allowed. Conditions also accept the existing
nonzero integer convention. Arithmetic never treats a Boolean as an integer.
Both operands of `&&` and `||` must type-check. Only the right operand that can
affect the answer is demanded. This includes guarded ordered operations at an
application entry. A fault in the left operand still propagates.

From tightest to loosest, postfix fields and operations precede `!`, arithmetic,
shifts, bitwise and/xor/or, ordering (`< <= > >=`), equality (`== !=`), `&&`, then
`||`. Each link in a postfix chain consumes the bounded expression budget.
Use `low <= value && value < high` for a half-open range.
[Period.gv](../IncursaTypes/Period.gv) is a complete example.

A concrete record can contain other concrete records. Layouts are
acyclic, at most 16 levels deep and at most 64 scalar leaves wide. The declared
child type must match exactly. A projection keeps the producer's cell when
its guards and completion requirements already permit it. Unused siblings
stay lazy unless a whole-product operation such as a serial join demands them.
[Money.gv](../IncursaTypes/Money.gv) returns a nested product from a helper
and explicitly projects an owned, flat result before publication. Nested
process ports use [scalar v8](../RecordInputChecks/). Shape and interface
fields and fold state remain flat. A record may declare a validator with
`requires Check;` and own receiver operations with bodies. See the
[scoped period library](../../examples/periods/) for a complete example.

## Implementation ledger

| Area | Available | Still outside the supported surface |
| --- | --- | --- |
| [Bounded folds](../../examples/give/) | Count or bytes, scalar or flat record state, named step, checked or proof-guided .NET and independent JS including text and lines | Nested folds, nested products and captures |
| [Refinements](Contracts.md) | Ordered predicates on inherited shapes and interfaces, checked projections, guarded narrowing, [shared operations, defaults, guarded overrides and concrete Self signatures](Dispatch.md), function preconditions and postconditions | General behavioral laws, inference of provenance |
| [Source modules](Modules.md) | Explicit exports, private helpers, multi-file namespaced libraries, nested nominal types, pinned imports | Binary ABI and transitive source module imports |
| [Application entries](../Computation/ApplicationBoundaries.md) | Multi-file namespaces, pinned modules, [retained nested records](../../examples/periods/), direct imports, public functions, retained pure calls, host hooks and selective reanalysis in [packages](../../examples/service/). [Typed scalar calls](../../examples/billing/), record projections, call-specific proofs and shared ordered callbacks on .NET | Classes, effectful subroutine calls, record ports on external service requests, cross-process incremental analysis and other package runtimes |
| Recovery | Typed Attempt and Optional products, exhaustive Resolve, lazy Require and Recover, [record outputs and typed outcomes](RecordPublication.md) | General source-level result unions |
| Editor | V3 diagnostics, run and bounded [scalar replay](../Editor/client/) | Live intervention and stream debugging for v3 |
| Typed expressions | [V3](../../examples/unified/) uses one binder for pure scalar, text and collection functions. Nested expression choices, fields, shapes and explicit interface projections work inside helpers. | General recursion and migration of effectful Flow and CLR profiles |
| Checked defaults | V3 scalar arithmetic, closed bounds and streaming stages. V2 records and segments retain checked defaults. Explicit wrapping stages exist. | Earlier manifests and wire formats keep their declared semantics. [Check before migration](Migration.md). |
| Numeric types | Signed 32- and 64-bit arithmetic, bitwise operators, shifts and rotations, mixed operands, checked narrowing, implicit widening and a [fixed decimal example](../../examples/give/Decimal.gv) | Long operations inside int-only stage plans, arbitrary precision and floating point |
| Collection expressions | Typed parameters and results across helpers. One linear streaming path, closed integer bounds, terminal reductions. | Generic type parameters, arbitrary captures, multiple consumers and general folds |
| Slices | Invocation-local byte views, explicit retained copies, checked indexing, read-only per-callback segment views | Mutable aliases and user-defined streaming decoders |
| Publication | Buffered CLI, ordered segment streaming, disjoint [publication groups](../IncrementalChecks/) and a [hosted attempt ledger](../PlatformStudy/) with restart replay | Transactions across sinks, general restart recovery and resumable streams |
| Reuse | In-process fixed pure graphs, exact values, explicit revisions, demand for multiple targets | Persistent identities, effect caching, arbitrary guarded graphs and parallel incremental execution |

## Conformance rule

When adding a position, test equivalent values from different producers, a wrong type, an unavailable resource, a dormant failure and a demanded failure. Where applicable compare direct and named forms by the plan, observed effects and results. Run deliberately malformed plans independently of the compiler. The [architecture gate](../Architecture/check.sh) covers these layers. Performance measurements can identify missing expressiveness. They do not define the language.
