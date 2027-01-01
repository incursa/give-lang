# Give application studies and research log

This file keeps the detailed application studies and checkpoints. Use the
[roadmap](ROADMAP.md) for priorities, [north star](docs/north-star.md) for
product direction and [decision register](docs/decisions/README.md) for
settled rules. Check [design notes](docs/design/README.md) before extending a rule.

[Language 101](examples/learn/Language%20101.md) · [Try Give Workbench](Experiments/Editor/Inventory.md) · [Library APIs](Experiments/DeveloperPreview/Libraries.md) · [Debug HTTP](examples/learn/Units.md) · [Language reference](Experiments/DeveloperPreview/Language.md) · [Feature inventory](Experiments/LanguageBreadth/Surface.md) · [Delivery status](#delivery-and-compatibility)

## Research goals

1. Make ordinary applications and the [Give frontend](#self-hosting)
   easier to write in Give. Start with missing language constructs, typed
   component boundaries, text, collections and resource limits. Use a
   second independent caller for each compiler change.
2. Keep **CIL** as a primary target and support C# hosts. Compare the JIT
   and Native AOT on the same programs. Report correctness, memory, work
   avoided and elapsed time separately. Track where generated code still
   requires a hand-written host to implement part of the algorithm.
3. Support three compilation targets. Emit CIL, use the same CIL for
   Native AOT, or emit WebAssembly. Reject an unsupported combination
   before writing output. Keep direct C generation and Clang outside
   the active toolchain. Preserve their source for future evaluation.
4. Keep device placement research separate from product compilation.
   Compare proved pure work with its CPU result. Never retry effects.

**Self-hosting has its own test.** A Give compiler builds the next
compiler from Give source, then that compiler rebuilds itself and passes
the reference checks. The output can be CIL. The implementation language
of the compiler, execution target and host interop are separate decisions.

## Run what exists today

**Start on an Apple silicon Mac.** Unpack [Give for Mac](Experiments/OfflineKit/Workbench/README.md) and open **Check this Mac.command**. Try **Compare prices.html** offline or **Open Give.command** for a private VS Code window. In an empty folder use the [kit's CLI](Experiments/OfflineKit/Start.md) to run `give new .`, `give test Price.gv` and `give run Price.gv 4` for **100**. Developers need no C# project, .NET installation or Give checkout. The compiler still uses C# and .NET internally.

**Choose the target explicitly.** The checkout and the [Mac kit](Experiments/OfflineKit/Native.md)
accept `give compile --target TARGET [LIBRARIES...] PROGRAM.gv NEW_DIRECTORY`.
Use `give compile-plan --target TARGET PLAN.json NEW_DIRECTORY` for a
[saved model](Experiments/OfflineKit/README.md#compile-a-saved-model).
Choose one of the targets below or request [both numeric images](docs/decisions/0001-compilation.md#command-compatibility)
with `cil,wasm`. The compiler rejects missing, unknown
and unsupported selections before publishing a directory. It never picks a
different target because of a program's signature.

| Choice | How the app runs |
| --- | --- |
| `cil` | Run the managed Console application with .NET or call the numeric library from C#. |
| `aot` | Compile the same CIL with .NET Native AOT for the current machine. The resulting app needs no installed .NET runtime. |
| `wasm` | Load the numeric export in a Wasm host. For Console, the supplied Node adapter handles text and terminal I/O. |

**One library, two callers.** Share the [price calculation](Experiments/OfflineKit/Split/Rates.gv)
between an [interactive shop](Experiments/OfflineKit/Split/Kiosk.gv) and a
[numeric caller](Experiments/OfflineKit/Workbench/assets/Split/Estimate.gv).
The [checkout recipe](Experiments/OfflineKit/README.md#build-the-shop-from-a-checkout)
uses the same two files for each target. Check 13 labels at 160 cents, then
change the price per sheet from 80 to 90. A new build should return 180.
Already compiled files should still return 160.

**Keep execution and packaging distinct.** The checked runner remains
the language reference. The Mac kit's `give build` packages a checked
plan and its player. Compilation never substitutes a player. Standalone
target coverage starts with the print shop and signed integer calculator.
Track missing operations as language and library work, including the
[collection and loop examples](examples/collections/README.md). A clean
machine trial, runtime updates, signing and notarization remain open.

## Self-hosting

The self-hosting team owns the evolving Give lexer, parser, error recovery,
binder integration and bootstrap tests. It uses the compiler as a real
application and reports the smallest program that exposes a language gap.
Architecture owns the language rules, standard library priorities, compiler
and target contracts, developer workflow and release criteria.

Keep the [checkout frontend](Experiments/SelfHosting/README.md) as a fixed
integration fixture. Grammar and recovery work belongs in the self-hosting
project. Use its results to test general features against a second application
and document any differences across source, packages, debugging and deployment.

**Current evidence.** The [compiler](Experiments/ScaleChecks/README.md#when-a-function-exceeds-256-activities)
can retain a pure helper or split a guarded function and carry several lazy
results across the cut. Each plan still has at most 256 activities. The
[function tests](Experiments/ExpressionChecks/FunctionPartitionChecks.cs)
exercise early returns, a two-price library, loop state, failure order, source
locations and the cost of a skipped call.

Pure loop partitioning removed 27 artificial one-visit loops in the checkout
fixture. Interpolation and reduction frames use a [typed stack](examples/collections/Stack.gv).
Pure modules can now [exchange arrays of public records](Experiments/LanguageChecks/Modules.md#record-arrays-between-modules).
The fixture calls `Parse(Tokens(source))` with a typed collection. An
[independent measurements client](Experiments/ArrayChecks/ModuleArrays.cs)
checks the same rules with validation, immutable updates and lazy fields.
The [batch example](examples/collections/batches/README.md) now passes
`Report` → `Batch` → `Reading[]` and `Warning[]` between pure Give modules.
[Two callers](Experiments/ArrayChecks/BatchRecords.cs) exercise original
and corrected reports, nested validation, selective demand and failure
order from source and pins.

The [trivia example](examples/collections/trivia/README.md) passes a
`LexResult` with per-token `Trivia[]` through two pure libraries. The
[checks](Experiments/ArrayChecks/NestedCollections.cs) cover different
lengths, Unicode, empty children, immutable replacement and failure order.
[Runtime checks](Experiments/LinearColumnChecks/SnapshotChecks.cs) verify
that managed reads can return the same child snapshot. This example leaves
the separate frontend free to adopt the type. These are checkout features.
The reference compiler still builds the package.

The [generated collection family](Experiments/ArrayChecks/Components.md#nesting-and-width-limits)
carries ten levels through a closed generic identity, two Give libraries,
leaf replacement and .NET publication. The separate depth controls first
hit the host at 33 record or array containers, the expression parser at
32 indexed member pairs after a call, and the array layout at 33 nested
arrays. The last two checks project one integer. The same 32-level
projection through local bindings succeeds in both execution modes.

**Integration decision.** Start opt-in comparison at the token and syntax
tree boundaries. Keep the C# frontend authoritative for builds. Run the two
frontends on the same source and import context. Compare trivia, spans,
decoded fragments, recovered nodes, missing tokens and diagnostic order.
Keep each mismatch as a small input. Count an adapter failure or a fallback
to the reference parser separately. Neither establishes agreement.

**Independent frontend check.** A scratch copy of `GiveParity` compiled all
six stages after removing 69 one-visit loops. Local exits became ordinary
branches. The largest parser plan used exactly 256 activities. On the original
corpus the report matched byte for byte across 1,828 inputs, including 444
UTF-16 edits and 1,474 trees with diagnostics. Of 1,825 paired C# binder
checks, 1,737 agreed on rejection and 88 accepted. All 86 emitted plans
matched. Two multi-input cases still hit the same standalone target limit
(`GV3000`). Keep the control that changes a literal in the candidate tree
while holding source and tokens fixed. The plan must change.

The self-hosting project owns adopting those source changes. The compiler
still runs the reference binder. Count the independent name-binding checks
separately from a complete binder in Give.

**When to retire a workaround.** Capture a failing example with the exact
toolchain and limit, add an unrelated client and regression test, then have
the self-hosting project rerun the original case without the workaround.
The [loop checks](Experiments/ExpressionChecks/LoopPartitionChecks.cs)
cover retained steps. Keep a small reproducer for each remaining refusal.
The [parcel desk](examples/collections/growth/README.md) now combines
`Stack<Parcel>`, `Buffer<Parcel>` and `List<int>`. The managed runners share
immutable pages across versions. Old snapshots, reset, replacement and an
unselected fallback are covered in checked, prepared and async execution.
At four times the input the [allocation checks](Experiments/LinearColumnChecks/README.md#allocation-check)
grew by about 4.0 to 4.3 times across four workloads. The checkout lexer
also used less allocation on three real files with the same output digests.

| Priority | Gap | Evidence needed next |
| --- | --- | --- |
| P0 | Compiler expansion | [Serial completions](Experiments/ExpressionChecks/CompletionPartitionChecks.cs) now cross private calls. A 200-update chain skips all generated calls on early exit, and 256 successive early returns fit. A 257th nested guard remains a separate depth limit. Keep borrowed views and host operations inside their verified lifetime. |
| P0 | Typed storage | [Explicit trimming](examples/collections/growth/README.md#drop-unused-positions) and [generated CIL](Experiments/LinearColumnChecks/README.md#in-memory-cil) now cover deep pops, reset and snapshots. On the measured text column, trimming reduced reachable backing arrays from 523,265 to 49 bytes when the original was released. Review the quadratic logical scan budget independently of physical page sharing. |
| P0 | Component interfaces | [Typed .NET calls](Experiments/ArrayChecks/Components.md) now cover whole-result publication and nested inputs. Released input and result batches are collectible while the binding stays live. Compare the frontend's trivia and spans when it adopts the nested type. |
| P1 | Alternatives | The [closed union example](Experiments/ArrayChecks/alternatives/README.md) passes four token kinds with separate trivia through two pins. The compiler checks coverage and the editor resolves arm bindings and case owners. [The assembly example](examples/collections/assembly/README.md) carries validated record references in alternatives. A 4,096-node chain takes 4,096 visits. A self-reference fails the earlier-row contract. Direct recursive layouts remain open. |
| P1 | Cursor loops | [Signed runtime starts](Experiments/DeveloperPreview/Language.md#finite-loops) cover nonzero starts, early exit and empty intervals across checked, CIL, JS and Wasm execution. [Bounded `while`](Experiments/DeveloperPreview/Language.md#advance-a-cursor) now rejects a non-progressing path. The [field reader](Experiments/TypesBcl/ScalarText/checks/FirstField.gv) advances by one or two scalars. [Packing](Experiments/NumericHost/examples/Packing.gv) carries two live locals on checked, JIT, Wasm, JS and Metal. [Pages](Experiments/TypesBcl/Binary/Pages.gv) takes a new stride on each record, guarded against invalid lengths. Keep progress evidence local to the tested binding. |
| P1 | Text construction | [FieldLog](Experiments/TypesBcl/ScalarText/Cursor.md#build-a-log-with-ordinary-addition) builds 120,310 UTF-16 units in one final copy after 61,440 joins and bounded suffix packing. Separate the cost of repeatedly reading the entire prefix. Compare the separate frontend before removing any of its batching. |
| P1 | Source locations | [Immutable cursors and source spans](Experiments/TypesBcl/ScalarText/Cursor.md) now use scalar positions. Managed and JS runners reuse sparse UTF-16 offsets. Retain malformed-input, combining mark and CRLF checks when the separate frontend adopts them. |
| P1 | Resource budgets | Ordinary loops accept host visit limits. The [frontend comparison](Experiments/SelfHosting/README.md#repeat-with-a-managed-heap-limit) passed with a verified 768 MiB managed heap. [Delayed totals](Experiments/ModelLanguage/Blocks.md#keep-a-running-total-until-someone-asks-for-it) preserve fault order across variable strides. Test just below, at and above the allowance and distinguish historical fold limits. Report exhaustion without a successful prefix. Investigate retained memory on the frontend's own sources. |
| P1 | Module tooling | The [component commands](Experiments/ArrayChecks/Components.md#run-and-test-a-function-from-the-checkout) can inspect and test one public pure function using editable source and exact library pins. [Compare a saved interface](Experiments/ArrayChecks/Components.md#check-an-interface-before-upgrading-a-library) against source or pins. A changed public field points at the owner's declaration. Check behavior separately, especially after validator edits. |
| P2 | Recursion | [Rental](Experiments/NumericHost/README.md#close-a-rental-account) uses a pure, directly recursive function with a decreasing integer and a lazy fee. The compiler uses a bounded loop. Compare branching and mutual recursion against the [typed arena](examples/collections/assembly/README.md) and an explicit stack. |
| P2 | Shared text utilities | The [JSON label exercise](Experiments/TypesBcl/Json/README.md) uses hex fields, a quoted string, a scalar error position and paired UTF-16 escapes. 4,704 cases per execution mode include invalid positions and malformed escapes. Compare usage in the independent frontend before replacing its recovery logic. |

**What crosses a call.** A Give caller can count readings without evaluating
an unused conversion. The [host checks](Experiments/ArrayChecks/TypedComponents.cs)
verify that publishing the entire report observes that failure. They also
pass variable-length tokens and trivia in both directions, check the
original validators and preserve a detached snapshot across edits. The
separate parser can use this contract independently of grammar coverage.

## Large collections and delayed work

[Count names](examples/collections/words/README.md) or
[look up an unsigned parcel ID](examples/collections/ids/README.md).
[Receive parcels](examples/collections/receiving/README.md) through a
dictionary with a different number of tags per dock. Group, select and
match the result in three Give modules. The only conversions to and
from JSON in the exercise are at the process boundary.
The dictionary owns its routing function in Give. Text collisions and
IDs one apart above 2⁵³ must stay distinct. Neither uses a narrowing
conversion as the equality test.

The [bounded history checks](Experiments/LinearColumnChecks/README.md#when-a-lookup-waits-until-the-loop-is-over)
cover ordinary updates, early exits, nested calls, recovery and exact
budgets. A local run of the original two-million-update word counter
finished with 8,069 (7,813 hits XOR 256 keys) and about 144 MiB peak
process memory under a 512 MiB
managed heap limit. At 32,768 updates on the same machine, memory fell
from about 276 to 128 MiB and elapsed time rose from 1.64 to 2.73 seconds.
The [first-input analysis](Experiments/MapExecution/FirstInput.cs)
now finds the prior key column through three ordinary helpers. With
32,768 updates, an instrumented run built 90,112 visit frames instead of
118,784. It returned 384 both times. These counts include reconstructed
work. The program still owes the same calls and visits. A later lookup
can still rebuild earlier windows to request the values. Keep that cost
visible when comparing stores and preserve failures in unused fields.

The [numeric demand check](Experiments/Library/NumericState.Demand.cs)
can prove that some nested calculations are needed through a loop's
running field. The checked reader, CIL and Wasm agreed on six forms of
one particle calculation. A field overwritten before use can still skip
a traversal, so the compiler continues to refuse unproved cases.

## Inventory and scheduling

**One inventory order now combines supplier waits, shared work and ordered writes.** [Dispatch.Place](Experiments/WorkerChecks/Dispatch.gv) is ordinary Give. The .NET host sets limits and simulates the suppliers and ledger. Run it from the development checkout with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/WorkerChecks -- --dispatch 2 8 3
```

The arguments select two bins and a worker ceiling. Try `1 8 3` for one miss or `1 7 3` for two hits. This demo offers five inches for the first miss and three for the second. Omit all three numbers to run the [controlled comparisons](Experiments/WorkerChecks/Dispatch.md).

| Decision | What happens on this order |
| --- | --- |
| Skip | Bin 1 holds zero inches and skips the supplier. A separate test supplies zero for a missing bin and records one call. A `255` ends a packing list early. |
| Reuse | Four calls to `Units` scan three inputs. Both subtotals need the same successful scan of `common`. That cuts 12 visits to 9. Two lookups of the same missing bin still make two calls. |
| Overlap | All three scans run while suppliers wait, even with a full pending queue. Controlled checks reached one, two and three simultaneous evaluations. Short runs can use fewer workers. |
| Write | Bin 8 can reply first. The ledger still receives bin 2 for **1,279**, then bin 8 for **773**. Both writes carry the total **2,052**. Cancellation during the first write can leave that write confirmed and suppress the second. |

**Scope.** [Scheduled execution](Experiments/MapExecution/AsyncEntryRunner.cs) is opt-in. [Give](Experiments/MapExecution/EntryRunner.ReadyLoops.cs) looks for direct calls to pure helpers that loop over one request input and return an integer. `serial` boundaries still hold. The checks establish overlap. Speed remains unmeasured. Ordering applies to one receiver and provides no rollback.

## Next acceptance journey

**Pass one result between ordinary libraries.** Start with the
[measurement example](Experiments/LanguageChecks/Modules.md#record-arrays-between-modules).
Move a batch containing readings and diagnostics into a library, keep
the calculation in a second library, and give the same result to two callers.

1. One caller asks for a count. Check what actually ran, including validation
   and any skipped conversion. The other requests the complete result. An
   invalid item must identify its source and prevent partial publication.
2. Run unchanged code from editable files and verified modules. Replace
   a validator and reject stale pins. Check saved cases and navigation to
   the defining module. Keep a recorded failure inspectable without rerunning.
3. Compare checked and prepared results and failure order. State explicitly
   which CIL, native, Wasm and host interfaces accept this shape. A retained
   package alone establishes none of those deployment paths.

The self-hosting project can apply the same rules to a token batch when
ready. A second domain prevents a compiler-specific workaround from becoming
the language design.

### Existing end-to-end checks

**[Run the bitset workload from scratch](examples/bitset/README.md).** [`Sets.main()`](examples/bitset/Bitsets.gv) generates two 10-million-bit sets, stores the intersection, counts it and checks **2,502,005**. Each set fits in two pages of 78,125 words. The pages contribute 1,249,406 and 1,252,599. Changing the second offset from 999 to 1,000 produces 2,503,014 and trips the original check.

The experimental `run-columns` command compiles the saved Give program to CIL in memory. The [checks](Experiments/LanguageChecks/columns/check.py) compare individual words as well as totals. Reversing every word in both sets preserves the count. The [earlier timings](#give-only-performance-checks) start with prepared inputs. A future comparison should report generation and counting separately.

**[Compile an immutable parcel desk](examples/collections/growth/README.md#run-the-compiled-version).** Select `run-columns --immutable` for a closed integer entry with private typed collections. The generated CIL handles lazy fields and conditional updates. With 33 parcels it produces 172, the same as checked execution. The checkout command requires a JIT.

**Next debugger check.** Let a developer inspect the [inventory order](Experiments/WorkerChecks/Dispatch.md) in one recording. Show which supplier stayed dormant, which calls shared a result and whether the ledger acknowledged each write. Keep decisions tied to the actual execution so inspection never resends an operation.

**[Try Give Workbench Replay](Experiments/Editor/Inventory.md#try-a-bin).** Today the separate pure Desk app supports replay. Bind Desk and its four libraries. Bin `7` gives `3302`. Try `12`, then [follow the overflow](Experiments/Editor/Inventory.md#follow-an-overflow-through-three-files) with **Give: Replay Last Run**. The signed 0.14.40 checkpoint predates both workflows.

### Related developer checks

[Compare the two inventories](examples/collections/inventory/bins/typed/frozen/README.md). Both use `BinId` and `Inches` directly. The [ordinary dictionary](examples/collections/inventory/bins/typed/README.md) needs `equality(number);`. The [indexed dictionary](examples/collections/inventory/bins/typed/frozen/Locations.gv) also needs `ordinal(number);` for a lossless index key.

| Developer task | What to check |
| --- | --- |
| [Trace the original failure](Experiments/Editor/Inventory.md#follow-an-overflow-through-three-files) | On bin 12 the multiplication fails in `Length.gv`. Follow the call stack through both Stock functions to Desk. Bin 0 fails a generated check without a source location. Bin 1000 fails Stock’s upper limit. |
| [Change a library](Experiments/Editor/Inventory.md#catch-a-changed-input) | Change bin 7 from 13 to 14 inches. Case 2 catches the change from 3302 to 3556. Compare bin 12 in both applications. The desk reports `Overflow`, while the counter can return its position, 2. |
| [Follow a lookup](examples/collections/inventory/bins/typed/frozen/README.md#distinguish-two-zeroes) | Bin 1 returns zero locally. Bin 8 must request a reply that also happens to be zero. Inspect the wait, cancel and drain, then retry explicitly. Replacing the caller must invalidate read approval. |
| [Encode a message from C#](Experiments/PayloadWriter/README.md#write-a-compact-message) | The unchanged Give library encodes ID 300 and `Hi` as `AC 02 02 48 69`. A short buffer stays untouched. The next limit is a loop whose bound comes from the request. |
| [Check a scheduling decision](Experiments/TranslationChecks/LoopAdmission/README.md) | The independent model catches three unsafe early starts even when the answer is right. The test covers bounded queues. [Separate worker tests](Experiments/ScalarActivationChecks/ThreeWorkerChecks.cs) check actual overlap. |

**Later editor check.** Try the same five pure inventory files on a local HTTP request. Verify the program, source locations, validation and error order against the recorded run. A breakpoint on the multiplication should hold the response, cancellation should drain it, and an edit should retire the session. The current live HTTP example has a [two-file boundary](Experiments/Editor/LocalHttp.md).

## What the language does today

| Area | Working evidence | Gap to close |
| --- | --- | --- |
| Syntax and types | [Give programs](examples/learn/Language%20101.md) use typed and inferred locals, checked integers, text, records, contracts, branches and finite loops. | [Language inventory](Experiments/LanguageBreadth/Surface.md) tracks floating point, exhaustive matching, escaping closures and general recursion. |
| Generics and standard library | [Generic equality](Experiments/GenericForeachChecks/README.md#search-by-equality) supports `Contains<T>` and [sets of bin IDs](examples/collections/sets/README.md). [Calendar, text and binary libraries](Experiments/TypesBcl/README.md) have real callers. | Generic bodies remain restricted. Try [nested traversal](Experiments/LanguageBreadth/GenericsAndCollections.md#start-with-ordinary-code) to test helper calls and early exits. |
| Module composition | [Nested record collections](Experiments/LanguageChecks/Modules.md#collections-inside-array-elements) cross pure module calls. [Typed components](Experiments/ArrayChecks/Components.md) can publish complete results. | Verify deeper families, ownership and deployment with the [composition requirements](docs/specs/composition.md). |
| Constants and verification | The compiler [freezes the morning picks](examples/collections/sets/Picking.gv). A [translation check](Experiments/TranslationChecks/README.md#check-a-route-with-validated-keys) proves a time calculation can drop an array read while preserving two complete validation paths. | An altered validator can still pass every default sample. The checker must withhold proof until it can account for the change. [Signed reduction checks](Experiments/TranslationChecks/Grouped/README.md) cover the arithmetic of reordered contributions. A general scheduler proof remains open. |
| Async, ordering and resources | [Two supplier reads](examples/collections/inventory/bins/supply/order/README.md) can wait together. Separate `serial` statements order them. [HTTP methods for C#](Experiments/TypesBcl/Http/README.md#calling-the-built-in-client-from-c) release the caller during a pending exchange. | General suspension, long-lived streams and the lifetime of borrowed data across waits remain open. [A canceled write](Experiments/DeveloperPreview/Async.md) may have committed. |
| VS Code and documentation | [Workbench](Experiments/Editor/Inventory.md) runs and tests a pure integer caller with 1–15 editable libraries. Replay shows the original operations and final result without running again. | Replay needs a complete recording and a mapped caller. It omits intermediate values. A clipped run still shows its result. [Debug Local HTTP](examples/learn/Units.md) supports a separate caller and one library. |
| Portable model and deployment | [Hand-authored loops](Experiments/ModelLanguage/Loops.md) preserve early exit and order. [Numeric programs](Experiments/NumericHost/README.md) have checked, CIL, Wasm and Native AOT paths. | The retained .NET host supplies async providers. The [CIL experiment](Experiments/Library/Cil.md#scheduling-pure-synchronous-pairs) dispatches selected operands. The loop scheduler below has separate coverage. |

**Working checkout.** [Calculate a threshold in a library](examples/fares/Loop.md#calculate-the-minimum-in-a-library) · [Inspect worker limits in VS Code](examples/fares/README.md#compare-worker-limits-in-vs-code) · [Try the CLI](#specialization-and-scheduling). The signed 0.14.40 checkpoint predates these experiments. The development kits use isolated editor profiles. The implementation lead owns the shared build and integration checks.

### Let a library set the repair minimum

[RepairPolicy.gv](examples/warehouse/RepairPolicy.gv) adds a base time to the larger of the crew and tool allowances. [Allowance.gv](examples/warehouse/Allowance.gv) uses the result as the minimum time that must remain after picking. Changing just the inputs on one 600-minute shift produces four schedules.

| Base, crew, tools | Minimum | Earliest repair start | Total |
| --- | ---: | --- | ---: |
| 80, 16, 8 | 96 | With local picks and delays | 326 |
| 80, 16, 17 | 97 | With remote picks | 326 |
| 200, 41, 88 | 288 | After remote picks | 326 |
| 201, 41, 88 | 289 | Skipped | 312 |

At the start Give can guarantee 96 spare minutes. After local picks and delays finish, it can guarantee 240. The actual remainder is 288. The [scheduler](Experiments/MapExecution/ScalarRunner.Rebase.cs) follows the selected inputs in the linked plan and bounds the checked addition. A negative adjustment can make this bound conservative. If the proof fails, ordinary evaluation decides. A local early return still skips the policy entirely.

**[Check a scheduling decision independently](Experiments/TranslationChecks/LoopAdmission/README.md).** With 14 minutes available, two local picks can use the entire shift. Even if today’s local queue is empty, the scheduler cannot assume that a delay tally will be needed before it knows the work. The reference checked 685 jobs in two declaration orders at one, two and three workers. All 4,110 comparisons passed. It rejected three deliberately unsafe decisions even when the recorded answer and operation counts were unchanged. This is finite evidence about eligibility. The [held-worker checks](Experiments/ScalarActivationChecks/ThreeWorkerChecks.cs) test actual overlap.

Run `dotnet run -c Release --project Experiments/ScalarActivationChecks -- --shifts` and find **Repair policy**. [Runtime checks](Experiments/ScalarActivationChecks/AllowanceChecks.cs) held repairs open through all 24 remote visits in both prerequisite completion orders. The policy had executed zero times when remote picks closed and once by normal completion. An independent model checked 12,402 inputs in both loop orders, including 117 cases where evaluating the unused policy would have overflowed. The [scheduling rule](Experiments/MapExecution/LoopReuse.md#bounding-a-library-result) is experimental. The default runner stays ordered.

<details>
<summary>Quick starts for the isolated Units Lab and the checkout HTTP task</summary>

**[Write, debug and test a units service in your own folder](examples/learn/Units.md).** In the macOS Give Units Lab kit, double-click **Open Give.command** and choose a new folder. Follow `Start.md` in the kit. The isolated VS Code window has its own compiler and debugger. The installed 0.14.40 extension is unchanged.

1. Create `Length.gv` and `Bench.gv` with **Give: Create or Save as Give Project**. Select both in **Give: Bind Library Consumer**.
2. Set a breakpoint on the multiplication in `Length.gv`. From `Bench.gv`, run **Give: Debug Local HTTP**. Click **Give HTTP** in the status bar and paste the copied request into a terminal.
3. The request waits at 12. **Step Over** twice shows 254 and then 3,048. **Continue** returns 304.8 mm in tenths. **Stop** closes the server.
4. Save [six test cases](examples/learn/Units.md#save-the-six-predictions) in `Bench.gv.tests.json`. From `Bench.gv` choose **Give: Test Bound Cases**. The tests run without a server.

**[Run a local HTTP server in the Give workspace](examples/learn/LabelStudio/README.md#run-the-vs-code-task)** without an extension update.

1. Open [Give 101](examples/learn/Give%20101.code-workspace), choose **Save All** and make [PrintCost.gv](examples/learn/LabelStudio/PrintCost.gv) the active tab.
2. Press **⌘⇧P** → **Tasks: Run Task** → **Give: Run Local HTTP**. Press **Enter** for `Sheets.gv`.
3. When the server is listening, type `13` for 160 cents, `-1` for a contract failure and `13` to see it recover. Press **Ctrl+C** to stop.

[Language basics](#language-basics) · [Two-terminal walkthrough](examples/learn/LabelStudio/README.md#try-it-in-vs-code) · [HTTP requests and limits](Experiments/Web/README.md#request-and-process-limits)

</details>

<details>
<summary>Scheduling evidence, examples, limits and counterexamples</summary>

### Specialization and scheduling

**What happened to the work?** Compare the [language rules](LANGUAGE_DESIGN.md#demand-specialization-and-parallel-execution) with these observations. A program can exhibit several in one run.

| Observation | Evidence to look for | What Give decides |
| --- | --- | --- |
| Skipped | An ineligible trip returns 0 even with a zero divisor. The division has zero attempts and zero hits. | A branch leaves work undemanded. A failed prerequisite can also prevent execution. |
| Reused | Two eligible trips need the rate. The second uses the first successful quotient. | A pure value stayed fixed. Guards and mandatory predecessors still apply on each use. |
| Waiting concurrently | Both [supplier reads](examples/collections/inventory/bins/supply/order/README.md) are pending. One worker still completes another calculation. | Independent reads may start up to the request limit. Two outstanding requests need no second CPU worker. |
| CPU work overlapping | Morning and evening [fare totals](Experiments/ScalarActivationChecks/ShiftChecks.cs) reach their second visit on different threads before either finishes. | The experimental evaluator discovers the pair in one program. The host sets a ceiling. A requested limit alone proves no overlap. |

Two equal supplier arguments still cause two reads. Reusing one named result causes one. In a `serial` function, two calls within one statement may overlap. Splitting them into two assignments orders the statements. The [request checks](Experiments/WorkerChecks/Requests.cs) also reverse completion order and verify that the same failure wins.

**[Compare separate calls](examples/fares/README.md).** For reuse across calls the host supplies a fixed tariff snapshot. The following commands inspect three trips, run them, then compare four independent batches.

```sh
f=examples/fares
./give explain-binding --source "$f/Tariff.gv" "$f/Trip.gv" "$f/trips.json"
./give explain-binding --run --source "$f/Tariff.gv" "$f/Trip.gv" "$f/trips.json"
./give explain-binding --run --batches --workers 2 --source "$f/Tariff.gv" "$f/Trip.gv" "$f/batches.json"
```

The first command runs zero requests. The second returns 0, 20 and 40. [Eligibility](examples/fares/Trip.gv) controls whether the [division](examples/fares/Tariff.gv) runs. Only cost and ride count determine its value. The report shows one skip, one division and one reuse. Quantity varies, so multiplication runs twice. The [source and pinned checks](Experiments/LanguageChecks/explain_binding.py) also cover a zero divisor and changing the fixed inputs.

**[Compare four batches](examples/fares/README.md#compare-independent-batches-from-the-terminal).** The third command runs ten calls. In batch 3, both calls supply the same ride count but it can vary, so Give divides twice. In batch 4, the zero divisor stays dormant for one call and fails on both attempts. Change `--workers 2` to `--workers 1`. The answers and reuse decisions stay the same. Peak active calls can be one even with two workers.

**Scope.** Each [binding](Experiments/MapExecution/ScalarRunner.Binding.cs) runs its calls in order on a single pure body with a flat input record of up to 64 `int`, `long` or `bool` fields. Guards and `serial` prerequisites still apply. The host schedules independent batches. We measured [work and overlap](LANGUAGE_DESIGN.md#demand-specialization-and-parallel-execution), with elapsed time and scaling still open.

**[Inspect the same trips in VS Code](examples/fares/README.md#compare-worker-limits-in-vs-code).** Bind the two source files and select `Trip.gv`. Choose **Give: Inspect Bound Work** for predictions or **Give: Run Bound Work** for checked calls. Choose `batches.json` and a worker limit. Compare division in batch 1, call 3 with batch 3, call 2. Both use a rate of 10. Only the first reuses it. Navigate to the caller or `cost / rides` without executing another trip.

**[Compare automatic scheduling and explicit work submission](Experiments/WorkerChecks/README.md).** Use [`-- --dispatch`](Experiments/WorkerChecks/Dispatch.md) for the combined Give order above. In the original `dotnet run -c Release --project Experiments/WorkerChecks` comparison the host separately submits two shelf totals while both reads wait. Two workers finish in reverse order and return 2,794 and 6,858 in input order. Append [`-- --admission`](Experiments/WorkerChecks/README.md#share-a-limit-across-producers) for queue limits or [`-- --riders`](examples/fares/README.md#run-independent-rider-batches) for 16 trips with six divisions and four reuses. A full queue refuses new work. Canceling active work keeps its lane reserved through cleanup.

### Why the first demand matters

In [Day.gv](examples/fares/Day.gv), the [scalar evaluator](Experiments/MapExecution/ScalarRunner.Loops.cs) distinguishes captured values from the loop item and running state. The item controls the branch. Only the captured cost and ride count determine a successful quotient. The cache belongs to that loop invocation. A later day starts fresh. The [checks](Experiments/ScalarActivationChecks/LoopChecks.cs) cover a changing divisor, validation, failure recovery, two uses of the same step, cancellation and a separate area calculation.

**Each trip still has to pass validation.** In the `serial beforeCharge` test, the third quantity fails an earlier statement. The saved quotient cannot bypass it. A failed division itself never fills the cache. [Open language question](Experiments/MapExecution/LoopReuse.md) — an unused division at quantity 4 was skipped inside the loop of a `serial` function (result 40). An explicit inner `serial` region forced it (division by zero). Decide whether outer ordering should extend into the loop before changing either behavior.

For a day of trips, quantity 0 skips a trip and 255 ends the day. With `30 / 3` and `[0, 2, 4, 255, 8]`, only 2 and 4 need a rate. Their total is 60. With `30 / 0` and `[0, 255, 1]`, the answer is 0. Moving division ahead of the loop would fault before discovering that the rate is unnecessary.

**Independent check.** An arithmetic model and both .NET scalar modes agreed with the straightforward loop on 1,600 cases. [Computing the rate at loop entry](Experiments/ScalarActivationChecks/LoopChecks.cs) changed 132 outcomes. The following matrix explains why.

- Pair each cost in `[int.MinValue, -29, 0, 30, int.MaxValue]` with each divisor in `[-1, 0, 1, 2, 3]`. Six rates fault, including `int.MinValue / -1`.
- Choose one byte from each of `[0, 1, 2, 255]`, `[0, 1, 4, 255]` and `[0, 1, 254, 255]`. Of 64 sequences, 22 never demand the rate. Those 22 × 6 cases expose an incorrect early evaluation.

### Skipping a trip and stopping a shift

Apply the [day rules](examples/fares/Day.gv) to both shifts. The [named rate](examples/fares/ConditionalShifts.gv) and [library calls](examples/fares/ConditionalFares.gv) work alike. Each 0 means `continue`. Each 255 means `break` for just that shift. Neither path asks for the rate.

| Shift | Input | Charged | Never visited | Subtotal at 30/3 |
| --- | --- | --- | --- | ---: |
| Morning | `[0, 2, 4, 255, 9]` | 2 and 4 | 9 | 60 |
| Evening | `[0, 3, 5, 255, 7]` | 3 and 5 | 7 | 80 |

With one worker or two, the answer is 140 from one division and three reuses. [The checks](Experiments/ScalarActivationChecks/ConditionalChecks.cs) let each shift calculate the rate first, observe both loops active on different threads, then let evening finish first. Another 700 comparisons run without forcing overlap. When neither shift needs a fare, even `30 / 0` stays dormant.

The rules come from the branches in the program. Skipping quantities below 2 and stopping at 200 or above also allowed overlap. A separate `if/else` charged larger trips and subtracted smaller ones. Moving a faulting trip from after a stop to before it surfaced the expected division error.

**Independent model of the linked plans.** Add the empty sequence to the 64 sequences above and pair all 65 mornings with all 65 evenings at each of the 25 tariffs. The named and inline forms agreed with direct checked arithmetic on 105,625 inputs, including which trips needed the rate. Of these, 13,225 never needed it. The model also agreed when evaluating evening first on 49,152 pairs inside the conservative overlap bound.

| Deliberately incorrect change | Outcomes changed |
| --- | ---: |
| Divide before either loop asks | 3,174 |
| Charge a zero quantity instead of skipping it | 1,440 |
| Continue past a stop instead of ending that shift | 25,720 |

Charging zero also changed how often trips asked for the rate in 50,330 cases with the same final value or failure. Compare visits and arithmetic as well as the answer.

### Change the repair minimum without recompiling

[Minimum.gv](examples/warehouse/Minimum.gv) asks whether `jobs.minutes - used >= jobs.minimum`. Meeting the minimum includes all 14 minutes of repairs. On a 600-minute shift, Give initially allows up to 504 minutes for picking. Once local picks and delays finish, it can lower that estimate to 360. The actual total is 312.

| Minimum remaining | Earliest safe start with three workers | Reported minutes |
| ---: | --- | ---: |
| 96 or less | With local picks and delays | 326 |
| 97 to 240 | Alongside remote picks | 326 |
| 241 to 288 | After remote picks finish | 326 |
| 289 or more | Skip repairs | 312 |

The [runtime checks](Experiments/ScalarActivationChecks/MinimumChecks.cs) held three workers open at 96, proved remote picks could finish while repairs were held at 240 and switched from 289 back to 96 on the same plan. Zero qualifies even when remote picks consume the last minute. Exhausting the shift locally still returns immediately.

The [scheduler](Experiments/MapExecution/ScalarRunner.Rebase.cs) must also prove the subtraction fits a signed integer. With a shift of `int.MaxValue - 1` and two charges of −1, both picks succeed but the final subtraction overflows. Even a negative minimum cannot make repairs safe to start there.

The runtime passed 792 comparisons across one to three workers. An independent model compared 2,913 inputs across four linked forms, including swapped loop declarations and equivalent comparisons. All 36,516 evaluations agreed on answers, failures, loop visits and pricing work, including 125 inputs exactly at the threshold.

### When conditional repairs can start early

[Spare.gv](examples/warehouse/Spare.gv) includes repair time only if picking leaves at least one minute. The [scheduler](Experiments/MapExecution/ScalarRunner.Rebase.cs) first bounds the cost of both queues at 504 minutes. If that leaves the answer uncertain, Give tries again with actual local spending. Local picks use 144 minutes and the remaining 24 picks can cost at most 216, bringing the upper bound down to 360. The original comparison still runs on the actual total.

| Picking budget | Earliest safe repair work on the sample queues | Reported minutes |
| ---: | --- | ---: |
| 505 | Alongside local picks and the delay tally | 312 + 14 = 326 |
| 480 | Alongside remote picks once local spending and delays are known | 312 + 14 = 326 |
| 289 | After remote picks finish with 5 minutes left | 284 + 14 = 298 |
| 291 | Skipped on an exact fit | 291 |
| 144 | Local picks alone use the whole budget | 144 |

**Equality matters.** Give all 56 picks four units each and raise the remote equipment limit to 6 before the adjustment of 2. They use exactly 504 minutes. At 504 repairs stay closed. At 505 a single spare minute triggers the full 14-minute calculation, giving 518 overall.

[Runtime checks](Experiments/ScalarActivationChecks/SpareChecks.cs) held repairs open while all 24 remote picks finished, with either prerequisite finishing first. They also checked cancellation, signed costs and a failing repair calculation that must stay dormant on an exact fit. An independent model matched checked arithmetic and demand for 1,620 inputs across four linked forms, including 50 exact fits after remote work.

### When remote picks can pass an unfinished report

[Workshop.gv](examples/warehouse/Workshop.gv) computes repair time between two picking loops. Remote picks need the local spending and the delay tally. Only the final addition needs repair time. The [scheduler](Experiments/MapExecution/ScalarRunner.Prerequisite.cs) follows the inputs and guards even when the two middle loops trade places.

| Available workers | What the 289-minute example allows |
| ---: | --- |
| 1 | Evaluate in ordinary demand order. |
| 2 | Run local picks and delays together, then remote picks and repairs together. |
| 3 | Start repairs alongside local picks and delays. Whichever worker finishes the second prerequisite starts remote picks. Only the final addition waits for repairs. |

The [three-worker checks](Experiments/ScalarActivationChecks/ThreeWorkerChecks.cs) held repairs open on a third thread until remote finished. Both declaration orders and either handoff gave **284 minutes of picks and 298 minutes overall**. Local spent 144, delays reduced the remote limit to 3, remote spent 140 and repairs added 14 outside the picking budget.

The [two-worker path](Experiments/ScalarActivationChecks/WorkshopChecks.cs) remains available if the third worker arrives late or the delay total must be known first. When Give cannot rule out a remote arithmetic fault, it defers repairs until remote succeeds. If the program requests repairs only when time remains, an exact fit at 291 skips them entirely.

**[Why an early start needs a separate check](Experiments/MapExecution/LoopReuse.md#starting-a-mandatory-sibling-early).** Three delay bytes can sum to 765. With a remote limit of `int.MinValue + 764`, delays of `[1,0,1]` give 158 overall. The same length with `[255,255,255]` overflows when calculating the cutoff. Starting repairs unconditionally would run a loop the second call must skip.

An independent model checked both declaration orders on 5,664 inputs. In 1,021 cases its bounds allowed repairs to start immediately. All eight possible completion orders matched ordinary checked arithmetic, including 56 cases where repairs overflowed and 18 where only the final addition overflowed. These comparisons check results and demand separately from thread overlap.

### When the middle loop sets the remote limit

In [Adjusted.gv](examples/warehouse/Adjusted.gv), remote picks need the local subtotal and a limit computed from the delay tally. Give can start local work and the tally together when it [proves](Experiments/MapExecution/ScalarRunner.Prerequisite.cs) local work will leave room and the first remote visit must use the tally. It checks lengths and inputs without scanning the queues. An empty remote queue skips the tally.

Try the [warehouse walkthrough](examples/fares/Loop.md#start-remote-picks-when-both-inputs-are-ready) with safety 4 and both equipment limits at 5. Each pick costs 1 minute plus 2 per unit. The delay tally reduces the remote equipment limit from 5 to 3.

| Minutes | Same queues and delays of 1, 0, 1 |
| --- | --- |
| 144 | Local spending exhausts the shift. Neither later loop opens. |
| 288 | The local upper bound is 32 × 9 = 288. Give keeps the loops ordered and returns 284. |
| 289 | Local picks and the tally overlap. Either can finish first. Remote starts with 144 spent and a limit of 3, accepts 20 picks at 7 each and rejects the next. Total 284. |

Starting remote with a fresh budget would spend 312 minutes on the 289-minute shift. Changing the adjustment from 2 to 3 skips all remote pricing.

The [two-worker checks](Experiments/ScalarActivationChecks/PrerequisiteChecks.cs) force both completion orders. A required tally failure or cancellation at the handoff drains both workers and keeps remote closed. If a guard might skip the tally or a handler could recover its failure, Give keeps ordinary demand order. A separate model of the linked steps agreed with checked integer arithmetic on 23,616 inputs, including empty queues and overflow. This is a bounded check of pure byte loops.

### Named limits and intervening work

[NamedLimits.gv](examples/warehouse/NamedLimits.gv) selects a limit above each loop. [HelperLimits.gv](examples/warehouse/HelperLimits.gv) moves the same decision into the imported [Tighter](examples/warehouse/Limits.gv) function. Give expands that pure helper into a comparison and a choice. The scheduler follows the selected value when it can establish the comparison from this call’s signed inputs.

- **Skip.** With a 144-minute budget and effective limits of 4 locally and 3 remotely, local work uses the whole budget. The early return skips the remote limit, the remote loop and the delay total.
- **Reuse.** At 480 minutes with the same limits, the [runtime checks](Experiments/ScalarActivationChecks/NamedLimitChecks.cs) show one calculation per limit and 54 reuses over 56 visits. The scheduler checks the comparisons separately. A new call starts fresh.
- **Overlap.** On the [same queues](#which-limit-controls-each-queue), changing safety from 4 to 5 and back gives 312 → 474 → 312 minutes of picks. The two queues overlap at 4 and spend in order at 5.

**What about a loop in between?** [WithDelays.gv](examples/warehouse/WithDelays.gv) sums delays between the two queue loops in the source. Its final expression `used + extra` needs the queue total first. The evaluator can finish both queues, then compute the delays once. With delays of 2, 0 and 5 the reported totals become 319 → 481 → 319. The 480-minute budget covers picking alone. Removing the use of `extra` drops the delay loop from the compiled plan entirely.

**Where this generalizes.** The [scheduler](Experiments/MapExecution/LoopReuse.md#named-selections-and-intervening-loops) follows the first required operand through checked arithmetic. In [Report.gv](examples/warehouse/Report.gv), two independent tallies appear between the queue loops. Give finishes the queues first, then evaluates the report. If its multiplication overflows, the last tally never starts. When the result asks for delays first, the [checks](Experiments/ScalarActivationChecks/MiddleChecks.cs) verify ordered execution.

**Independent model check.** Vary all three limits from 0 through 7 at budgets of 144, 145, 456, 457, 480, 520 and 521. The three linked examples, an unused-tally variant and a two-tally report each matched ordered arithmetic on 3,584 inputs. The delay loop stayed dormant in 56 cases. Forcing a split regardless of the evidence changed 295 pick totals.

### Which limit controls each queue?

[Constrained.gv](examples/warehouse/Constrained.gv) skips a pick when it exceeds either safety or equipment limits. The [walkthrough](examples/fares/Loop.md#which-limit-applies-to-each-queue) changes all three inputs on one saved program. The shift has 480 minutes.

| Safety | Equipment, local / remote | Effective, local / remote | Bound | Schedule | Minutes used |
| ---: | ---: | ---: | ---: | --- | ---: |
| 4 | 5 / 3 | 4 / 3 | 456 | Parallel | 312 |
| 5 | 5 / 3 | 5 / 3 | 520 | Ordered | 474 |
| 6 | 5 / 3 | 5 / 3 | 520 | Ordered | 474 |
| 6 | 4 / 3 | 4 / 3 | 456 | Parallel | 312 |
| 4 | 3 / 5 | 3 / 4 | 440 | Parallel | 168 |

The [runtime checks](Experiments/ScalarActivationChecks/ConstraintChecks.cs) verified overlap on distinct threads. Raising safety from 5 to 6 has no effect because equipment already limits both queues. The [fare checks](Experiments/ScalarActivationChecks/RuntimeChecks.cs) also combine an inclusive maximum of 8 with an exclusive cutoff of 6. Four prices still share one division.

**One operator changes the policy.** Replace `||` with `&&` in both skip tests. Passing either limit now suffices. The [analysis](Experiments/MapExecution/LoopReuse.md#combining-constraints) must cover the wider alternative. On the first row the effective limits become 5 and 4. The bound rises to 568, so Give spends 474 in order. Applying the earlier proof would allow 488 minutes of work.

**Independent check of the linked plans.** Vary all three limits from 0 through 7 at budgets 456, 457, 480, 520 and 521 on the [same lists](examples/fares/Loop.md#try-an-eight-hour-warehouse-shift). Separate, combined, reversed and negated guards agreed with ordered arithmetic on all 2,560 inputs. For the alternative policy, incorrectly using the tighter limit to schedule the work changed 568 results in the model.

### Runtime limits on the same program

[RuntimeShifts.gv](examples/fares/RuntimeShifts.gv) and [RuntimeFares.gv](examples/fares/RuntimeFares.gv) both use `if (quantity > day.maxQuantity) { continue; }`. One names the rate above both loops and the other calls the tariff library. The [walkthrough](examples/fares/Loop.md#change-the-cutoff-without-recompiling) runs each saved program with different inputs.

With six items per shift at 30/3 and a two-worker ceiling, compare consecutive calls on the same loaded program.

| Budget | Maximum quantity | Spending bound | Schedule | Original lists | Twelve sixes |
| ---: | ---: | ---: | --- | ---: | ---: |
| 601 | 5 | 600 | Parallel | 110 | 0 |
| 601 | 6 | 720 | Ordered | 110 | 600 |
| 601 | 5 | 600 | Parallel | 110 | 0 |
| 721 | 6 | 720 | Parallel | 110 | 720 |

The [runtime checks](Experiments/ScalarActivationChecks/RuntimeChecks.cs) held both shifts on separate threads to verify overlap. The original lists contain no sixes, so measuring only the answer would miss the schedule change. With twelve sixes and a budget of 601, morning spends 360 and evening can accept only four more charges. Reusing the first call’s scheduling decision would overspend by 119.

The [evaluator](Experiments/MapExecution/ScalarRunner.Rebase.cs) follows a signed input or literal through copies into the guard on each operation. It uses lengths and arithmetic bounds, without inspecting individual quantities or demanding the rate early. If the guard gives no upper bound, Give keeps the full byte range. This is an opt-in check for two pure byte loops with a recognized shared subtotal. Ordinary `./give run-plan` remains sequential.

**[An eight-hour warehouse shift](examples/fares/Loop.md#try-an-eight-hour-warehouse-shift).** The two [queues](examples/warehouse/Queues.gv) have different limits. Each [pick](examples/warehouse/Handling.gv) needs setup plus time per unit. Raising only the local limit from 4 to 5 changed the result from 40 picks in 312 minutes of work to 54 in 474. Keeping the old schedule would accept all 56 and overrun the shift by eight minutes.

**Why the limits must stay with their own queues.** Try two local picks of three and four remote picks of seven, with respective limits 3 and 7, setup 3 and unit time 2. The bound is `2 × 9 + 4 × 17 = 86` minutes. At 72 minutes the ordered result is 69. Swapping the limits in the proof would predict 70, and dropping setup would predict 68. Either mistake could admit 86 minutes of work.

<details>
<summary>Independent checks of the linked plans</summary>

An independent interpreter compared each linked plan with checked integer arithmetic in spending order, then in both evaluation orders wherever the bound allowed separate subtotals. These checks model scheduling safety. The [fare](Experiments/ScalarActivationChecks/RuntimeChecks.cs) and [warehouse](Experiments/ScalarActivationChecks/WarehouseChecks.cs) tests check actual overlap separately.

- Both fare plans agreed on 76,504 inputs each. Of these, 66,560 pair `[a, 1]` with `[255 − a, 2]` for every byte `a` and each limit from −1 through 256 plus both signed integer extremes, at 30/3 with budget 601. Keeping the bound from limit 5 would overspend on 685 of these inputs.
- The warehouse plan agreed on 91,697 inputs, including 13,918 eligible for separate subtotals. Swapping the limits in the decision changed 12 outcomes. Omitting setup changed 99.

</details>

### How a quantity filter changes the schedule

In [FilteredShifts.gv](examples/fares/FilteredShifts.gv) and [FilteredFares.gv](examples/fares/FilteredFares.gv) each loop stops on 255 before testing `if (quantity > 5) { continue; }`. Zero still skips pricing. The [walkthrough](examples/fares/Loop.md#filter-quantities-before-pricing) shows how to run the comparison and change the filter.

| Shift | Input | Priced | Subtotal at 30/3 |
| --- | --- | --- | ---: |
| Morning | `[0, 3, 0, 3, 8, 7]` | 3, 3 | 60 |
| Evening | `[0, 2, 3, 9, 8, 7]` | 2, 3 | 50 |

The [scheduler](Experiments/MapExecution/ScalarRunner.Rebase.cs) can use 5 in place of 255 only where the operation’s guards establish that limit. With a budget of 601, the [divisor check](#when-the-shared-budget-cannot-run-out) compares `12 × 5 × 30` with `600 × 3`. Both equal 1,800. This needs neither a scan of the trips nor an early division.

The [runtime checks](Experiments/ScalarActivationChecks/FilteredChecks.cs) kept both loops ordered at 600. At 601 with two workers, both reached their third visit on distinct threads. Evening finished first. Either shift could compute the rate and all four prices shared one division. A one-worker run produced the same 110. The unfiltered programs still need 30,601 to qualify and price nine trips for 500.

**Why the fact stays local.** Filter only morning and try `[5]` then `[56]`. Evening must reject 560 because only 551 remains. Applying morning’s limit to both loops would let them spend 610.

<details>
<summary>Independent checks of the linked programs</summary>

Of the same 1,080 [test inputs](Experiments/ScalarActivationChecks/SharedChecks.cs) per program, 120 qualify under the full byte bound. Using the filter admits 323, matching the two-worker runtime decisions. This counts eligibility. The separate held-visit test demonstrates overlap.

For every pair of bytes `a` and `b`, price `[a, 1]` then `[b, 2]` at 30/3 with budget 201. Both linked plans matched direct checked arithmetic in order and with either shift evaluated first for all 65,536 pairs. Treating 255 as a skip changed 511 results. Pricing before filtering left the answers unchanged but demanded unnecessary prices in 65,487 cases.

Another 12,538 inputs included 588 division failures and 1,044 overflows. The model admitted 3,212 pairs with the filter, up from 573 using the full byte range. Of the admitted pairs, 389 needed no division. Both orders agreed on the result, visits, price attempts and accepted charges. These are model comparisons, separate from the runtime tests.

To reproduce the second set, use all combinations below.

- Pair the two original shifts and `[]`, `[0]`, `[0,5,0,6]`, `[255,1]`, `[6,1]`, `[1,2,3,4,5,6]`, `[254,254]`, `[5,5,5,5,5,5]` in either position.
- Use tariffs `30/3`, `30/−3`, `−31/7`, `30/0`, `0/1`, `Max/Max`, `Min/−1`, `Min/Min`, `8000000/1`, `500000000/1` and `−1/1` with signed 32-bit endpoints.
- For test generation only, take `M` as the ceiling of `5 × combined length × abs(cost) / abs(rides)`, using zero for a zero divisor. Use distinct budgets from `−1, 0, 1, 50, 51, 100, 600, 601, Max, M, M+1, Max−M, Max−M+1` within `[−1, Max]`.

</details>

### Sharing one budget in spending order

In [SharedShifts.gv](examples/fares/SharedShifts.gv) and [SharedFares.gv](examples/fares/SharedFares.gv), one `spent` value passes through both loops. After morning, `if (spent >= day.spendingLimit) { return spent; }` can skip evening entirely. A rejected charge stops only its own shift. With a rate of 10 and a daily budget of 50, the original trips behave as follows.

| Shift | Charge decisions | Total spent | Left |
| --- | --- | ---: | ---: |
| Morning | Accept 30, reject 30 | 30 | 20 |
| Evening | Accept 20, stop before pricing the next trip | 50 | 0 |

At 50, the [runtime checks](Experiments/ScalarActivationChecks/SharedChecks.cs) count seven visits, three prices and two accepted charges. Five items are never visited. The [scheduler](Experiments/MapExecution/ScalarRunner.Pair.cs) keeps this case in order even with two workers.

The named rate already takes one division. With `Fare` inside each loop, the [experimental evaluator](Experiments/MapExecution/ScalarRunner.Sharing.cs) reduces two divisions to one. Evening still checks its guard before reusing the result. A distinct evening divisor forces its own calculation even when the two divisors happen to be equal.

**Why order matters.** Give morning `[3]` and evening `[4, 1]`. Morning spends 30. Evening rejects 40 and never tries 10. Reversing the shifts spends 50. Starting each from zero and clamping the final sum to 50 also gives the wrong answer.

### When the shared budget cannot run out

The [experimental evaluator](Experiments/MapExecution/ScalarRunner.Rebase.cs) checks how the program uses `spent`. Starting both shifts at zero is safe only when doing so preserves every branch and checked operation. If that holds, Give can add the two subtotals at the end. The source still describes one running balance.

**Use the divisor without dividing.** For the unfiltered programs with two nonempty shifts, let `B = 255 × abs(cost) × (morning length + evening length)`. Give checks that the divisor is known and nonzero, then compares two integers.

```text
B <= abs(rides) × min(limit - 1, int.MaxValue - limit)
```

The first margin keeps every subtotal below the budget. The second protects subtraction when a subtotal is negative. The bound is conservative because every byte could be as large as 255 and rounding the rate toward zero can only reduce its magnitude. Admission uses the tariff and list lengths. The first trip that needs a price still computes the rate.

For 12 items at 30/3, `B` is 91,800. The old check needed a budget of 91,801. Now at 30,601 the right side is `3 × 30,600`, just enough to qualify. Reducing the budget by one keeps spending ordered even though the trips still cost only 500.

At 30,601 the [runtime checks](Experiments/ScalarActivationChecks/RoomyChecks.cs) held both shifts at their third visit on distinct threads. Evening finished first. Both source forms gave 500 regardless of which shift computed the rate. Three zeroes skipped pricing. The nine prices used one division and eight reuses. With only skips and stops, neither loop needed the division. Switching to 30/2 at the same budget kept the shifts ordered and gave 750. This is evidence of overlap, with no speed measurement.

<details>
<summary>Independent model, boundary cases and counterexamples</summary>

I evaluated both linked plans against checked arithmetic on 46,656 inputs. Reversing the shifts changed 602 results or failures. In 1,217 more, the final answer agreed but the number of accepted trips per shift differed. Ending the whole day at the first rejection changed 2,337 results. The evening loop stayed closed after 8,442 exhausted budgets and 10,980 morning faults.

The model found 4,046 qualifying inputs, including 1,156 with nonzero cost. Both evaluation orders preserved the answer, visits, pricing, accepted counts and spending per shift. In 56 of these inputs neither loop needed the rate.

Two checks caught incorrect splits in the model. At `int.MaxValue` with a rate of −1 and one unit in each shift, evening must fail on `limit - (-1)`. Independent totals would give −2. Changing just the evening stop test to compare spending against the rate instead of the budget changes the 100,000 example to 210. Splitting it anyway gives 230.

To reproduce, extend the [hard-budget matrix](#enforcing-a-hard-budget-per-shift) with limit 100,000 and shifts `[3]`, `[4,1]` and `[5]` in either position.

For the cutoff checks, pair `[1]`, `[254]`, `[2,0,255,1]`, both original shifts, `[255,9]`, `[254,254,254]` and `[0,0,0]`. Set `K = 255 × combined length` and `T = floor((int.MaxValue − 1) / (2 × K))`. Use costs 1, ±30, ±T and the immediate neighbors of ±T, divisors 0, ±1 and ±3, and limits at and one either side of `B` and `int.MaxValue − B`.

**Independent divisor check.** For the same 810 inputs per program in [SharedChecks](Experiments/ScalarActivationChecks/SharedChecks.cs), the earlier rule qualifies 134 for two workers. The new rule qualifies 164, matching runtime admission. In 24 of those 164 neither shift needs a price. Eligibility alone says nothing about speed. The separate model admitted 9,600 of the 17,280 cutoff inputs, up from 5,376. Both linked programs agreed with checked arithmetic in either order on every newly eligible input.

**Why each divisor belongs to its own calculation.** Model one trip of 254 units in each shift. At 30/7 in the morning and 30/2 in the evening, a budget of 4,000 buys only the morning trip at 1,016. Using 7 to bound both shifts would wrongly admit a split totaling 4,826. With the price `30 / 10 + quantity` and a budget of 300, the answer is 257. Applying the divisor to the quantity too would allow a split totaling 514.

</details>

### Enforcing a hard budget per shift

The [named rate](examples/fares/BudgetShifts.gv) and [library call](examples/fares/BudgetFares.gv) use the same trips as the [stopping threshold](#stopping-at-a-running-subtotal). With 50 for each shift, morning has 20 left when it prices another 30. It stops immediately. Evening can still spend its full 50.

| Shift | Charges priced | Accepted | Never visited | Subtotal |
| --- | --- | --- | --- | ---: |
| Morning | 30, 30 | 30 | 8, 7 | 30 |
| Evening | 20, 30 | 20, 30 | 8, 7 | 50 |

The rejected trip still needs a price. [The runtime checks](Experiments/ScalarActivationChecks/BudgetChecks.cs) count eight visits, four prices and three accepted charges. One division serves all four prices. Both shifts overlap on distinct threads in the two-worker checks. Four items are never visited, and the first rejection stops that shift even if the next trip would fit.

Compare `charge > day.spendingLimit - early` before adding. Checking `early + charge` first could overflow on a charge the program should reject. Calculating the price or the remaining budget can itself fail.

<details>
<summary>Independent model of 29,700 inputs</summary>

Both linked plans agreed with direct checked arithmetic on results, faults, visits and accepted charges. Continuing past an unaffordable trip changed 2,070 outcomes. Rejecting an exact fit changed 762. Trying the sum first introduced 78 overflows and hid 418 failures in the subtraction. For instance, with a budget of `int.MaxValue`, a subtotal of −1 makes the remaining budget too large for an `int`.

Start with the [threshold matrix](#stopping-at-a-running-subtotal) below. Add tariffs `8000000/1`, `1100000000/1` and `-1/1`, budget 50, and shifts `[0,3,0,3,8,7]`, `[0,2,3,9,8,7]`, `[1,254,1]`, `[1,2,1]` and `[6,1]`. Use each shift independently in both positions. Compare the result or first failure.

</details>

### Stopping at a running subtotal

In [LimitedShifts.gv](examples/fares/LimitedShifts.gv) and [LimitedFares.gv](examples/fares/LimitedFares.gv), each shift checks its own subtotal against the same limit **before each trip**. A limit of 50 and rate of 10 give these results.

| Input | Charged quantities | First trip stopped by the limit | Untouched tail | Subtotal |
| --- | --- | --- | --- | ---: |
| Morning `[0, 3, 0, 3, 8, 7]` | 3, 3 | 8 | 7 | 60 |
| Evening `[0, 2, 3, 9, 8, 7]` | 2, 3 | 9 | 8, 7 | 50 |

The crossing charge counts in full, so the total is 110. The [runtime checks](Experiments/ScalarActivationChecks/LimitChecks.cs) hold morning partway through while evening finishes. Nine visits include three zeroes and two stopping checks. The four charges need one division and three reuses. Both first-demand orders passed. Another 864 comparisons check results and visit counts without forcing overlap.

A zero limit stops both at their first check, even if the rate would divide by zero. The threshold cannot guarantee that arithmetic fits. At a rate of 8,000,000 with morning `[1]` and evening `[254, 1, 20]`, limit 1 returns 2,040,000,000. Raising only the limit to `int.MaxValue` makes the last evening charge necessary and the subtotal overflows. Both runs overlapped.

**Independent check.** I compared both linked plans with checked arithmetic on 9,000 input combinations. Checking the subtotal only once changed 1,942 outcomes. Sharing one subtotal between shifts changed 1,342. Clamping the result to the limit changed 2,137. These counts come from a model, separate from the runtime tests.

<details>
<summary>Reproduce the model comparisons</summary>

Use every combination of a tariff, a limit and two independently chosen shifts. Compare the final checked result or failure.

- Tariffs are `30/3`, `30/0`, `-29/3`, `0/1`, `int.MinValue/-1`, `int.MaxValue/1`, `1000000000/1`, `5000000/1` and `30/2`.
- Limits are `-1, 0, 1, 10, 20, 30, 31, 40, 60, int.MaxValue`.
- Shifts are `[]`, `[0]`, `[255,9]`, `[0,3,0,9]`, `[1,2,4,9]`, `[2,0,4,7]`, `[4,2,255]`, `[254,254]`, `[1,1,1,1]` and `[0,1,255,254]`.

</details>

### When can two totals overlap?

[Shifts.gv](examples/fares/Shifts.gv) adds two subtotals. A single request supplies morning `[2, 4]`, evening `[3, 5]` and a tariff of 30 for 3 rides. The host sets a worker ceiling. [Compare the two source forms](Experiments/ScalarActivationChecks/ShiftChecks.cs) at 60 + 80 = 140.

| Evaluator | Divisions with `Fare` inside each loop | Divisions with a named rate | Loop order |
| --- | ---: | ---: | --- |
| Ordinary checked | 2 | 1 | Morning then evening |
| Experimental, one worker | 1 | 1 | Morning then evening |
| Experimental, two workers | 1 | 1 | Both active, either can compute the rate first |

The two-worker test forces each order of first demand. Both evaluators reach the second visit on distinct managed threads before either finishes. Evening finishes first. This establishes controlled overlap. Physical core use and speedup remain unmeasured.

The [experimental evaluator](Experiments/MapExecution/ScalarRunner.Pair.cs) recognizes two pure byte loops feeding a checked sum or difference. It bounds the largest possible change across all branches and visits of the first loop. For a remaining-budget comparison it also checks that subtracting the incoming subtotal is safe at every visit. This needs no scan of future trips. The [shared budget](#when-the-shared-budget-cannot-run-out) has a separate check for both loops. Uncertain bounds, unsupported uses of the subtotal, an unresolved dependency, a serial edge, a visit quota or an ordered observer keep execution inline. An earlier fault can leave the second loop unopened. The default runner still executes these loops in order.

**A useful boundary.** Shifts charges every byte, including 255. With two morning items and rate 4,210,752, even `[255, 255]` fits at 2,147,483,520. At 4,210,753 that input overflows, yet `[1, 2]` succeeds. A conservative estimate using length alone can decline overlap on a perfectly valid day. Fall back to ordered execution and let the actual inputs determine the result.

**How much can the scheduler infer cheaply?** An independent model compared 113,245 morning inputs. Using the actual quotient and allowing empty inputs proved 47,215 safe. A cheaper bound using `abs(cost) × 255 × count` on nonempty inputs with a nonzero divisor proved 26,400 safe without dividing. All those cases succeeded. A further 23,966 succeeded outside even the first bound. These figures compare two arithmetic rules. They measure no runtime speedup.

To reproduce, use every length 0–4 over bytes `[0, 1, 2, 254, 255]` with the costs and divisors above. Add costs one below, at and one above each signed 32-bit endpoint divided toward zero by `255 × length` for lengths 1–4. Check the quotient and its worst-case total in wide arithmetic. An empty shift needs neither.

The [existing CIL pair experiment](Experiments/Library/Cil.md#scheduling-pure-synchronous-pairs) permits a pure right operand to run even when the left fails. That preserves first failure but can perform extra work. Track that distinction in explanations and backend comparisons.

### Which calculations are really the same?

In the linked [Shifts](examples/fares/Shifts.gv) plan, both loops divide at step 9. [Following the operands](Experiments/MapExecution/ScalarRunner.Sharing.cs) through copies and loop arguments leads back to the **same** `day.cost` and `day.rides`, in that order. The next step multiplies by the current trip, so it stays local. Only a successful integer result is shared. A fresh request at 30/2 computes a new rate and returns 210.

**Independent model.** I compared all six ways to interleave two trips per shift in the linked examples. A step number can both miss a valid match and merge different calculations.

| Evening change | Expected total | Why |
| --- | ---: | --- |
| Charge one extra unit per trip | 160 | The same division moves to step 11. Reuse it even though morning divides at step 9. |
| Use a separate divisor field equal to 3 | 140 | Two expressions happen to produce 10. Their inputs can vary independently. |
| Change just that field to 2 | 180 | The rates are 10 and 15. Matching by step number yielded 140 or 210 depending on which loop arrived first. |
| Reverse cost and rides | 60 | `3 / 30` truncates to 0. The same pair of fields in the opposite order describes a different calculation. |

The checked scheduler reproduced these totals. Canceling both loops before their first charges ran zero arithmetic. When an earlier evening calculation failed, that loop needed neither a division nor a cached rate. A separate expression shared both subtraction and multiplication. The matcher pairs sites one to one. Writing the fare twice inside each loop still costs two divisions across the pair.

### Pulling the rate above both loops

[NamedShifts.gv](examples/fares/NamedShifts.gv) moves `var rate = day.cost / day.rides;` above the loops and uses `rate * quantity` in each. Both loops now refer to one expression. The [scheduler](Experiments/MapExecution/ScalarRunner.Pair.cs) checks bounds from the input fields and trip counts without doing the division. The [first trip that needs the rate](Experiments/MapExecution/ScalarRunner.Sharing.cs) calculates it.

**When does the variable have to run?** Two empty shifts return 0 even for a zero divisor. Marking `main` as `serial` or starting the morning subtotal at `rate` makes that division mandatory before either loop opens. Both changes produce `DivisionByZero`. A trip of quantity 0 also needs the rate in this program.

The same check works when morning uses `rate + 1` and evening uses `rate + 2`. Give shares the underlying division, keeps the two adjustments separate and returns 66 + 96 = 162. Cancellation before either charge ran zero divisions. A new request with 30/2 calculated a fresh rate and returned 210.

An independent model of the two linked programs agreed on 2,560 inputs, including 504 division-by-zero and 466 overflow outcomes. Computing the rate on declaration changed nine outcomes, all with both shifts empty. To reproduce, start with the [five costs and five divisors](#why-the-first-demand-matters), add costs 4,200,000, 4,210,752 and 4,210,753, and choose each shift independently from `[]`, `[0]`, `[1]`, `[255]`, `[2,4]`, `[3,5]`, `[255,255]` and `[0,0,0]`.

</details>

<details>
<summary>Developer examples for C# callers, typed inventory, async reads and debugging</summary>

### Try the development checkout

**[Write a variable-length payload](Experiments/PayloadWriter/README.md).** The [Give encoder](Experiments/PayloadWriter/Telemetry.gv) sets the channel and length prefix. The [C# client](Experiments/PayloadWriter/Program.cs) lends two buffers for one synchronous call. On channel 5, `Hi` becomes `05 02 48 69`. A 64 KiB payload needs 65,540 bytes with its header. A short destination (status 6) or overlap with the output prefix (status 7) leaves the buffer untouched.

**[Call an existing library from C#](Experiments/PayloadWriter/README.md#write-a-compact-message).** [CompactMessage](Experiments/TypesBcl/Binary/CompactMessage.gv) uses the existing [variable-length integer loop](Experiments/TypesBcl/Binary/VarInt.gv). The maximum identifier and a 64 KiB payload write 65,549 bytes in one call. The compiler can expand a loop with a literal visit limit and stop at the first complete encoding. The generated header has its own 256-byte limit.

**[Write and read a binary format in Give](Experiments/SensorWriter/README.md).** The [C# app](Experiments/SensorWriter/Program.cs) supplies a `Span<byte>`. The [Give encoder](Experiments/SensorWriter/Encode.gv) chooses the header, byte order and optional field. The generated writer checks the entire result before writing. A short destination returns status 6, zero bytes written and unchanged storage. Invalid data takes precedence. The app passes the seven bytes straight to the Give decoder.

**[Read two sensor measurements from a C# buffer](Experiments/SensorConsumer/README.md).** The [Give decoder](Experiments/SensorConsumer/Sensor.gv) reads a `ReadOnlySpan<byte>` through the generated .NET method. It reports four bytes consumed for the first reading and three for the next. A missing quality byte gives `Bounds` and clears the result even when the byte exists just outside the slice. The [caller](Experiments/SensorConsumer/Program.cs) keeps the buffer stable until the call returns, then advances on success.

**[Return a whole record to C# in one call](examples/periods/Reschedule.md#get-all-five-fields-in-c).** In the development checkout, [link the meeting example](examples/periods/Reschedule.md#run-the-cli) and use `./give build-record` to generate a .NET DLL. The [C# caller](Experiments/RecordConsumer/Program.cs) moves `[2, 5)` to 8 and gets `Change(2, 5, 8, 11, 0)`. Read the five fields only when the status is zero. An invalid meeting clears the whole output. The [first export](Experiments/NumericHost/README.md#typed-record-results-in-net) supports nested records of integers and Booleans on managed .NET.

**[Store typed lengths in an inventory app](examples/collections/inventory/README.md).** This exercise is now in the development checkout. Run it from a terminal at the repository root. `Stock` imports the units lesson’s `Length` and the existing [Page](examples/collections/Page.gv) library. It freezes eight lengths as a `Page<Inches>` at compile time and converts only the one you select.

**[Replace the cut in slot 4](examples/collections/inventory/README.md#replace-a-cut)** with twelve inches. The original 11 cases pass. After the edit the fifth case catches the change from `Overflow` to `3048`. The example uses an experimental [retained package](Experiments/Computation/ApplicationBoundaries.md#private-fields-in-giveentriesv19). The isolated Units Lab still supports one library.

**[Reuse the lookup in another app](examples/collections/inventory/reuse/README.md).** In the development checkout, pack four libraries and run the six saved cases. `Counter` imports only `Desk`, which calls `Stock.Cut`. Changing `Stock` alone triggers a stale pin error. Repacking `Desk` gives `3048` for slot 4 while the original pair still reports `Overflow`. The page stays private.

**[Append a ninth cut](examples/collections/inventory/grow/README.md).** In the checkout, build eight lengths at compile time and add 13 inches at runtime with [Series](Experiments/ArrayExamples/Series.gv). The original still has eight cuts. Index 8 now returns `3302`. Repack the lookup and see why the old consumer’s fifth test needs updating. Older compilers refuse the new library format, but the earlier runtime ran the resulting program.

**[Look up a cut by bin number](examples/collections/inventory/bins/README.md).** The checkout example validates a `BinId` before looking up its number. Bin 1 holds a real zero. Missing bin 2 gets a two-inch spare and returns `508`. Switch the caller to `Corrected` and the fifth test catches bin 12 changing from `Overflow` to `3048`. Both versions pass all 11 cases with their respective expectations.

**[Keep the key typed](examples/collections/inventory/bins/typed/Stock.gv).** The same desk now also works with `Dictionary<BinId, Inches>`. The owner opts into equality on one visible scalar field. `ShelfId` stays distinct. An empty scan needs no comparison, so the rack checks its input in a precondition. [Tests](Experiments/GenericForeachChecks/InventoryChecks.TypedBins.cs) cover duplicate inserts, missing replacements and a failing fallback. Editable and pinned builds produced identical plans for both clients. An independent walk of each plan matched expected results for all 999 legal bins and seven boundary inputs.

**[Count distinct bins](examples/collections/sets/README.md).** Inserting 7, 12, 7 and 1 stores three keys in first-seen order. The compiler freezes the morning picks. Adding 7 again keeps three. Adding 8 creates a new set of four. An empty membership test can skip an unused key, while inserting an invalid key fails its contract. The [set](examples/collections/sets/Set.gv) is ordinary Give.

**[Check an optimization](Experiments/TranslationChecks/README.md#check-a-route-with-validated-keys).** A separate operation multiplies the number of stops by 15. For positions 0 through 4, the lookup contains its own index. The compiler can use that index directly inside the original range check. An independent comparison found only `Dispatch.Minutes` changed. Replacing the last row with 44 made four stops cost 660 instead of 60. Altering the validator for bin 12345 left the callers unchanged, yet correctly prevented a proof.

**[Index a seven-bin rack](examples/collections/inventory/bins/README.md#index-a-seven-bin-rack).** Continue in the same terminal. Adding four cuts changes bin 6 from `508` to `2147483640`. Building the index at compile time preserves that answer and all 11 saved results.

**[Ask a supplier only on a miss](examples/collections/inventory/bins/supply/README.md).** In the checkout terminal, bin 2 gets five inches (`1270`) from a local table. Change the arrival flag and renew approval. The desk now returns a local zero. The four library pins and table stay the same.

**[Inspect both zeroes in VS Code](examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code).** Use the matching development extension in the checkout. After delivery, bin 2 returns zero immediately. Bin 8 waits at [`Supplier(number)`](examples/collections/inventory/bins/supply/Desk.gv) on line 9 and then returns zero. The editor points to this direct call only while it waits. Replay shows the earlier wait as `unmapped`.

**[Quote two bins](examples/collections/inventory/bins/supply/order/README.md).** Try bin 2 in `Order.gv`. Both versions return `1270`. The two supplier reads can overlap, even in one `serial` statement. With separate `serial` assignments, bin 8 waits for the first quote to succeed. In the [host checks](Experiments/LibraryDesk/supplier.py), a failed first quote for bin 4 skipped the second read.

**[Switch between pending calls](examples/collections/inventory/bins/supply/order/README.md#switch-between-the-two-pending-calls).** In the development extension, start the original order with input 2. Choose **Give: Switch Pending Lookup…** and pick #2 for `Quote(8)` or #1 for `Quote(number)`. Both stay on hold. Variables shows their shared `Supplier` expression. Resolve once for the whole order.

**Live debugging limits.** The checked evaluator handles one POST at a time. A simultaneous request receives 409. Stop, edits and closing the window shut down the listener while paused. Save both files, bind again and restart after changes. This covers one pure integer caller and a single editable library without loops. The CIL publisher runs independently.

**What passed.** Six relocated [CIL](Experiments/NumericHost/README.md) services matched 124 expected replies. For 322,122,541 labels, sheet count returned 26,843,546 while price and `serial` sheet count overflowed. The next request for 13 succeeded on all three. The public source command also passed with and without the helper project. A malformed project or stale pin prevented publication.

**[Replay the price calculation](examples/learn/LabelStudio/README.md#replay-the-price-calculation).** The checkout’s `./give trace --source` runs the saved files separately. After your edit it can show 180 while the server still returns 160. The development extension supports [editable replay](Experiments/Editor/DEBUGGING.md#replay-a-price-from-two-editable-files) for reverse stepping.

**[Replay a Console run](Experiments/Editor/DEBUGGING.md#replay-a-bound-console-run)** with the checkout’s development extension. In isolated VS Code tests, [two runs with identical prompts](examples/learn/ConsoleLibrary/README.md#find-which-addition-failed) failed in different files. Replay located one overflow in the caller and the other in its library without running either again. Both editable and pinned copies worked.

**Why temperature conversions?** An independent range check covered all signed 32-bit inputs for the two exact [conversion graphs](examples/learn/Temperature/ThermalUnits.gv). Moving the offset past division changed −1 from 318 to 319. Separately, six variants matched 2,617 cases each on checked .NET, CIL JIT and Node Wasm. These runs test backend agreement on those inputs.

</details>

## Language basics

1. On a Mac, double-click **Open Give 101.command** in `examples/learn`, or open [Give 101.code-workspace](examples/learn/Give%20101.code-workspace) in VS Code. Open [Language 101](examples/learn/Language%20101.md) and press **⌘K V** for the formatted guide.
2. Select [Welcome.gv](examples/learn/Welcome.gv). Press **⇧⌘P**, choose **Give: Run Give** and look for `Hello, Give!` in **View → Output → Give**. Run [Freight.gv](examples/learn/Freight.gv) with `5` for `23`. In the workspace terminal, run `./give test examples/learn/Freight.gv` to check five cases.
3. Open [Squares.gv](Experiments/Editor/examples/Squares.gv) and set a breakpoint on line 5. Choose **Give: Replay Compiler Evaluation** and continue to see `5 × 5` become 25. Then **Give: Replay Scalar Trace** with `4` shows the live multiplication. The sum is 41. [Follow the debugger steps](Experiments/Editor/DEBUGGING.md#follow-a-constant-into-the-running-program).
4. To write your own program, create a new file, select **Give** as the language, type `console` and press **Control+Space**. Choose the starter, then **Give: Create or Save as Give Project**. Save under a new name inside this workspace. Keep the adjacent `.gv.json` file with your code.

Next, try [a Console app with a library](examples/learn/ConsoleLibrary/README.md) or [typed temperatures](examples/learn/Temperature/README.md). The [language reference](Experiments/DeveloperPreview/Language.md) covers syntax and restrictions.

[Build-time example](examples/fastid/frozen/README.md) · [Ordered publication and cancellation](Experiments/DeveloperPreview/Async.md#publication-and-recovery) · [Language coverage](#what-the-language-does-today)

## When a serial write can precede a fault

Suppose `Get(n)` returns `Pair(42, 8 / n)`. At zero, `Console.WriteLine("First " + Get(n).first)` printed `First 42` before division failed in a serial caller. Moving `int a = Get(n).first` into a preceding statement prevented that line. In an ordinary caller both forms succeeded when only the first field was needed.

**Validate before writing.** Use a preceding [serial statement](Experiments/LanguageChecks/Modules.md#serial-call-compatibility) when failure must prevent output. The 0.14.40 .NET checks agreed across synchronous and suspended calls. In 20 competing-fault cases the host rejected the attempted second write. Only `Before` appeared, yet the program still reported division by zero. The final error alone cannot tell you what was written.

## Current limits

### Follow-up work from real libraries

Transport code provides examples for general Give features. Keep the protocol in its own project. The [original study](Experiments/LanguageBreadth/GenericsAndCollections.md#packet-metadata-and-borrowed-storage) identifies the source cases.

| Open question | Next acceptance check |
| --- | --- |
| Should multi-field records support key equality? | First show how comparing a selected field would interact with a validator and a deferred fault in another field. The current declaration requires one visible scalar field on a concrete record. |
| Which dependencies actually block a loop? | Compare `total + (pieces + used)` with `total + pieces + used`. Today two successive additions to the running total keep the plan ordered. Preserve the original overflow point while finding independent work. |
| How will developers see these decisions? | Extend the CLI and editor beyond explicit bindings. Separate predicted eligibility, observed skips, executions, hits, suspended reads and actual overlap. Give the first reason a pair stayed inline. Inspect without rerunning the program. |
| How far can the writer follow the input? | Allow a runtime trip count only with a sound output bound. Test zero trips, early exit, deferred field errors and a short destination. Compare every emitted byte with checked Give and keep the caller’s storage unchanged on failure. |
| When may a pooled buffer be returned? | Trace a borrowed byte through a lazy field, validator and closure. Across a suspended call, prove the last use, transfer ownership, make an explicit copy or reject the escape. Check early exit, faults, cancellation, late replies and exactly one release. |
| What does a multiplexed service need from the BCL? | Exercise two independent clients over bounded queues with per-client ordering, deadlines, cancellation and a slow consumer. Use real callers to test slicing, indexed updates, key comparison, clocks and buffer pooling. Track queue bytes and fairness separately from job count. |
| Can we prove the optimization safe? | Compare demand, validation, checked faults, recovery, effects, lifetime and cleanup against an unoptimized run. Include deliberately wrong transformations. Publish the proof domain and unresolved cases alongside [translation checks](Experiments/TranslationChecks/README.md). Finite agreement alone leaves the general proof open. |

### Give-only performance checks

**Keep these as language and library checks while feature work continues.** The [design](LANGUAGE_DESIGN.md#intrinsics-and-bulk-operations-in-give) calls for complete Give programs with no C# in the workload. The initial ports used a C# driver for loops, buffers and checksums. They measure that combination. Neither measured automatic parallelism.

On 27 December 2026 the M4 Pro ran [Blood 0.0.19](https://github.com/anomalyco/blood/tree/v0.0.19/bench/bvr) and [Rust 1.100.0 with optimized crates](https://github.com/anomalyco/blood-benchmarks/tree/0e90979cd3e180ba52350dc0aea21c9154237f90/benches/bvr41). Blood had the lower median on 28 of 38 comparable rows. Three reference checksums differed. Give covered two rows. These exploratory timings are medians of five rotated passes, each using five inner samples, on battery with other work active.

| BVR-41 workload | Blood | Rust | Give CIL with driver | Expected result |
| --- | ---: | ---: | ---: | --- |
| `bitset_and`, 10 million bits per input | 83 µs | 73 µs | 7,121 µs | 2,502,005 set bits |
| `wire_varint_codec`, 250,000 records | 12.38 ms | 14.44 ms | 108.61 ms | 4,175,116 bytes, checksum `4667030636082247010` |

The [two-loop example](Experiments/ArrayFusionChecks/README.md) now compiles from Give to a standalone CIL method. A separate M4 Pro run on the same input measured 246 µs fused and 387 µs with explicit completion order, with median per-call allocation of 0 and 1,250,048 bytes. Both used population count. Treat the earlier table as historical. The later [vector pass](Experiments/ArrayFusionChecks/README.md#how-give-chooses-vector-code) processed the same 10 million bits in 18.9 µs on one M4 Pro worker versus 244.8 µs for the same fused package with an empty CPU catalog and 51.3 µs for Blood 0.0.19 running just this row. Ten alternating process pairs each used five calls per implementation. Blood materialized an intermediate array. Give also improved the unrelated byte-scale sum from 62.4 to 29.1 µs. The [Native AOT comparison](Experiments/ArrayFusionChecks/README.md#publish-an-array-program-for-jit-or-native-aot) used the same generated assembly and file launcher across 18 balanced rounds. Native AOT took 19.98 µs, JIT 19.92 µs and the original Blood row 52.73 µs. The first 206 Arm64 instructions matched, including the vector loops. One invocation including file reads and process startup took 4.69 ms for AOT and 27.23 ms for JIT. Actual x64 and worker scaling remain open.

1. **Bitsets first.** A hand rewrite reached 337 µs (21.1× faster). It combined counting with masks and shifts, eight word pairs per call and removal of a 1.25 MB temporary. Isolate each change against the same two-pass reference. Check the generated code for an intrinsic, then test fusion, SIMD and worker scaling independently, including empty inputs and partial blocks.
2. **Variable-length codec.** [One ordinary loop](Experiments/BatchCodec/Single.gv) produces 20 independent ranges. [Storage analysis](Experiments/BatchCodec/README.md#storage-lifetime) cut allocations from 14 MB to 2.01 MB with four workers and 2,888 bytes with one. Across 72 M4 Pro rounds, JIT and Native AOT took about 2.96 ms on automatic. Single-threaded Blood took 7.70 ms and led one-worker Give at 8.67 and 8.62 ms. Next, test bounded parallel storage without a barrier between groups of ranges. Keep byte readback, first-failure order and the full-output control.
3. **Measure two questions separately.** Match algorithm, representation and safety checks to assess implementation cost. Then allow idiomatic programs to reach the same observable outcome using demand, reuse and scheduling. The experimental [filter, map and sum](Experiments/ArrayFusionChecks/README.md#filter-transform-and-sum) removes both private arrays on JIT and Native AOT. With mixed input, JIT took 794 µs buffered, 606 µs fused scalar and 28 µs with SIMD. [Helper extraction and scheduling](Experiments/ArrayFusionChecks/README.md#cross-size-learning-and-helper-boundaries) preserved the emitted DLL across three sets of function rewrites. Reusing worker hints and checking call frequency helped JIT but cost Native AOT time on the mixed run. Leave the thresholds experimental. [Histogram and contrast](Experiments/ArrayFusionChecks/Contrast.md) now combine private indexed counts, bounded scans and an output lookup table. JIT matched four-worker Rust on a large synthetic gradient and lost on noise. Next check data with different key distributions and neighborhood dependencies before generalizing the rules. Next check typed lookup, error propagation and the [supplier order](Experiments/WorkerChecks/Dispatch.md). Record work, allocations, waits, actual overlap and elapsed time separately. Keep performance tuning deferred until the paths are comparable.

**What the larger comparison asks of the language.** The comparison
reported matching checksums for all 41 workloads on 29 December.
That experiment used a separate Rust lowering and Rust host bindings.
Count it as evidence for the workload, and track stock compiler coverage
separately. The two repeated stock runs were the bitset and the codec.
The codec's single-worker result still trailed Blood. Its automatic mode
used more than one worker. A later run reported 36 of 41
checksums from Give directly, including those two. Six had JIT and Native
AOT comparisons. A checksum match alone says nothing about speed, memory
use or which targets can execute the program. Keep those results separate.

Prioritize growing immutable byte and text outputs, decoding one bounded
UTF-8 field without copying its neighbors, integer and hex conversion,
and typed lookup on distributions that defeat a dense table. Keep checked
integer operations distinct from explicit wrapping arithmetic. Each
candidate needs an ordinary Give caller, failure tests and a portable
path before choosing a faster implementation on a particular device.

**Growing byte outputs.** The [printer example](Experiments/TypesBcl/Binary/README.md#print-the-fields-you-need)
uses ordinary `ConcatBytes`, `ReplaceByte` and four Give library functions.
Source and pin produced the same entry package. The [generated cases](Experiments/ArrayChecks/components.py)
cover 264 additional pages per binding, including a valid field after
8,192 ignored records. Managed and [JS](Experiments/PipelineJS/byte-pages.cjs)
readers preserve earlier versions with immutable pages. The managed
evaluator also recognizes a retained contiguous slice used only by local
text conversions. At 8,192 iterations a local scalar allocation probe
reported 35,112 → 3,066 KiB for one-byte appends, 68,936 → 7,100 KiB for
replacements and 101,488 → 4,141 KiB for three-byte appends. These figures
include evaluator allocations. No elapsed time or GPU placement follows
from them.

The [timer example](Experiments/TypesBcl/Binary/README.md#schedule-a-pulse-across-counter-rollover)
crosses rollover using Give functions for unsigned words. The
[numeric backends](Experiments/Library/NumericWords.cs) recognize the exact
arithmetic at 8, 16, 32 and 64 bits. The example went from 445 to 78
instructions in the lowering report. These are intermediate instructions.
The checked reader and an M4 Pro Metal comparison agreed with a separate
integer calculation on 241,286 inputs, including all pairs of bytes and
6,293 timers. [Mutation and ordering checks](Experiments/PipelineChecks/NumericWordChecks.cs)
keep changed formulas and competing errors observable. This check says
nothing about elapsed time or automatic placement.

The [stock counter](examples/collections/inventory/movements/README.md)
grows a bucket index as a batch arrives. Private template functions keep
the bucket and resize logic in Give. The library that declares `BinId` can
also take `Movement[]` and return `Balance[]`. Two sets of seven saved
cases run directly and through a second Give caller. The [index checks](Experiments/DictionaryExamples/README.md#growing-index)
compare old and new snapshots, make seven keys collide, and count 32,768
distinct typed bins in both managed modes under a 512 MiB heap limit.
The language server checks public completions, inferred types and source
and pinned definitions on the same example. No placement or native
execution claim follows from these checks.

The same library [counts names](examples/collections/words/README.md)
with a private scalar function for text keys. A second Give module
consumes the typed results. The [text checks](Experiments/DictionaryExamples/TextIndexChecks.cs)
preserve 64 deliberately colliding names across resizes and process
4,096 distinct names in both managed modes under the same heap limit.
Worst-case lookup still visits every row in a chain. The results cover
correctness and ownership. Placement and speed on this workload remain open.

[Record an unsigned ID](examples/collections/ids/README.md) without
narrowing the key, then [group parcels by dock](examples/collections/receiving/README.md).
An index can hold a different number of tags in each row. Updating an
existing position keeps the old snapshot. A second library handles the
typed shipments. A third matches `NoRepeat` and `Repeat`, including a
repeat with tag zero. Recovery, immutable sharing and demand for child
validators are covered by the [array checks](Experiments/ArrayChecks/PrivateCollections.cs).

**Use nested collections in reusable code.** The [print queue](examples/collections/buckets/README.md)
builds three queues with `Give.Buckets`. A ticket may carry its own notes.
The [two-pin test](Experiments/ArrayChecks/TypedBuckets.cs) checks a
source library, a pinned template, the finished sorter and a typed .NET
caller. Unused imports keep the ordinary consumer profile. The runtime
still enforces finite nesting and column limits.

**Control memory without making the program eager.** The separate
comparison found that adding a redundant `break` could make a large
dictionary loop fit in memory. The [ordinary loop](examples/collections/words/Occurrences.gv)
now completes two million iterations under a 512 MiB managed heap limit,
returning 7,813 in both managed modes and with the in-memory column
compiler. A [bounded history of visits](Experiments/LinearColumnChecks/README.md)
can replay a pure calculation to serve a later field. Keep the direct
path for providers, traces and metering. Track maximum retained data
and repeated work independently.

**Check the remaining workload gaps.** The side experiment reported 36
direct Give checksums out of 41. A checksum alone does not establish
native code coverage or a speed comparison. The original nested bucket
source now runs on the checked and compiled column paths. The numeric
lowering also accepts the unguarded nested reductions when it can prove
the carried value will be needed. Extend the [reference cases](Experiments/PipelineChecks/NumericStateChecks.cs)
before relaxing those proofs. A [choice of loop fields](Experiments/PipelineChecks/NumericProjectionChecks.cs)
can now share one producer. In six equivalent nested-loop programs the
Metal output has four loop sites instead of seven or ten. One shader
that exceeded 90 seconds in pipeline creation dropped from 181,406 to
53,624 bytes and completed successfully. All 570 small cases matched CIL,
Metal and an independent calculation. The two unguarded full-size programs
returned 3,184,925,146,738,312,960 under JIT and Native AOT. These checks
measure coverage and emitted size. Execution speed remains a separate
question. Next check bulk formatting, bounded field
decoding, and workloads that demand several unrelated projections of the
same growing collection.

### Optional GPU execution

**Try a typed batch.** [Close the day’s sales](examples/collections/orders/README.md) with a pure Give function. Sales and credits can share a grouped CPU or Metal execution if all intermediate values and partial sums fit. If two sales need a refund between them to avoid overflow, keep source order. The same binding adapts to the next batch. [Shared checks](Experiments/MetalHost/Grouped.md) cover immutable input snapshots, independent field updates, expression reuse, vector instructions, bounded CPU ranges and private device results. These checks establish correctness. The typed command makes no speed prediction.

**What changed on 29 December.** The [grouped byte command](Experiments/MetalHost/Grouped.md#choosing-a-device-for-grouped-bytes) now measures repeated inputs and can reuse one Metal session. The test ran 512 files on an M4 Pro. With ordinary orders, automatic placement kept all 512 on the CPU. With twelve monthly adjustments per row it used the GPU for 452. Full command time including I/O changed from 664 to 518 ms for random keys and 655 to 492 ms for clustered keys against the CPU-only host. These are local observations on the byte workload. The lighter Rust grouping still won its comparison. No measured threshold applies to other devices or to the typed command.

The compiler and both backends use the [same grouped loop evidence](Experiments/Computation/GroupedRows.cs). The typed path binds original record fields and can check ranges against one immutable batch. Repeated keys can share an atomic update within a Metal SIMD group. Keep device placement and timing out of program identity. Try [repeated typed inputs](examples/collections/orders/README.md#process-several-files-with-one-program) with `--batches`. The [decision checks](Experiments/ScalarActivationChecks/RowPlacementChecks.cs) use a controlled clock, including changes in key distribution, cancellation, loss and disagreement. The [file checks](Experiments/MetalHost/row_batches.py) compare complete tables against independent arithmetic. A key sample can inform placement. Only the complete [destination check](Experiments/Computation/GroupedRows.Keys.cs) can establish a tighter bound on a busy store.

**Other checkout experiments.** [Compare CIL and Metal](Experiments/MetalHost/README.md) on independent rows. In the [visit-limit example](Experiments/MetalHost/README.md#fallback-and-publication), only the row attempting visit 65,537 switches to the CPU. The separate [byte graph](Experiments/MetalHost/Loops.md) can place independent loops, share intermediate values and remember placement comparisons. The offline kit has no GPU requirement.

**Packaging recommendation.** Keep one verified plan and a working CPU path on each target. That can be CIL with a .NET host or a platform-specific Native AOT executable. Select an optional device implementation by API and supported capabilities. A Mac app should still start with no shader, device cache or GPU. Bind any cached code to the plan, layout, compiler, device capabilities and compatible runtime.

Apply [demand and reuse](LANGUAGE_DESIGN.md#demand-specialization-and-parallel-execution) before choosing a device. Offload only independent, repeatable work on immutable inputs. Keep the original row order and per-row status, checked arithmetic, skipped branches and failure precedence. Before scheduling this work automatically, preserve the application's cancellation and resource limits on both paths. The independent numeric row command has its own device ceiling. The typed component API accepts a cancellation token and routes explicit visit and call budgets through the original evaluator.

For automatic selection, discard uncommitted output on a device failure and permit one CPU run on the same snapshot before publishing anything. Never retry a Give fault, cancellation, exhausted application budget, effect, already visible output or known disagreement. Forced GPU and comparison modes must report their own failures. Check a missing device, partial completion, divergent rows, an exact visit boundary and cancellation just before publication. Validate the whole result before sending the first row. If delivery fails after a visible prefix, report the output error and never resend the prefix.

### Delivery and compatibility

- **Which editor?** The 29 December [offline workbench](Experiments/OfflineKit/Workbench/README.md) uses a private VSIX with SHA-256 prefix `37c319c1` for typed component tests, inventory and live HTTP lessons. The earlier 28 December kit used `06707dfe`. The earlier [Workbench Replay](Experiments/Editor/LocalHttp.md#build-the-folder-kit) used `ef225f3e`. The [installed extension](GIVE_SCORECARD.md) is unchanged. A version label alone cannot distinguish these builds.
- **Async libraries.** [Bookshop](Experiments/LibraryDesk/README.md) lets you debug a pending local read. [Batch](Experiments/LibraryDesk/Batch.gv) combines guarded reads with an ordered save on a separately supplied host. General suspension, resource lifetime and durable publication need broader evidence.
- **Deployment.** The [development inventory](Experiments/NumericHost/README.md#check-the-repository-projects) covers 293 projects and three legacy profiles. Across 48 numeric programs, checked .NET, CIL JIT and Node Wasm agreed on 9,762 rows per target. Another 88 scalar plans explain why numeric deployment is unavailable. Four of those have a separate C# record or buffer interface. The [offline native checks](Experiments/OfflineKit/Native.md) cover targeted programs. The last full Native AOT comparison used the smaller .39 set.

**Before recommending a release**, the implementation lead should rebuild the [preview](Experiments/DeveloperPreview/Release.md#reproduce-in-a-clean-local-copy) from a single frozen revision. Check the [packaged editor](Experiments/Editor/LocalHttp.md#verify-the-workflow) after relocation, including a restricted folder, an edited library, a wrong saved prediction and a stopped HTTP request. Publish the exact compiler and extension identities with the tested targets. A reader can recognize a [set module](examples/collections/sets/README.md#run-the-saved-cases) and still lack the language support to compile it.
