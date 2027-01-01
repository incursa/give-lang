# Library, application and request boundaries in Give

A library can establish types, demand and some safety facts before an application exists. A web application additionally decides which entry can call which operation on which resource. A request supplies values and permission to perform the actual work. Those are three separate decisions.

## Run a composed application

From the checkout root, build the [Decimal application](../DecimalPipeline/Application.json) once and choose one of its entries.

```sh
mkdir -p tmp
./give compose Experiments/DecimalPipeline/Application.json > tmp/amounts.json
./give inspect-entry tmp/amounts.json Api.Total
printf 1.345 | ./give run-entry tmp/amounts.json Api.Total -
printf 1.345 | ./give run-entry tmp/amounts.json Api.Normalize -
```

The first request adds a 7.5% fee rounded to cents and returns `"1.445"`. The second returns `"1.345"`. The [complete sources and arithmetic checks](../DecimalPipeline/) use four independent main graphs of 69, 197, 207 and 70 slots. The compiler keeps the 256-slot limit on each graph. Inspect also counts separately bounded helper graphs once per part. Calling a shared part twice executes two invocations.

The [application linker](../Library/ApplicationCommands.cs) accepts a relative source path and optional library, or a relative `plan` path paired with the lowercase `sha256` of its exact bytes. Use `./give plan` to prepare an independent body. The linker reuses a source library loaded from the same resolved path during composition. It checks all bodies and edges, including unselected routes. A pinned body needs no source at link time. The [wire and runner](../CompositionChecks/) share validated parts and lazy local proofs. [Contextual proofs](ScalarProof.md) carry numeric ranges across individual calls. The receiving Give code must still validate domain constraints such as the length and scale of a packed amount.

## A hundred endpoints

| Lifetime | What can be shared | What needs a new decision |
| --- | --- | --- |
| Definition | Immutable graph, signature, possible input demand, required host operations, local proofs | A new definition or contract revision requires fresh analysis |
| Application | Named entries, verified call edges, dependencies and approved bindings | Link each entry against the application's providers and resource scopes |
| Invocation | References to immutable definitions and host-managed shared services | Arguments, result slots, guards, fault and cancellation state, permission to access a receiver |

A listener can stay alive outside the finite request graphs. It owns admission, routing, cancellation, response publication and shutdown. The selected route becomes a fresh root. A request for one route cannot trigger evaluation of another route just because both use the same math function. Two routes writing the same ordered resource still need the same host arbitration scope. Separate entry names do not make shared effects independent.

Two experiments exercise different parts of this design.

* [ScalarComposition](ScalarComposition.cs) executes strict, pure, unary paths on .NET. Each step completes before the next starts, including when the next body ignores its input. The tests run 100 routes concurrently with separate invocation state. A host can keep the loaded object in memory. Each CLI launch reloads it.
* [EntryRegistry](EntryRegistry.cs) analyzes qualified definitions in the general Plan model. It follows argument demand through pure calls, includes guarded alternatives and completion edges, and retains all declared host requirements for preflight. [Linking](HostBoundary.cs) gives each entry just its own transitive bindings. The [100-route test](../BoundaryChecks/) uses a sequential queue and a shared counter. Host scope identities are assertions that the host must honor at runtime.

[EntryRunner](../MapExecution/EntryRunner.cs) executes linked graphs synchronously. [The service](../../examples/service/) compiles named Give units into `give.entries.v1`, starts a long-lived host and exercises both static and conditional demand. A library summary can rule out unused arguments. A conditional read remains possible until invocation time. Capability checks and ordered obligations must survive both decisions. The host can provide an opaque operation by declaring a checked signature and effect. The compiler has no visibility into that operation's internal costs.

[Typed records](../RecordInputChecks/) provide another path for applications that require a completed, validated value at each handoff. [The billing example](../../examples/billing/) links these paths with `give package --library`. Its `give.entries.v2` document embeds a single validated scalar composition. A namespace import exposes the corresponding entries as pure functions. An ordinary call can leave an argument unused. Once a scalar entry is demanded, its input and each stage must settle in sequence. Private package helpers can transport and project records. The linker checks exact port identity, including module pins when present. Public package entries and host operations still use built-in values. A function call need not be a synchronization barrier. Use explicit sequencing where completion matters.

## Organizing source

[GivePackage](../../Compiler/GivePackage.cs) groups files by declared namespace. Each namespace imports public declarations and keeps its helpers private. A package snapshot reuses untouched units with unchanged imported signatures, including serial obligations. The registry preserves summaries for unchanged plans with unchanged transitive dependencies. [The 100-route regression](../LanguageChecks/PackageChecks.cs) edits a library used by half the routes, checks reuse for the other half and executes the previous snapshot independently.

Shared definitions do not imply shared request values or shared permissions. Link against the selected host and check the exact receiver scopes. The package loader validates every definition. Analysis stays in memory and a fresh process reconstructs it. A dense graph can still require quadratic storage for transitive dependency lists. The .NET entry runner builds [call-specific proofs](EntryProof.cs) lazily. Ordered callbacks share an [effect domain](Resources.md) for one link. Persistent caching, class syntax and HTTP transport remain open.

## Retained record types in give.entries.v3

[Build the calendar service](../../examples/periods/) with `give package --module FILE SHA256`. Each v4 module contributes a sealed namespace. Multiple `--module` options and an optional leading `--library` composition are supported. Source declarations in the same namespace share imports, helpers and type bindings. A consumer cannot add files to a sealed namespace. Public names must resolve unambiguously. Private validators are resolved in the defining namespace even when a consumer writes a constructor call itself.

Each reusable function and record-owned operation has a qualified definition. A call to a retained helper uses a qualified `call.` occurrence. Public functions taking or returning records are source-level library functions. Root exports in the package are public functions of the application namespaces with built-in owned arguments and result. Functions from sealed modules never become host roots. Host callbacks also carry only built-in values. A public record and its nested records, members and validator signatures describe its usable interface. Fields can contain a built-in owned value or another concrete record in the same namespace. Private functions may consume imported records. The [scalar library route](../RecordInputChecks/) remains available for complete handoffs, folds and recovery. The compiler expands [ordered helper calls](../OrderedHelperChecks/) at the caller. Unrepresentable operations fail before publication.

A private shape or interface can be a local port. Its descriptor contains the projected fields followed by one private integer selector per typed operation, in inherited declaration order. Concrete records retain their own layouts. A copy, choice or private call carries the selectors with the view. A dispatch body guards the alternatives and checks the shared clauses. A receiver-relative operation has one private wrapper per concrete implementation. These wrappers never become roots. The [postage example](../../examples/refinements/Postage/) emits existing v3 record and call operations. Each typed operation declaration counts once in the source budget.

A v3 package carries the existing bounded plan documents, the explicit list of root names and an optional scalar composition. Local record ports with one inherited unit and no later features select v3. Other packages use v2 with a library or v1 without one. A [text constant](../ModelLanguage/Text.md) in a retained body or any part of its library selects `give.entries.v4`. A text parameter alone changes no version. The [loader](EntryPackage.cs) rejects a version mismatch. The [verifier](EntryRegistry.cs) checks every local port and operation before linking.

* A local type uses a [record descriptor](RecordLayout.cs) followed by `@unit.` and its declared namespace. Each namespace and record name identifies one consistent layout within the snapshot. Local ports cannot be passed as pinned scalar ports. At a scalar boundary only the separate validated composition may produce a published record.
* `Record` constructs a tuple of producer references in declared field order. Validation is executable code. The source compiler emits calls to predicates and `Require` success edges. A name or layout alone never certifies the truth of a predicate. `Field.N` selects the direct child whose first depth-first leaf has offset N. A guarded selection forwards the chosen tuple. A success dependency on an entire tuple waits for every child, including nested fields.
* [ProductDemand](ProductDemand.cs) tracks each constructor and scalar leaf separately across private calls. For example, `RecordReady(box.line)` requires the box and line constructors and their validators. It can leave a price read inside the line dormant. An `After` edge on the line requires all its fields. Both cases retain the read's binding and occurrence. [Direct model checks](../ModelChecks/ProductDemandChecks.cs) compare the inferred demand with execution before and after a reload.
* The verifier follows guards, completion edges and ordered predecessors. It budgets 65,536 estimated edge visits and 4,096 64-bit words of argument masks per body for specialized demand. Beyond that budget it conservatively includes the possible inputs for the whole result. Execution still follows actual demand. The reader recomputes masks and proofs.
* Entry packages use host byte buffers. [EntryPackage.TryWrite](EntryPackage.cs) returns false with no bytes if the encoding exceeds the available buffer or the caller's explicit limit. Invalid definitions still produce an error. The original record profile allows 16 levels and 64 leaves. [Extended layouts](RecordLayout.cs) support up to 32 levels with host-sized leaf storage. A small plan can still encode a large amount of work. Validate application workloads before serving them.

[RetainedRecordChecks](../LanguageChecks/RetainedRecordChecks.cs) checks moves, constructor misuse, hidden names, conflicting layouts, stale summaries and separate invocation state. A projection passing through two calls avoids an unused read and division fault. A serial binding to the whole value observes both.

## Checked recovery in give.entries.v12

Source functions may observe an owned scalar via `Attempt`, `Optional` or `Recover`. A private helper can accept the internal result, or the caller can map selected fields to an explicitly exported record. See [the hex parser](../TypesBcl/Parsing/Scalars.gv) and [model contract](../ModelLanguage/Format.md#retained-value-recovery). A recovery instruction leaves a cached failed dependency in place for other uses. Both the checked walker and the prepared runner distinguish checked value failures from a host's exceptions. At a join the first error still determines the ordinary failure, and any required host failure remains visible even if another operand was handled. Test with [the host and quota controls](../ExpressionChecks/RecoveryChecks.cs).

A private helper can also take or return a [record outcome](../LanguageChecks/RecordPublication.md#recovery-in-a-retained-package). The compiler orders the record’s leaf projections and observes the last prerequisite with `FailureCode`. This preserves the first failed field and avoids starting later fields after it. `Recover` selects one complete record. Projection from a failed attempt requires a successful tag and otherwise raises `Contract`. A caller’s permission to proceed comes from the helper’s completion.

## Retained folds in give.entries.v18

A retained `Fold.Unit.Step` or `FoldBytes.Unit.Step` is a pure application with two inputs. An integer count or an owned byte sequence supplies the first input. The second is the initial state. The named definition accepts the exact state and an integer, and returns the same state type. A flat record has 1 to 64 fields. A `lines` field is legal inside that record. Standalone `lines`, views and nested record states are outside this contract.

A linked entry can reach at most 16 distinct fold steps. A step may be private or shared with ordinary calls. The reader checks every retained arm, including hidden calls and linked scalar routes, for nesting and host access. A binding removed as unused has no executable edge. A changed imported body is checked again before reusing the caller. The optimizer must consider all possible state and item inputs even if a direct call supplies constants.

The [checked](../MapExecution/EntryRunner.cs) and [prepared](../MapExecution/EntryRunner.Fold.cs) evaluators reject sizes outside 0 through 65,536 before asking for the seed. They settle the seed and each next state in declaration order, stopping at the first failing field. Each step consumes one admission under an explicit call limit. Cancellation and checked work limits remain active. Ordinary loop callbacks and visit quotas apply to surrounding loops. A compiler recording or application trace can still identify the step and visit number.

Only retained definitions with a fold require the v18 operation profile. Linked scalar parts keep their original labels. A constant evaluated entirely at build time can leave an older executable shape. Its source needs bundle v27 or module v21 for an import-free unit. See the [compact model encoding](../ModelLanguage/Format.md#retained-entry-folds) and the [cross-path checks](../ExpressionChecks/FoldEntryChecks.cs).

## Private fields in give.entries.v19

The [inventory caller](../../examples/collections/inventory/README.md) uses a public record from a directly imported unit as a private field. [Private storage](../GenericScopeChecks/README.md) stays in a pure unit. A separate editable caller can supply a read as an argument to that unit under the ordinary retained binding rules. The experimental reader can also validate a hand-authored graph without source.

In `record.Offcut.length.(Inches.amount.int:Length)@unit.Stock`, the outer type is `Stock.Offcut`. The suffix `:Length` belongs to the edge into the nested record. Its projection has port `record.Inches.amount.int@unit.Length`. Without a suffix a child inherits its immediate parent's unit. A grandchild can explicitly return to the original unit. A redundant suffix, an anonymous or digest-qualified root with an override, or a second layout for the same unit and name is invalid. Dotted unit names are allowed. The [layout parser](RecordLayout.cs) resolves inheritance before reporting any projected type.

Every `Record` operand and `Field.N` result must have its declared port. Specialization can remove independent fields while retaining unit changes. Validation and success dependencies remain executable steps. The record declaration does not confer a host grant or permit a result to escape. Public record results, effect contracts and frozen data shapes cannot expose such a field. Compiler evaluation of a private constant completes the whole value under the existing work and output limits.

Select v19 when any retained body, including a dormant definition, has a nested field with a different unit. It takes precedence over the wide and fold envelopes. The operation profile still describes instructions independently. Without that change of unit use the previous minimal version. The reader checks the exact version on load. Earlier readers refuse v19. The [model converter](../ModelLanguage/Checks/RealPackages.md) refuses it before writing a file.

[Reader tests](../EntryChecks/PrivateFieldChecks.cs) construct independent graphs and change one owner or slot at a time. [Source checks](../GenericForeachChecks/InventoryChecks.cs) compare pinned, editable, reloaded and specialized programs.

### How to check a retained entry

Call `EntryRunner.RunChecked` for the [reference evaluator](../MapExecution/EntryRunner.cs). It builds lazy iterators directly from the linked steps, makes every dynamic check and never prepares an instruction table. Call `EntryRunner.Run` for the [prepared interpreter](../MapExecution/EntryRunner.Prepared.cs). It resolves field indexes, callees and provider names once per linked definition. A separate proof follows each call site. Both paths use the same validated package, host signatures, primitive value contracts and receiver scopes.

The prepared interpreter allocates one array of slots per demanded invocation. Each pending slot remembers its current phase and next edge. It first joins ordered predecessors, then tests signed guards in sequence, joins successful-completion edges and demands strict inputs. An ordinary call aliases its argument cells without evaluating them. A projection requests one field. A full wait joins all fields, including nested records. A forwarded result retains the original failure. All completion roots settle before ordinary return or failure. Cancellation interrupts pending work. No request state is retained in the shared instruction table.

[EntryChecks](../EntryChecks/Program.cs) compares both schedulers on 12,288 generated combinations of partial arithmetic, call forwarding, shared reads, skipped branches, grouped writes and independent completion. The comparison checks callback multiplicity and the required ordering of each join. Independent predecessors need no fixed order. Both paths also run the checked [model-language fixtures](../ModelLanguage/) and [calendar service](../../examples/periods/).
