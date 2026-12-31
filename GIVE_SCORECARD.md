# Give implementation scorecard

## 29 December · language and execution

Use the [roadmap](GIVE_ROADMAP.md) for product decisions and the
[verification notes](GIVE_PROGRESS.md) for the checks behind this table.
These are development results. The installed extension and the portable
workbench have different capabilities.

| User task | What works | What still needs care |
| --- | --- | --- |
| [Build a collection in a loop](examples/collections/growth/README.md) | Record stacks, lists and buffers can keep a previous version. `Trim` can release unused backing storage. | The amount charged against a logical data budget can grow faster than the physical storage. |
| [Give each item a list of its own](examples/collections/trivia/README.md) | Tokens with different trivia lengths cross separately checked modules. [Ticket queues](examples/collections/buckets/README.md) exercise the same feature in an unrelated application. | The supported layouts have finite, named owners. Recursive object graphs need another representation. |
| [Call Give with ordinary .NET values](Experiments/ArrayChecks/Components.md) | A typed binding accepts nested input and returns a detached result. Give controls the calculation. | Publishing a whole value can expose faults that a selected field would skip. |
| [Test a function in an empty VS Code folder](Experiments/Editor/Inventory.md#test-a-function-that-returns-whole-queues) | The private workbench checks a typed component with saved cases and reports the first difference, including a 64-bit ID. | Testing and interactive stepping are separate capabilities. |
| [Choose a compiler target](Experiments/OfflineKit/Native.md) | The same seven print-shop cases passed on CIL, Native AOT and WebAssembly. The compiler records the chosen target and image digest. | The Console subset is narrower than checked execution. The SDK supplies Native AOT tooling. Console Wasm needs stream and string imports. |
| [Scan a line of text](Experiments/OfflineKit/Start.md#place-the-cursor-at-an-editor-offset) | The checked examples measure scalars and UTF-16 and UTF-8 offsets. | A cursor must stop at a scalar boundary. A checked player is a separate deployment choice. |
| [Express a countdown recursively](Experiments/NumericHost/README.md#close-a-rental-account) | Pure calls in tail position can become a bounded loop. The rental example agreed on checked, CIL, Wasm, Metal and Native AOT. | Arbitrary recursion and recursive data structures remain open. |
| [Group typed orders by store](examples/collections/orders/README.md) | Give can prove which pure updates may be regrouped, use vectorized CPU work or submit to Metal, and keep outputs private until success. | Ordered effects, exact observation and unproved sums retain the ordinary schedule. GPU support is experimental and separate from the kit. |
| [Check the registered projects](Experiments/NumericHost/README.md#check-the-repository-projects) | 293 project reports. Each of checked execution, CIL JIT and Wasm passed 9,762 numeric rows. | Other targets have separate checks. |

## 27 December · typed keys and target coverage

**Development checkout.** The [integration record](GIVE_PROGRESS.md) covers the full architecture run before multi-file replay, a separate writer regression and focused compiler, caller and editor checks after replay. The installed 0.14.40 extension predates these changes.

| User task | Verified result | Boundary |
| --- | --- | --- |
| [Index bins by their own type](examples/collections/inventory/bins/typed/frozen/README.md) | Desk and Counter each produced identical source and pinned packages for the ordinary and indexed variants. The original dictionary libraries still work. The indexed owner adds `ordinal(number)` to `equality(number)`. | Only the owner can opt in. The same single field must have a lossless integer code. A shelf or raw integer cannot replace a bin. |
| [Distinguish two zeroes](examples/collections/inventory/bins/typed/frozen/README.md#distinguish-two-zeroes) | Bin 1 returned zero locally. Bin 8 returned zero after one supplier read. A delivery changed bin 2 from 1270 to zero and removed that read. The two-bin order checks passed 312 executions per key representation. | The supplier contract stayed the same. The previous approval failed after the edit. |
| [Count distinct bins](examples/collections/sets/README.md) | Picking passed seven saved cases in checked and prepared modes from both source and pins. Adding bin 7 again returned 3. Adding bin 8 returned 4. | Uses the original equality-only owner. The set scans its items in order. |
| [Run one input from editable libraries](Experiments/Editor/LocalHttp.md#run-one-input) | The checkout command gave 3302 and 0 for Desk inputs 7 and 1, then 3 and 4 for Picking inputs 7 and 8. | Pure saved sources. The terminal checks do not establish editor behavior. |
| [Replay a completed input](Experiments/Editor/Inventory.md#follow-an-overflow-through-three-files) | Desk, Counter and Picking kept their package hashes. All 23 source inputs produced recordings, including Desk’s overflow at bin 12 and Counter’s successful position lookup at the same bin. | Replay requires unchanged saved sources and the same binding. The focused client checks used Workbench tools and a simulated editor. |
| [Check every project route](Experiments/NumericHost/README.md#check-the-repository-projects) | 237 v3 manifests and three legacy profiles. All 42 numeric programs agreed on 8,322 rows per target across checked .NET, CIL JIT and Node Wasm. Four typed C# exports matched their plans and assembly hashes. | The fast architecture gate checks manifest coverage only. The separate full run built the targets locally. It did not run Native AOT or measure speed. |
| [Use an imported receipt privately](Experiments/CollectionContracts/README.md) | An unused wrapper kept the scalar bytes. Reading the stored total preserved the owner's validation in source and pinned packages, checked and prepared. | A public wrapper and a standalone scalar link of the used wrapper both failed with `GV4004`. |
| [Check when a loop can start](Experiments/TranslationChecks/LoopAdmission/README.md) | The independent model caught three unsafe starts across 1,038 comparisons. | The quick run covers bounded inputs and two declaration orders. It makes no speed claim. |
| [Append to a borrowed byte prefix](Experiments/PipelineChecks/PayloadWriterChecks.Loops.cs) | The exact limit succeeded with enough space. The next append failed before a later division by zero. All four tested destination sizes preserved every byte on failure. | The added regression ran separately against the generated CIL writer and checked evaluator. |

## 22 December · ordinary library composition

| User task | Verified result | Boundary |
| --- | --- | --- |
| [Store inches on a page](examples/collections/inventory/README.md) | `Stock.main` combines the original two libraries from source or pins, with identical bytes. All 11 saved cases passed. An edit from overflow to `3048` caught the obsolete expectation. Each stale pin failed separately. | Experimental retained v19, private storage, pure scalar exports and a source application entry. No change to the isolated desktop kit. |
| [Reuse the lookup](examples/collections/inventory/reuse/README.md) | Two source libraries and two dependent pins form one private inventory. Six saved cases, four stale digests, four incompatible revisions and an explicit update passed. The original set still overflows. | Experimental v37 for affected libraries, pure retained execution, scalar exports. A separate pricing library may share a dependency under one verification budget. |
| [Append a ninth cut](examples/collections/inventory/grow/README.md) | 14 cases for the stock application and six for the consumer. A change from 13 to 14 inches moved `3302` to `3556`. Eight earlier modules retained their bytes. | Experimental v38 for the private imported element storage and its dependents. The retained v17 program runs with the earlier runtime. |
| [Look up a bin](examples/collections/inventory/bins/README.md) | 11 cases on the original and corrected desks. A present zero skips a faulty spare. Invalid identifiers fail even on an empty rack. | The helper requires `BinId` and compares integer keys. Record equality stays open. |
| [Index a rack](examples/collections/inventory/bins/README.md#index-a-seven-bin-rack) | The same desk passed all 11 cases before and after indexing. 18,270 comparisons across three layouts covered every legal bin. | The index changed visit counts. The added stock changed bin 6 from 508 to 2147483640. |
| [Look up a missing bin](examples/collections/inventory/bins/supply/README.md) | Bin 2 changed from 1270 with one read to 0 with no read. The old approval failed, then case 2 failed. All ten revised cases passed. | The editable desk owns the read. All four libraries stay pure. The local host checks approval even for a hit. |
| [Watch the lookup](examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code) | Six supplier requests in a private VS Code profile. Bin 2 gave zero immediately. Bin 8 waited and returned zero. Edit withdrawal, cancellation, drain and reapproval passed. | The pinned definition opened in the library. The one-bin example selects the direct call in the saved desk. |
| [Find the pending call](Experiments/Editor/DEBUGGING.md#find-a-pending-table-lookup) | Four holds per desktop run moved the caret to `Desk.gv` 9:42. Frames ended at column 58. Old history, edits, cancellation and completion lost the location. | The pinned Bookshop read stays unmapped. |
| [Switch pending lookups](examples/collections/inventory/bins/supply/order/README.md#switch-between-the-two-pending-calls) | Six order sessions. VS Code switched between `Order.gv` 12:17 and 13:18, including reversed demand and identical call text. Both providers showed `Supplier` at 8:40. | Verified direct calls or one local helper per distinct outer expression in the initial batch. All reads stay on hold until resolution or cancellation. |
| [Quote two bins](examples/collections/inventory/bins/supply/order/README.md) | Both reads waited together. Separate serial assignments waited in order. In 312 order executions, two different offers gave 2032 while reusing one gave 2540. Swapping operands changed the primary failure. | Independent .NET callbacks controlled the two settlements. The table answers pending reads together. |
| [Check target coverage](Experiments/NumericHost/README.md) | 196 manifests including the two-bin order. All 195 earlier records matched. The 41 numeric programs agreed across checked .NET, JIT and Node Wasm on 8,076 rows per target. | The supplier is a retained application. No native AOT or timing results here. |

## 22 December · local HTTP debugging

| User task | Verified result | Boundary |
| --- | --- | --- |
| [Create an external length service](examples/learn/Units.md) | Private Mac VS Code in an empty local folder created both projects, selected a library breakpoint, inspected `12`, `254` and `3048` on the original pending POST and returned HTTP 200 on Continue. | One saved, pure integer caller and one editable library. Separate private profile, with no extension installation. |
| [Test a bound pair](Experiments/Editor/LocalHttp.md#test-the-saved-pair) | Give Units Lab `efed1df2` passed six saved cases and caught the wrong failure at case 5, then a changed conversion at case 1. The CLI agreed. | Explicit in the private kit. One saved pure pair, 1–256 cases, checked and prepared. |
| [Recover, edit and restart](Experiments/Editor/LocalHttp.md) | Overflow returned 422 and the next request succeeded. Editing while paused retired the listener. A fresh bind with factor 250 returned 3000. Window closure also canceled a held request. | Checked evaluator, one calculation at a time. Background breakpoint API and workbench actions verified. CIL service tested independently. |

[Serial projection checks](Experiments/SpecializationChecks/README.md#check-projection-across-a-library-call) passed under specialization for all eight entries individually, in two pairs and as a group. Only the count-only call with a field-level precondition dropped the price. Both producer and consumer use the same slimmer internal type. This checks those programs and their selected inputs.

## 21 December · working tree after the restart

| User task | Current evidence | Remaining boundary |
| --- | --- | --- |
| [Follow a constant into a pure library](Experiments/Editor/DEBUGGING.md#inspect-a-constant-from-an-imported-library) | The isolated extension `2fc824cb` passed both trust modes and the runner timeout. It selected the correct caller in two editor groups and replayed compiler results with a source library or a pin. | Installed 0.14.40 supports this on the command line. The editor changes are in development. |
| [Check temperature conversions](examples/learn/Temperature/README.md) | Both exact graphs have independent range checks. Six variants matched 2,617 inputs each on checked .NET, JIT and Wasm. | Specific graphs and finite backend comparisons. |
| [Run a print shop in two terminals](examples/learn/LabelStudio/README.md#try-it-in-vs-code) | Six deployments matched 124 checked responses. A seventh without the helper project reproduced the contract failure, large count and recovery. Editing the price left the running process at 160 cents. Republishing gave 180. | One pure library, an integer caller, local requests only. No live debugger attachment. |
| [Start a local service from VS Code](examples/learn/LabelStudio/README.md#run-the-vs-code-task) | Real Run Task in an isolated checkout and Give 101. Price 160, stale warning, explicit restart to 180, typed replies, second client, temperature conversion, cancellation, owner loss, idle close and window shutdown all exercised. | Saved files only. The process task is independent of the extension. It cannot debug a live request. |
| [Replay an editable price](examples/learn/LabelStudio/README.md#replay-the-price-calculation) | The checkout CLI and isolated development extension `0cf9e0f7` replayed the saved pair. Seven deployments matched 21 independent runtime recordings. Twenty native breakpoint changes passed in a background window. | Focused F9 on the price example remains open. A recording cannot attach to the service. |
| [Replay a bound Console run](examples/learn/ConsoleLibrary/README.md#find-which-addition-failed) | A private development extension replayed original Run Give executions with editable and pinned Steps. Both failure locations, ordinary exit 7 and terminal input passed. | POSIX checkout with one pure library and complete history. No payload replay or upgrade of the installed extension. |
| [Compare the numeric targets](Experiments/NumericHost/README.md) | 184 project manifests. All 180 prior results matched. On 41 numeric programs, checked .NET, CIL JIT and Node Wasm agreed on 8,076 rows per target. | No new Native AOT or performance run. |
| [Keep a projection lazy](examples/learn/LabelStudio/README.md#why-does-one-word-change-the-answer) | 720 comparisons with ordinary, serial and recovering callers agreed before and after specialization. The independent checker matched the demand graphs for the smaller count-only program. | The graph proof covers that specific transformation. |

See the [working record](GIVE_PROGRESS.md#21-december-2026--development-checkpoint) and [resource rules](PERSISTENT_MODE.md#development-environment-stability) before dispatch.

## 21 December · development resumed

The signed 0.14.40 checkout supports compiler recording of one imported pure library on the CLI. The first [editor acceptance check](GIVE_ROADMAP.md#next-acceptance-journey) follows a constant into that library and back without starting the program. Require a saved source or a verified pin, precise locations after failure and repair, and rejection of stale selections. A second check compares typed temperature conversions at build time and at run time. [Evidence and ownership](GIVE_PROGRESS.md) separate each verified result from work in progress.

## 0.14.40 · offline checkpoint

[Run the first two examples](GIVE_ROADMAP.md#language-basics). The [verification notes](GIVE_PROGRESS.md) describe what each check covers.

| User task | Verified scope | Remaining boundary |
| --- | --- | --- |
| Run a Console program with libraries | Explicit pure sources or pinned modules, saved cases, trusted VS Code Run, prompts, exit status and output before failure | No effectful library or recorded replay of this bound Console session |
| Inspect a constant from another file | CLI build recording for one direct, single-source pure library with a scalar or Console caller | VS Code compiler replay is still single-source |
| Debug executable code | Standalone replay, linked scalar replay and the existing local request workflows | A compiler observation alone cannot demonstrate a runtime call or a committed write |

Read the [product roadmap](GIVE_ROADMAP.md) for priorities across the language, libraries, hosts, model and developer tools. This scorecard tracks the evidence behind those priorities.

## Continuous work after 0.14.36

**Console library workflow, 19 December at 21:15 UTC.** CLI and the disposable editor pilot use explicit pure libraries with the caller's Console main. The saved lesson runs from a clean extraction and shows 5 then 15, an edited source result of 17, retained output on overflow and both expected stale refusals. The installed pilot matched 14 CLI plans. Finish the new VSIX replay and verify imported build-time calculations with identical spans in distinct documents. Runtime replay across Console imports remains open. The .39 review uses the earlier standalone workflow.

**December 19, development only.** The linked replay check on `0dcb0ad9` passed in an isolated VS Code profile. One pure caller, one verified pin, two visits to the same library expression, distinct caller positions and a checked failure were exercised. The clean inventory has 176 manifests, with 38 numeric programs and 7,560 rows per checked, JIT and Wasm target. Native figures from the delivered .39 review apply to that earlier inventory.

Console with explicit pure dependencies passed the CLI checks. The new Unix runner also passed mixed terminal and redirected streams. The delivered .39 review can misplace output and consume later input if commands share a redirected stream. The current editor task requires **Bind Library Consumer** and **Run Give** on the saved main, with the same plan as the CLI, fresh pins at launch and the original prefix on failure. Imported Console replay remains unavailable.

**0.14.39 local review delivered at 20:30 UTC on 19 December.** Stage39s ships the Bookshop walkthrough, real offline labels, .NET asynchronous host work, saved package cases and isolated editor checks. Replayed 6,872 rows per checked reader, CIL JIT, Native AOT and Wasm over 34 numeric programs. Reviewed 169 manifests and three legacy profiles. Translation checks covered 192 comparisons including 60 unresolved. Independent relocation reproduced all file contents and modes. No new timing results, signing or public release. See `tmp/Give-0.14.39-review/evidence/results.md`.

The active development line extends the language lessons, package highlighting, direct read helpers before an ordered write and pure linked replay. The review retains the earlier limitations. Next verify explicit source and pinned pure imports for a Console main through the CLI and editor, preserving prompts, prefix output on failure, and stale pin refusal.

**December 19 · two different delivery levels.** The separate .39v editor verified automatic package highlighting refresh on an untouched consumer, including withdrawal when its sibling or pin changed. The newer linked scalar command has produced matching link digests and overflow histories. Desktop replay of those histories remains open. The .39s review includes standalone arithmetic replay and navigation into a pinned library as separate operations. It contains neither bound semantic refresh nor linked scalar replay.

**December 19 · two reusable library lessons.** The development line checks packaging, saved cases, edits and pin failures for two pure libraries with four callers. In an isolated desktop the caller received the right definitions and five semantic marks. Its highlights disappeared and returned as a library error was introduced and repaired. The same check passed with a changed external module and a fresh binding. The profile remained disposable. The review source .39s predates this editor change. Next, carry linked scalar evidence into replay with exact caller and module identity. Standalone traces describe only their own source.

**December 19 · developer workflow.** A fresh two-caller packing guide caught mismatched pins and wrong answers after an edit. Separate temperature inputs prevented both swapped calls. The two consumers passed 18,778 rows per checked and generated CIL path. In a disposable .39n editor rehearsal a bad constructor withdrew sibling navigation. All three bound files lacked semantic classification. Check the final .39s desktop separately. The development-only .39t compiler passed 69 tests for original source call paths. Runtime identities and visit binding are still required before using those paths in the debugger. See [evidence and limits](GIVE_PROGRESS.md#continuous-implementation-after-01436).

**19 December 2026, 19:07 UTC · Verification scope.** Focused tests now follow read-only helpers into traversals and value updates. A discarded update skips both the traversal and its reads. A selected update may visit two rows with a dormant read on both, while an active callback reads only up to the first failure. Linking still requires the declared provider. Closed arrays preserve the original type and constructor spans. Nested array suffixes and arguments to the empty constructor still fail. The signed base, staged index, published compiler surfaces and installed profile are unchanged.

**19 December 2026, 18:58 UTC · Cancellation on a shared runner.** In the separate follow-up tree, 16 finite schedules tested two clients sharing the same async runner and receiver. A queued cancellation skipped the save, a provider in cleanup held the receiver and the surviving caller got the right receipt. A third call after a queued cancellation succeeded without stale state. All three runs passed alongside the 18 existing models, 2,370 async and 5,322 cancellation schedules and 624 contending pairs. Durable write outcome remains a host obligation. A separate debugger control showed that two roots can share the same provider, slot and occurrence. Navigation stays unavailable for those events.

**19 December 2026, 18:38 UTC · Two separate builds.** The private .39o review contains 169 current projects. In follow-up work only, `Bookshop.Batch` reads two shelves through a pinned library and submits one ordered receipt. Both required reads can wait together. A missing grant, rejected stock count or failed read prevents an order. The direct, loop, checked, prepared, held and source-free controls distinguish caller cancellation from a receiver that completed a write. The approval for a local table still cannot authorize that write. The language, expression, ordered-helper and Bookshop suites passed on the development tree. Broad release and desktop checks remain on the frozen candidate.

**19 December 2026, 18:26 UTC · Lookup fallback.** A retained reader can now store private scalar arrays and import a pure frozen dictionary in its own namespace. The private .39n candidate answers free and paid museum tickets locally and reads a partner table for a missing price. The shorter inferred fallback and explicit call both produce `d45a0576…` and the same effect report. Six saved cases passed across eight variants in both modes. Compiling a call never grants its provider. The hook must have owned scalar ports, generic record declarations stay in the pure dependency and the selected entry still needs its binding. No target, performance or installed-profile change.

**19 December 2026, 18:06 UTC · User-owned read-only library.** The private .39 candidate supports pinned reads, one opt-in integer lookup table, imported CLI cases and one shared local request debugger. All 15 launches passed in a disposable packaged session, including seven Bookshop sessions. Independently, 35 CLI/host pairs agreed, including 16 truncated histories. At a full 4,096 events the history remained replayable. The next larger example retained the terminal host result and refused replay. Still open are same-namespace private storage with reads, exact call-chain locations, wider application hosts and general scheduler verification. Keep compiler inlining defaults unchanged after the eight-caller growth failures. [Evidence](GIVE_PROGRESS.md#continuous-implementation-after-01436).

**19 December 2026, 17:29 UTC · Private .39 working candidate.** A single local debugger now covers both Fulfillment and Shipping Quote with scoped host grants. Checked source, pinned dependencies, .NET execution and the isolated editor agree on the examples. The shipping comparison adds 5,568 nested scheduling observations and 240 projection cases. The bundled examples cannot supply a custom provider. Bookshop’s ordinary source works with a read, but packing its Shelf library still gives `MS5299`. The next acceptance check is a versioned read declaration that grants no access by itself, through a real caller and a separate local binding. Architecture approved a separate, private managed inspection of inlining for Route. No timing result or target promotion follows.

**19 December 2026, 17:02 UTC · Private stage39k.** The extracted application, async visit checks, bounded model comparison and controlled HTTP caller passed. A fresh VSIX ran the fixed Fulfillment scenario in a disposable profile and refused execution in Restricted Mode. The [progress record](GIVE_PROGRESS.md#continuous-implementation-after-01436) identifies the tested bytes. The next test is whether the same editor path can handle an unrelated read-only quote and distinct 64-bit request IDs. No new performance rating, installed upgrade or durable delivery guarantee follows from these checks.

**19 December, 16:35 UTC · Private application gate.** The fulfillment case has checked and prepared asynchronous execution, 912 application checks, a bounded scheduler comparison across 18 directly authored models and 624 contending request pairs. The local receiver journal keeps an unacknowledged outcome unknown until it can match a receipt. The journal lasts only for one process. The editor has verified references and model-to-source checks, plus held requests through a simulated debugger. A real desktop walkthrough, larger schedule space and a packaged candidate remain open. See [the evidence](GIVE_PROGRESS.md#continuous-implementation-after-01436).

**Fulfillment candidate, 19 December 2026.** Open record arrays and guarded traversal passed the clean stage39j replay. A separate working candidate ran the ordinary order library and app with held providers in both retained interpreters. The pure quote passed 492 rows per target on checked, CIL JIT, Node Wasm and local ARM64 Native AOT. This covers only the three-integer quote. Pending work includes reconciliation after a lost receipt, a repeatable host, source-level observations and complete fresh verification. The [progress ledger](GIVE_PROGRESS.md#continuous-implementation-after-01436) records the variants and native dependency limits.

**19 December, 15:40 UTC.** Stage39i passed independent extraction and the [combined acceptance run](GIVE_PROGRESS.md#continuous-implementation-after-01436). The private source includes fixed generic key or value slots, arrays of constructed records, 31,890 caller cases per numeric engine and compiler support for equivalent guard forms. The next language check is a generic scan over the stored records. The lead owns the [asynchronous library and application journey](GIVE_ROADMAP.md), including pending providers, cancellation, cleanup and a publication whose acknowledgment can be lost.

**Slot 34.** Baseline and combined builds each reached 5/5 against C# Native AOT and 2/5 against C. The target is 4/5 per reference. Only Capacity and Calendar met the C threshold in every repeat. Instability of the identical Capacity executable blocked both candidate changes. The unmeasured Route alternative also remains separate. Use the sealed report in stage39i for the raw repeats and limitations.

**19 December, 14:53 UTC.** Stage39f passed an isolated replay. Generic record fields now work in plain, unary and ordered-pair containers, including transitive private-field checks and module linking. The first fixed-key Shipping preview accepts both text spellings. Extending the tests to private imports and inferred mixed arguments remains in progress. The smaller suspended continuation saves about 56 bytes per request. All four paired elapsed time intervals include parity. The last full native comparison still stands at one family against C and four against C# AOT. The standalone Calendar result cannot update those counts.

**19 December, 14:20 UTC.** The unsigned .37 local review passed. Stage39c additionally covers private scalar and record arrays across namespace peers and type inference from sibling calls. The nested-field preview reaches the split Labels, Audit and Desk stock history application. Verify generic containers, private members, pins and the complete suite before counting that capability. Slot 33 observed 56 fewer bytes per suspended Balance call in both engines and shapes. No latency claim. The last full five-family comparison still counts one family within the C threshold and four within the C# Native AOT threshold. The isolated Calendar result and Alpha instruction counts do not update that comparison.

**13:41 UTC · December 19.** G02 covers private helper calls from sibling files. Inventory preserved both executable forms and sealed private operations. Typed constants and guarded values still need evidence for the real FastId and pricing callers. Caller chains pass reverse replay and deep pagination. Slot 32 met both thresholds on Calendar alone. The last full comparison remains one of five families against optimized C and four against C# Native AOT. The requirement is four of five on each. Verify the Alpha candidate separately. Suspended Balance has a smaller continuation under review and no new timing result.

**13:13 UTC · G02 partial.** A clean 0.14.38 candidate now accepts inferred calls inside loops, computed operands and public projections. An invoice with ordinary string keys agrees with explicit Dictionary calls in 88 retained and scalar replies plus eight standalone cases. Private fields and imported records as generic arguments stay closed. Four packaged callers preserve their exact model bytes through binary and editable text round trips. Continue with file boundaries, open helpers and actual callers. Keep the native family gate separate from single-family experiments.

### 12:44 UTC · accepted changes and open checks

| Area | Evidence | Next check |
| --- | --- | --- |
| Generic calls | Shipping omits 11 arguments to two-parameter dictionary helpers. All 80 replies, four standalone rates and both explicit spellings agreed. The editor follows both inferred arguments after a pin edit. | Apply the same rules in loops. Distinguish an alias from a visible record named `string`. |
| Stored values | Depot and Transit produced the same models and scalar plans as their explicit callers. The 0.14.38 suite passed 2,477 ownership checks across conditional append and replacement. | Exercise indexed writes with inferred inputs and confirm ordering on late faults. |
| Recorded execution | A retained call has a distinct logical identity on each visit. Reverse navigation preserved Console output and the original recording format. | Verify more than one level of mapped callers and incomplete captures. |
| Native AOT | The complete historical comparison passed four of five against C# AOT and one of five against C. Slot 31 tested Calendar and Alpha only. Their times were 0.885× and 0.993× the previous implementation, 1.262× and 1.445× C. | Keep the four-of-five requirement at 1.25× C. Inspect the month comparison chain and measure it separately before a new portfolio run. |

### 12:22 UTC · next acceptance checks

| Area | Verified | Next check |
| --- | --- | --- |
| 0.14.37 integration | The v31 archive reader rejects old labels on guarded loops, private fields and fixed storage, including unused declarations. A failed receipt write leaves its identifier available for retry. | Complete the clean architecture, native, browser and disposable editor checks on the final source. |
| G02 · exact inference | The Depot and Transit callers omit six and nine type arguments. All 136 replies and both retained and scalar images match the explicit programs. Input types determine each choice. Zero-input factories still take an explicit argument. | Test two-parameter dictionary operations, ambiguous evidence, exact source ranges and closed editor signatures. Keep private fields private. |
| Compatibility | Inference selects module v31 or v32 with dependencies, and bundle v32. Local, imported and unused calls, relabeling and stale pins passed the first checks. | Repeat across freshly merged source, pinned dependencies and archived plans. |
| Runtime and debugger | Opt-in retained invocation IDs distinguish nested visits in the focused tests. Reused frames can have new logical callers. | Verify mapped runs, eventless aliases, partial logs and unchanged v1 bytes in the integrated runner. |
| Numeric deployment | The candidate Calendar AOT image matched 6,144 results. Its quotient block shrank from 35 to 22 ARM64 instructions. Alpha also changes. | Measure both families against the previous lowering and the original references under exclusive control. Four of five families must pass the C comparison. |

The older work tables below describe the starting points and results of earlier rounds. Use this section and the [progress ledger](GIVE_PROGRESS.md#continuous-implementation-after-01436) to select current work.

### Integrated 0.14.37 checkpoint · 19 December 2026

The private .37 integration builds from the exact .36 review tree `5833ae9c`. Keep the staged .34 tree `efd2d4c7`, the signed base, the review and the installed profile separate. Signing and external publication remain deferred.

- **Language and callers**. G01–G06 now list the working portions of specialization, type checking and storage separately from what is still missing. G07 remains an experiment. The 129 questions record 66 partial, 26 to try, 10 open and 27 current decisions. These labels measure scope. They do not estimate how much of the language is finished. The next caller gap is the explicit type argument on an otherwise unambiguous `Id(3)`.
- **Collections**. The compiler accepts guarded single-accumulator updates, unary owner-private fields, fixed integer and Boolean state and integer key arrays. Dispatch and Picking passed 488 replies, KeyedRows 308, Readings 256, and LabelBatch 82. A lookup with an explicit presence flag distinguishes a miss from zero and blank data. The private-field caller also rejected nine invalid accesses or constructions. The integrated runner passed 1,587 column checks, including conditional appends with typed storage.
- **Native**. The C comparison requires four passing families out of five. Only shipping capacity qualified in the last full comparison. Slot 29 reduced the Calendar mixed median relative to C from 2.017× to 1.480× on real Native AOT. Every new mixed ratio still exceeds 1.25×. The candidate used 172 nonpadding instructions in the sampled native method, down from 275. This comparison used the recorded previous image as the baseline. Retain the original campaign and test the separate comparison-branch emitter against the updated baseline before promotion.
- **Suspended Balance**. All 288 launches in 12 paired blocks completed. With Asset pending and Offset cached, Give saved 56 managed bytes/request on both runtimes. With both pending it saved 112. Median paired elapsed ratios to the prior Give runtime were 0.9682 and 0.9736 on JIT, 0.9691 and 0.9674 on Native AOT, below the 5% decision threshold for elapsed improvements. Relative to policy-matched C#, the candidate took 1.425× and 1.525× on JIT and 2.125× and 2.016× on AOT. All per-request timing diagnostics were resolution-limited. Keep only batch-level comparisons.
- **Tooling and workflow**. The stdio editor suite passed after adding private storage completion and invalidation. A saved scalar run can opt into activation identities through the local launcher. The legacy client still replays its original trace. The store now refuses to install across a missing receipt. Keep the concurrent retry and loss-of-acknowledgement checks.

The 0.14.37 checkpoint has passed focused checks and fresh tree reconstruction. Full clean validation and the versioned bundle gate are pending. See the [restart record](GIVE_PROGRESS.md#continuous-implementation-after-01436).

The live queue resumed on 19 December 2026 from tree `5833ae9c`. The release and measurement history below is preserved. The [progress ledger](GIVE_PROGRESS.md#continuous-implementation-after-01436) records the restart procedure. Treat a verified release as a checkpoint.

| Area and owner | First acceptance check |
| --- | --- |
| Language · 16 binding, 17 substitution, 20 BCL, lead | A guarded update inside generic `foreach` must match its ordinary filter. Compare values, failures, demand, closed and open type errors, imports, old pins and replay. |
| Syntax · 14 lexer, 15 parser | Retain the next declaration after a damaged raw string or conditional. Preserve valid token tapes and syntax. |
| Collections and portable runtime · scalability | Prove exclusive use of a selected append and its unchanged alternative. Test hidden aliases, charges, invalid input and observation. |
| CLR · 03 and lead | Reduce suspended Balance costs only with both async restorations, exception identity, cancellation and complete drain. Compare both mixed orders and two actually pending calls separately. |
| Code generation · 08 and Wasm | Inspect Calendar’s actual Native AOT and C code. Validate any Wasm simplification independently of changes to the portable plan. |
| Measurement · 31 | Require identical inputs and work, alternating passes and an exclusive window. Preserve archived results separately. |
| Editor · 04 and 06 | Verify peer generic navigation and repeated loop visits in replay, including edits, faults and both directions of travel. |
| Library acceptance · 37 | Exercise competing requests, changed payloads and lost acknowledgments against an independent oracle. |
| Translation validation · lead | Keep checked equivalence, changed outcomes and inconclusive controls distinct. These checks did not run. |

**Native gate.** The [matched comparison](Benchmarks/MatchedDelta/README.md) needs at least four of five families to take at most 1.25× the optimized C time in both passes. One qualified. Calendar mixed took 2.050× and 2.012×. The separate [caller controls](Benchmarks/CivilControls/README.md) recorded 2.032×. All eleven archived Calendar inputs and executables matched their digests on restart. Instruction counts and JIT listings alone cannot explain the Native AOT gap.

**Balance workloads.** In the original suspended comparison both reads were admitted. Asset was pending and Offset returned a cached task. The separate .NET 10.0.16 JIT allocation diagnostic measured 1,432 versus 1,032 bytes for that case and 1,792 versus 1,272 with both pending. Keep these workload names and denominators separate. The diagnostic does not establish an elapsed time change.

**17 December 2026 · starting point [Give 0.14.33](GIVE_PROGRESS.md#give-101-workstreams), signed `b100aebbecf4087dd3efb3c330590678d808e6d5`.** The two priorities are writing ordinary programs without surprising restrictions and reducing the overhead of a service call. The [North Star](NORTH_STAR.md) defines the targets. The [restart brief](PERSISTENT_MODE.md) records who coordinates the work.

**Integrated** means present in a verified revision. **Tested** means a candidate passed the listed checks in isolation. **In progress** identifies implementation or verification underway. **Proposed** identifies work without a passing candidate. A new measurement needs a reproducible record before it replaces an earlier result.

## December 19 restart

The 0.14.34 review checked all 3,382 files in tree `efd2d4c7bc074b4700d2cf93c9f60330e0572745` against the 567-path overlay on signed `b100aeb`. Later integration work used a separate copy.

| Owner | Current work | Check before integration |
| --- | --- | --- |
| Lead | Reproduce the frozen build, run the release suite and review subsequent patches | Verify the combined archive, the installed build’s source identity in a disposable profile, prior pins and source version selection |
| 14 · Lexer | Diagnostic ranges for malformed escaped and multiline text | No split Unicode scalars and no changes to accepted tokens or old profiles |
| 15 · Parser | Trial of trailing commas in multiline Give lists | Equal plans, missing elements rejected, old pins protected |
| 17 · Composition | Substitution tests across helpers, arrays and record recovery | Source, sealed modules and standalone links agree with independent expected values |
| 16 · Binding | Ordinary array traversal in generic helpers | Check open and dormant bodies, hygienic substitutions, imports, guard and visit counts |
| 03 · Model and runtime | Reuse private prepared fold storage after settlement | Compare to the independent checked evaluator at zero and maximum counts, including faults, budgets and recordings |
| 20 · Library | Unicode scalar substring search | Check offsets and overlap against an independent oracle through pinned Give.Text callers |
| 08 · CIL and Native AOT | Reduce known branch work in numeric column edits | Decode emitted code and preserve guard, fault and dynamic behavior on both deployments |
| Wasm | Combine adjacent stores and loads of a local | Confirm emitted instructions, execution, ABI and old artifacts against real Postage and loop cases |
| Scalability | Prove a private helper transfers single-use column storage | Verify logical charges, eligibility, snapshots, fallbacks and recording behavior |
| Formal | Compare retained fold applications in changed demand graphs | Reload both plans and reject changed step closures even when a sampled output agrees |
| 04 · Language server | Members on generic results and incomplete selectors | Check live edits, imports and source identities over stdio |
| 06 · Debugger | Explain guarded, pending and failed work in replay | Inspect real recordings in both directions without repeating a write |
| 37 · Real callers | Stale write, retry and duplicate publication | Check explicit identity, cancellation and an independent service consumer |
| 31 · Performance | Integrated service comparison and separate offered-load driver | Require pinned executables and reports before reserving the machine. Only 31 measures |

### First follow-up integration

All fourteen owners supplied results. The follow-up copy passes the combined expression suite, 776 generic traversal checks, 401 ownership checks, 130 translation verdicts with 3,519 comparisons and the simulated retry race on both schedulers. Independent replay across the prepared fold and helper changes produced five identical 2,689-line transcripts. The compiler, runtime and model still keep the original limits. One three-search scalar program exceeds 256 expanded activities. The same operations work in retained calls.

The first Wasm pass changed a pinned 64-bit program. Restricting local.tee to ordinary int-to-int entry points restored the artifact. Original and Indexed each passed 4,228 cases on checked, JIT and Wasm. The separate 27 instruction checks and 140 column-edit cases passed. The CLR owner matched 202 mixed edits through Native AOT as well as JIT. These are correctness and code size checks. Throughput needs independent measurement.

The release lab verified the .34 runtime and the two separate [service comparisons](#combined-service-comparison). Subsequent compiler and execution changes have no measured speed claim.

### Second follow-up integration

The second pass put the new list grammar and traversal rules under source-version checks. Flat and scoped libraries use `give.module.v23` for their own new syntax. With pinned dependencies they use v24. A caller without that syntax keeps v22 even when a dependency needs v23. A single-source bundle uses v28. Both linkers now check a legacy client before relocation discards its commas. Three bundles, archived labels, cold and reloaded consumers passed. The version checks cover dormant helpers too.

One immutable alias of a generic array parameter is now accepted by the open checker. The combined copy passed 1,145 generic checks, 452 ownership checks and 33 compiled async checks. The checked and prepared evaluators still charge every logical update when a verified private wrapper transfers its column. Both numeric targets now use the same fixed-edit test elimination. The first combined pass exercised 127 edit cases, 27 Wasm ABI cases, 140 cross-target branch cases and the 202-row Series application.

The initial editor pass covered generic selectors, contracts, recovery, folds and explanations during forward and reverse replay. The text library passed 4,164 Unicode search replies.

### Record transforms and next checks

**Tested together on the follow-up branch.** The [three-search caller](Experiments/TypesBcl/ScalarText/checks/Expansion.gv) used to fail with MS5111. It and its nested variant now return one record through a retained transform. Twelve executions succeeded and four rejected invalid offsets with Contract. The [Decimal checks](Experiments/DecimalChecks/Receipts/ReceiptChecks.cs) cover 27 prices per evaluator and seven late overflows that must publish nothing. Neither the scalar fee plan nor the original retained fee plan changed bytes.

The lead owns the capacity fallback, compiler adapter and source profiles. 03 checked the v2 model, 06 checked process transport and source events, 17 compared 38 source cases, Formal checked intermediate size limits and 20 and 37 supplied the applications. The new reader validates arriving children before their parents even for ignored inputs. In a flat record with no validators, 254 input leaves fit the adapter with two more activities. Wider examples can still exceed the 256-slot body limit. Scalar plans that fit keep their existing representation. Bundle v29 protects the new process shape. Validation compares the plan rebuilt from source before reporting any case as passed.

| Owner | Earlier acceptance check |
| --- | --- |
| 16, 17, Formal and 37 | Link public generic collection templates from a pure standalone caller. Compare against both forms of package binding, with sealed, stale and colliding names and real library callers. |
| 14 and 15 | Preserve following declarations after a missing character quote or an unfinished multiline argument list. Keep previously accepted source byte-compatible. |
| 03, 04 and 06 | Reuse the verified immutable record layout, resolve aliases in generic loop hovers and replay the new boundary through the debug adapter. |
| 20 | Check Unicode scalar and UTF-16 positions independently and reject offsets that divide a surrogate pair. |
| 08, Wasm and Scalability | Extend fixed-width integer array updates with target parity and exclusive storage checks. Verify exact prior refusals before migrating them. |
| 31 and lead | Prepare the single-pending-read comparison below. Keep .NET-only changes separate until a controlled run and independent replay are complete. |

### Template linking and release checks

**Release checks passed on 0.14.34.** The clean copy completed the architecture suite, external library comparisons, standalone native builds and offline browser checks. A newly packaged extension passed Restricted Mode, the trusted profile and the full runner deadline. The exact tested tree is staged. One local signing attempt ended without a commit. [Recovery and artifact identities](PERSISTENT_MODE.md#december-19-checkpoints) are recorded separately.

On the follow-up copy, a pure main can use pinned unary and pair templates. The CLI used to parse a mixed consumer before loading the template headers. It now checks its direct import against the same parsed unit as the linker. The combined test with Series, Page and FastId passed 398 replies, including both import orders. A separate test still requires the root library to be imported directly. The .35 candidate fixes a failure on a split consumer and a misplaced host diagnostic found on .34. Earlier checks passed 846 column cases, 5,618 Unicode size and offset replies and the editor alias tests.

The combined run now covers 22 split-source and diagnostic checks, 182 unary and 46 pair substitutions, seven more integer widths, old pins and malformed models. The target matrix passed 742 checked, JIT and Wasm cases plus 710 cases per JavaScript mode. The 100-project architecture check passed all 45 negative controls. The [single-pending-provider run](#one-pending-provider) is complete.

### Pinned dependencies and execution checks

The standalone linker now checks the full dependency list and exposes only direct imports. A wrapper can use its own private record as a type argument. A record from another namespace cannot acquire local ownership through the same operation. With 16 and 17 the lead compared private and public name collisions, two-parameter templates and caller-owned layouts across the checked and prepared runners. The wrapper suite passed 150 checks, and 37's unchanged FastId consumer passed 1,584 replies before and after a library edit. [The smaller comparison](Experiments/TypesBcl/ArrayDomainProbes/templates.py) passed 478 replies. Missing and stale pins failed before execution.

The first combined pass highlighted a local `Box` declaration differently when it shared a namespace with a host hook. The diagnostic now points to the original declaration for a local template and to the actual hook for an imported template. The regression checks include split files, a supplementary character and CRLF line endings.

14 and 15 checked recovery after incomplete escapes, brackets and type arguments. 04 and 06 checked navigation through public pairs and the difference between a runnable package and a source recording. Formal's translation suite now has 145 verdicts and 3,830 checked comparisons, including signed 64-bit folds and deliberate edits. An unknown result still requires the checked operation.

20 checked 13,627 text size and position replies, including byte positions beyond a single bytes value. 08 and Wasm checked 318 Boolean and bit rows on each backend and 300 typed inputs in each JS mode. Scalability verified 1,020 ownership cases. The lead fixed host admission of malformed CLR bit and Unicode scalar values. 03's counted-step storage change is limited to a pure integer step with two arguments and no escaping state.

### Portable allocation and elapsed time

31 and the lead compared the same four retained entries on stage27 and phase29. On the Apple M4 Pro with .NET 10.0.16 and one advertised processor, prepared `Growth.Newest(512)` allocated 1,866,496 → 532,880 managed bytes per invocation. The strict record fold allocated 408,720 → 77,648. Both ownership controls stayed level. Binding `Growth.Newest` cost 400 additional bytes. The [allocation study](Benchmarks/PortableTransfer/Results.md) covers those trade-offs, 28 inputs, charging and 97 quota refusals.

**Elapsed results are inconclusive.** All 384 launches and 21,120 answers passed, including both build orders on each engine across 12 blocks. Fifteen of 16 comparisons failed the batch variation screen. For the one remaining comparison, prepared record fold at 512 visits, the paired median fell 6.70% but sorted positions 3 and 10 bracketed parity. No repeat was run. The [raw observations and report](Benchmarks/PortableElapsed/Results.md) include first invocations, warm-up, all steady batches and both controls. These are local CLR measurements.

### Follow-up assignments

The lead owns the fresh .35 archive, full release checks, source version selection and compatibility. Further work starts separately from phase30. Each change needs a focused failure or structural baseline, a clean replay and a combined check.

| Owners | Next check |
| --- | --- |
| 16, 17 and 37 | Traverse a record's array field in a generic helper. Compare source, published modules and standalone links on a real collection and failed or edited inputs. |
| 14 and 15 | Preserve later declarations after unfinished strings and damaged foreach headers without changing valid token or syntax trees. |
| 04 and 06 | Complete nested selectors against current sources and check record transform replay against actual runner evidence. |
| 20 | Check UTF-8 and UTF-16 slices, exact endpoint contracts and visits against an independent text implementation. |
| 03, scalability and formal | Verify strict fold frame ownership, character-column transfers, cancellation and checked versus prepared iteration behavior. |
| 08 and Wasm | Check direct reads of a known, unchanged row after a column edit, including first faults and the emitted load instructions. |
| 31 | Preserve the sealed measurements. Further clocks require a new approved protocol and an exclusive slot. |

### Generic helpers across source files

**Tested in the separate 0.14.36 working tree.** The [meter display and service](examples/collections/readings/README.md) use a private record in one source file and a private generic helper in another. They share the same pinned Series library. The display needs only the two sealed modules. Both file orders produced identical bytes. The two-entry service, packaged display and scalar display matched all 56 replies, including a zero reading and both integer limits. The commands in the guide also ran unchanged. Private record templates remain confined to their declaring file.

| Owner | Check and result |
| --- | --- |
| Lead, 16, 17 and 37 | 411 generic array projections, 548 computed returns, 201 cross-file calls and 1,145 earlier loop checks passed. A conditional can avoid the traversal. Repeated reads share it. The FastId wrapper passed 576 replies after closing its private helper over an imported template. [Formats and scope](Experiments/LanguageChecks/Modules.md#pin-an-imported-library) |
| 14 and 15 | A missing closing quote or damaged loop header could absorb the next declaration. The recovery tests keep that declaration and still reject malformed text. The parser comparison covered 2,544 inputs including 1,084 valid ones. |
| 04 and 06 | The editor shows the declared generic item and origin of a projected array alias, even after closing it over different element types. Source edits, nested receiver completion, prior pins and record-transform replay passed. The [navigation checks](Experiments/Editor/tests/peerHelpers.cjs) and [VS Code 1.150.0 desktop test](Experiments/Editor/tests/readingsHost.cjs) passed. A broken field withdrew navigation and Run, an unsaved edit changed 42 to 43, and both pin orders returned 0 for a new reading of zero. |
| 20 | [Encoded text slices](Experiments/TypesBcl/ScalarText/EncodedSlices.md) matched 5,889 replies. Start validation precedes the end traversal, including when the visit budget is small. |
| 08 and Wasm | A fixed read of an untouched row after a distinct constant replacement or append now uses the validated original value. One real Series case fell from 358 to 257 IL bytes and 281 to 161 Wasm bytes. All 390 checked, JIT and direct Wasm cases matched per engine. These are code sizes and outcomes. |
| 03, collections and lead | The direct record fold reuses a carrier only after settlement. Character columns qualify only after full validation and detachment. The combined runner passed 1,211 column checks and 12,288 scheduler comparisons. The lead added scalar boundary checks after finding reused boxed values in earlier revisions. |

### Scalar ownership and allocation

[Slot 27](Benchmarks/PortableOwnership/Results.md) compared the 0.14.35 runtime with three changes together on the same .NET 10.0.16 CLR. After 512 visits the prepared character workload went from 2,612,160 to 719,536 managed bytes per call and the direct record fold went from 67,096 to 38,480. Guarded fold allocations stayed level. All eight packages matched. Both process orders gave the same steady differences in all 18 comparisons. This study collected no timings.

The direct `char` and `bit` echo had exposed the original box to the caller. Fresh scalar snapshots raised allocation by 48 bytes on this case. Prepared went from 664 to 712 bytes and checked from 296 to 344, a **16.22% increase on checked**. The lead deferred continuation stack allocation for already settled roots while preserving mandatory effects, cancellation, quotas and both boundary copies. The new tests pass on both sides of this change. The first run remains available alongside the follow-up below.

[Slot 28](Benchmarks/PortableOwnership/Slot28/Results.md) repeated the original comparison with both snapshots and the deferred stack. All 18 steady-state workloads stayed within the 10% allocation limit in both orders. Twelve decreased and six were unchanged. Checked character and bit echoes fell from 296 to 256 bytes per call and prepared echoes from 664 to 272. Checked integer echo fell from 344 to 256. Both 512-visit prepared results above held. Setup is separate. Binding Marks allocated 256 more bytes, and one first prepared call allocated 21,816 more. This comparison measures managed allocations for the combined revision on arm64 JIT. It cannot attribute the changes to one optimization, or establish an elapsed-time change.

## Work and next checks

| Priority and owner | Starting point | Status and next observable check |
| --- | --- | --- |
| 1 · Language completeness · lead, 17 and 04 | [Numbers](Experiments/Editor/examples/Numbers.gv) accepts initialized typed locals. Before this work, [T02](Experiments/LanguageBreadth/Surface.md) rejected both orders of mixed addition. | **Tested together.** The four Give 101 variants now emit identical plans and output. Three historical errors are intentional changes. Text plus int formats the right operand. Int plus text still fails. We checked 1,165 programs and 196 text cases. V05, V07, V14 and E17 were obsolete pending labels. Another 2,458 requests per mode exposed nine gaps. All seven local updates and both text loop cases now pass. Thirteen statement forms, unbraced return arms, Unicode scalar slices, 16 prior module pins and a prior bundle passed. A generic guard followed by a fallback now emits the same plan as an explicit `else`, including imported and dormant helpers. The scalar linker now respects imported records named `byte` and `string` and keeps library locals separate from unrelated caller names. Ordinary ordered helpers now work across module, record, loop and callback boundaries. Private recovery still rejects them. Owned-array `foreach` passed 364 checks including immutable receiver snapshots. After the correction, a wrong element annotation produces one diagnostic. The editor offers a tested fix only when rebinding succeeds. A new projection test exposed a dependency on the first record field in `Count`, `[^1]` and `foreach`. Length now follows the constructor and index checks independently of adjacent fields. The test program returns 7 in both declaration orders, with all four spellings. Old concrete pins and a v21 bundle reproduce the original result. Open templates adopt the consuming unit’s layout. The 64-position test now fits when another array or a similarly named helper is used elsewhere. The lesson examples give 17 for seven samples, −1 for zero and Contract for a negative number. |
| 5 · Performance · 31 Performance Lab and 03 runtime | The [matched service](Benchmarks/MatchedNext/Service/) took 20–31 times as long as C# with completed providers in earlier builds. | **Tested together.** The first sequential change passed 31 async checks and matched 80 observations. Trace selection and guard simplification improved all six paired cases. A single continuation removed the full excess allocation on suspended Quote and Directory, but made completed JIT calls slower. The proposed integration retains both suspension scopes. For two independent reads, the shared descriptor build beat the baseline in all 48 pairs. The combined JIT and Native AOT build reduced completed Quote time by 32.26% and 10.43% respectively. Both matched or beat the isolated C# control for completed callbacks. Held requests still trail that control. A verified closed read cut completed time by a further 22.65% and 19.01% versus its open counterpart in the same DLL. A smaller two-read join saved 32 bytes per suspended call. Incremental timing did not pass the 5% screen. |
| 2 · Library · 20 and lead | [Types](Experiments/TypesBcl/) and [Console](Experiments/ConsoleChecks/) already cover basic arithmetic and ordered input and output. | **Tested together.** Binary encodings passed 11,793 cases and 98 consumer cases per runner. The radix helpers passed 6,180 and 226. Incremental decoding and split frames passed 1,312 and 440. Bounded transfers through caller-owned streams passed 150 checks. `Give.Text` pins `Give.Characters` directly. Both dependency orders matched source packages across 17,856 replies. The dependency reader checked shared imports, changed files, hidden names and five historical pins. `Give.Http.Send`, ordinary wrappers, runtime URLs under exact method and origin grants, and repeated headers passed 650 checks against an in-memory transport. The earlier reader loaded all seven application exports. The simple imported wrapper passed 17 checks with each reader. The documented CLI invocation produced byte-identical source and pinned packages and retained the Unicode key. |
| 3 · Deployment · 08 and Wasm | `build-pipeline` rejects a dynamic integer `ReplaceAt` on a frozen array with GV3010. | **Tested together.** 207 CLR edit cases and direct CLR and Wasm calls cover both original dictionary failures. `Update` and `Insert` now deploy from the same plans. Dynamic int and char updates preserve old snapshots. Same-base branches may have different lengths. Read-only captures require compatible callers. The path limit is 32 edits, with 4,096 expanded branches in total. Raw escapes and incompatible callers still fail. The project inventory identified 152 v3 manifests and three legacy projects. It exercised 6,872 rows on each of the checked, JIT, Wasm and Native AOT targets across 34 numeric programs. A v16 range package exposed a missing version in the Console runner and the build inspector. Both use the package reader’s schema check now. Native AOT also passed 59 direct dictionary cases. All 150 earlier reports and three legacy classifications match the previous capture. Postage adds a library and 172 deployment inputs. The four-target capture has SHA-256 `8551ad9f24fa4a98def7d9e063415d940341c4df4e3d27839efea49bfce25ceb`. |
| 4 · Memory and ownership · Scalability | [Frozen collections](Experiments/Computation/Frozen/Collections/) copy an already immutable whole blob and store offsets for fixed rows. | **Tested together.** For 4,096 int rows, borrowing a whole blob and computing fixed offsets avoids 49,196 bytes of array data per open. Slices detach and all rows validate. A private single-use loop building 512 ints goes from 547,840 bytes of result arrays to 6,096 bytes in growth buffers and 2,092 for the exact result. Logical charges stay unchanged. The first 220 loop checks covered re-entry, late cancellation and truncated application recording. The new `ColumnSet.int` path brings this to 329. A dense frozen dictionary with eight keys reuses one detached 76-byte offset column for eight writes. It still owes 1,216 logical bytes for scans and results. Sparse probes retain the ordinary path. An independent comparison matched 2,078 observations, including calls canceled mid-loop, metering failures, application recordings and checked traces. Recording disables reuse. These are storage and behavior checks, with no timing claim. |
| 6 · Debugging and editing · 06 and 04 | [Compiler and scalar replay](Experiments/Editor/DEBUGGING.md) work. Console execution requires a host. | **Tested in disposable VS Code profiles.** The 0.14.34 package handled 150 split operations, a 4,096-event cap and two replays after a single Console execution. Restricted Mode blocked project creation and execution. The trusted host exercised compiler and runtime Square, typed locals, text plus int and a repair for the reverse order. Protocol checks cover loop annotations, updates, ranges and stale edits. Next, repeat packaging against the final compiler. |
| 7 · Independent verification · Formal | [Translation checks](Experiments/TranslationChecks/) reload original and specialized models. Some graph shapes remain unknown. | **Tested.** Seven previously unknown pairs now have graph proofs. The 489 differential comparisons include five counterexamples from deliberate edits and two cases still unknown. All 37 range pairs passed independent validation, including six changed graphs. A discarded scheduling experiment published after cancellation. A private recovery branch admitted an ordered write through a lambda. The correction rejects all 20 local and imported variants. Independent replay matched 46 direct and wrapper pairs. The transfer suite ran 384 overlapping requests without retaining targets. The closed provider review covered 280 Quote pairs and 17 byte-identical fallbacks. Independent validation of the private core included 144 observer comparisons and 48 held pairs on JIT and Native AOT. Work quotas remain separate. |
| 8 · Compatibility · 37 | [Existing translations](Experiments/IncursaTypes/) exercise selected real libraries. | **Tested together.** Original and range-based VirtualPath agree on 2,001 cases per mode. Both CalendarShift implementations agree on 6,709 cases. The combined tree also passed 928 range controls and nine imported-loop controls. A pinned billing client passed 4,810 monthly cases before and after a private dependency change on both models and both schedulers. The inventory covered 152 current and three historical projects. External repositories stay read-only. |

### Record recovery and serial calls

**Tested together in the candidate.** A private helper can accept or return the outcome of a complete record attempt. A successful projection still leaves adjacent fields dormant. An attempt observes fields in order and can stop before a later loop. A failed attempt reports the first failure code, and access to its payload raises Contract. The retained model uses existing projection and recovery instructions.

The expression checks passed 41,472 comparisons across both field orders, source and pinned packages, specialization and both evaluators. Independent checks covered cancellation, exact visit counts, required callbacks and records of 128 and 240 fields. The editor tests passed for concrete outcomes and their payloads. The model listing and binary both round-tripped 11 recovery cases per evaluator.

A signed 0.14.33 control exposed a separate serial bug. A scalar caller could see division by zero even after a helper returned its fallback. Fresh callers now wait on the result and any work the callee made mandatory. Arguments and subsequent serial statements keep their own checks. Four historical bundles rebuilt byte for byte. Four libraries with an old serial caller retained their original scalar plans. A new serial client of an older helper received the fallback. Use `Experiments/ExpressionChecks/serial_boundaries.py` to repeat the pinned tests.

### Retained folds and build-time evaluation

**Tested together in the candidate.** Both `Fold` and `FoldBytes` now work in a retained package. All 63 previously scalar-only placements joined the binding matrix. That gives 630 forms with three inputs and four execution paths plus 90 rejected neighbors. The same private step links across module boundaries without exposing its name to other clients. The new entry format is `give.entries.v18`. Scalar plans keep their earlier formats.

The source size is checked before the seed. Both schedulers accepted 65,536 steps with an ordinary iteration budget of zero. A fold still consumes any explicit call budget and the build's work budget. The tests cover the first failing state field, ownership of byte and line values, cancellation, ordered effects and 900 nested helper calls. Editing an imported step invalidates the dependent constant. A caller can keep its binding when the import's signature stays fixed.

A direct call gave the optimizer a constant index for a step also used by a fold. The resulting code once returned 1 where the source returned 99. Both evaluators recovered 99 after the fix. Eight optimized source pairs now run 152 comparisons. Protected provider comparisons follow the step as well. The translation checker withholds a general proof for changed live folds. Independent model tests checked 196 compact bytes, 24 malformed inputs and earlier scalar pins. The compiler and runtime recordings showed all four step visits in both directions.

The existing Decimal fee example now compiles as a retained transform with 26 bodies. The 256-activity limit still applies to each body. Both schedulers passed eight cases including ties of both signs, formatting, rejection and overflow. Wrapping the formatted fee in a public receipt still exceeds the scalar budget.

### Private shapes and interfaces

**Tested in the candidate.** Calendar, UUID and Decimal now work behind private contracts in a namespace. Four routes produced the expected values or failures in 560 executions. The first linker draft could call a consumer’s identically named `Price` instead of the pinned operation. The compiler now keeps the original owner through relocation, including inherited operations, build-time calls and loop captures. A public member still has priority. A pinned module hides private and internal members. A hidden member cannot suppress a matching operation declared by its consumer. Existing exported record layouts stay concrete.

The postage example charges 155 cents to upgrade a 350 gram parcel. Zero grams fails the validator. Both schedules and the .33 reader agree on the two requests in the linked plan and the retained package. The older compiler rejects the new scoped source module. The source package and pinned package are byte-identical. Readable and compact forms round-trip. The linked plan passed all 172 rows on each of the checked, JIT, Wasm and Native AOT targets in the full inventory.

**Tested in isolation.** A pure pinned library and its client can each own private arrays. Scalar linking and packaging agree on 188 replies for the [path](Experiments/IncursaCompatibility/VirtualPath.gv), [journal](Experiments/CollectionContracts/Journal.gv), [sample](Experiments/ArrayExamples/Samples.gv) and mixed-version checks. The archived concrete library still raises division by zero where the current compiler can compute a length of 1. A caller cannot use the library’s record as its own array element. Closed annotations and constructors retain the library’s meaning of `byte`, `char` and `string` even next to unrelated records with those names. A composed record carries the declaring public module’s exact pin. Replacing that module breaks the link. Open template imports still use packages.

## Compiler and runtime overhead

The comparison starts at the tested sequence change `4386eb4c` applied to `b100aeb`. The goal is to remove work at compile time while keeping every current guarantee. Each candidate must distinguish what disappears from generated code from what is selected while running. Unless the compiler has checked evidence, a dynamic provider retains its full contract.

| Owner | Change under investigation | First evidence required |
| --- | --- | --- |
| 06 · Context isolation | **Tested.** The completed fast path leaves the callback inside its original context boundary. One runtime now selects explicit activation on JIT and ordinary async methods under Native AOT. The two dispatch routes were observed in actual callback stacks. | Compare callbacks and caller state on completed and held calls, with context notifications, suppressed flow, exception identity and cancellation during restoration. |
| 08 · Tracing | **Tested.** Quote and Directory each choose once. Unobserved bodies omit all three import names and slot numbers. The observed branches keep them. A separate compiler change combined identical guards and removed a saved value. Quote went from 120 to 106 unobserved CIL instructions, retaining all three completion checks. | Inspect emitted CIL and test toggling tracing between invocations, re-entry, delayed settlement, replay order and faults. |
| 16 · Provider contracts | **Tested in isolation.** One companion binds a direct read to an exact, total, in-assembly integer computation. A second replaces only the verified `Lookup` in Quote. It retains two dynamic sites, authorization and publication. Cancelable and observed requests use the ordinary export. | Demonstrate what an exact binding proves. Replace or defer the provider and check that null results, cancellation mismatches, error identity, cleanup and effects are still handled. |
| Lead · Suspension | **Tested in isolation.** A rejected version retained eight provider targets after completion. The latest version released all tracked objects and matched direct C# at 304 bytes on held Quote and 232 on held Directory. Completed JIT calls regressed. | Keep the two-scope fallback. Require completed and genuinely held controls before selecting any single-continuation version. |
| 03 · Independent calls | **Tested together.** Two verified independent reads share no slot array. Retaining five original context boundaries and both failure captures passed 184 semantic controls, 288 notification chains and the foreign completion regression. | Verify both are admitted before the first resolves. Drain both on failure, preserve ordered failures and keep the generic scheduler for other graphs. |
| Formal and 31 | Independently challenge each optimization before measuring it. | Use the same baseline, direct and isolated C#, JIT and Native AOT. Separate completed, skipped, genuinely pending and independent work. Record time and bytes separately for individual changes and their combination. |

### What belongs to .NET

Give specifies which effects may run, their dependencies and the observable results and failures. The .NET host also accepts arbitrary CLR delegates. It must preserve how earlier CLR exports isolate those delegates, restore ambient state and report cancellation. A notification from an `AsyncLocal` can change what the next provider sees or cancel a call. This is a CLR interoperability constraint. Its tests and mitigations belong to the .NET emitter and runtime. It imposes no new rule on Give programs, the portable model, shared optimizations or other deployment targets.

**Rejected.** The first suspension experiment checked that the provider had left the caller’s context unchanged. That condition missed changes caused by an `AsyncLocal` notification during resumption from a foreign context. Under that test Quote returned 216 instead of 3,037. The experiment is excluded from performance runs and integration. A second experiment omitted boundaries around the admission of independent reads. In a CLR notification test, Balance returned 105 instead of 10. A partial fix still allowed publication after cancellation. Both versions are excluded.

A separate two-read experiment also failed when it removed the asynchronous error-capture step after each provider. On a foreign thread the first held result triggered a chain of ambient notifications. The original service canceled before the second reply. The changed service missed cancellation and returned 10. Both reply orders and both observer modes failed. Keep the capture step for CLR providers. This version never entered the timing lab.

## Matched service

[Historical protocol](Benchmarks/MatchedNext/Service/Protocol.md) · [raw captures and hashes](Benchmarks/MatchedNext/Service/evidence/) · [paired analysis](Benchmarks/MatchedNext/Service/README.md). The following numbers are from **324ab82**, paired with **82371e0**. They describe the earlier batch comparison. Each query used 2,048 requests. Rare allowed 128, dense allowed 1,920. A denied request skipped the factor read and receipt. The ratio is the median of paired ratios, so dividing the displayed medians can differ.

| Workload | Target | Give ns/request | C# ns/request | Give/C# | Give bytes/request | C# bytes/request |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Rare | JIT | 493.0 | 16.0 | 30.92× | 1,918 | 13.5 |
| Dense | JIT | 932.8 | 44.8 | 20.83× | 3,346 | 202.5 |
| Rare | Native AOT | 372.2 | 16.4 | 22.67× | 1,859 | 13.5 |
| Dense | Native AOT | 860.4 | 42.4 | 20.30× | 3,245 | 202.5 |

### Current baseline on b100aeb

**Measured by 31 on 17 December 2026.** The current executable uses AsyncSequence with three callback sites. The matched C# implementation and Give allocated the same number of bytes per request in this workload. A latency gap remains. These observations precede the new implementation work.

| Workload | Target | Give medians ns/request, A and B | C# medians ns/request, A and B | Center of paired ratios | Bytes/request in each arm |
| --- | --- | ---: | ---: | ---: | ---: |
| Rare | JIT | 64.717 / 66.122 | 15.605 / 15.849 | 4.160× | 13.5 |
| Dense | JIT | 130.167 / 132.405 | 44.271 / 43.986 | 2.975× | 202.5 |
| Rare | Native AOT | 45.980 / 45.654 | 16.825 / 17.008 | 2.709× | 13.5 |
| Dense | Native AOT | 99.345 / 99.548 | 41.524 / 41.524 | 2.395× | 202.5 |

A runs Give first and B reverses the order. Each process warms up three times and measures nine batches of 2,048 requests. One logical processor, tiering disabled for JIT, .NET 10.0.16. Provider counts and traces passed. Background activity remained on the machine, including variation in C# samples. Use these as exploratory batch ratios within this service only. The compressed raw data has SHA-256 `a1985f155b075cd799a35d515d3da016e353e1b28ef27094b9bb92ccf8bb81a9`.

### Paired run of the first scheduling change

The candidate on b100aeb, patch `4386eb4c…`, consumes successful completed tasks in the current generated call. It still awaits pending tasks and isolates each provider's execution context. Both runs use the same nine-step sequential export. The table shows the two fresh opposite-order comparisons per revision, averaged over their respective batch medians. Each rightmost ratio uses the matched C# batches.

| Case | Baseline ns/request | Candidate ns/request | Baseline / C# | Candidate / C# |
| --- | ---: | ---: | ---: | ---: |
| Rare JIT | 67.00 | 57.09 | 4.164× | 3.586× |
| Dense JIT | 130.53 | 101.06 | 2.820× | 2.285× |
| Rare Native AOT | 45.89 | 36.90 | 2.769× | 2.197× |
| Dense Native AOT | 100.38 | 78.84 | 2.359× | 1.884× |

31 ran baseline A, candidate A, candidate B, baseline B under one exclusive lock. All 72 checks and 32 timing launches completed. Retained 288 measured batches, including variable samples. The machine was 72% idle before measurement. Both arms again reported 13.5 bytes per rare and 202.5 per dense request. Formal replay agreed across 80 observations and a further 48 interleaved requests per revision. The candidate is faster in these observations and still exceeds the target. Raw gzip SHA-256 digests are `ca3df138b1af4b9df71477170714cdd02284d78171939510c29e647d8b226cb9` and `1d56e9d2d70e24c0919e8546ab3b17d5e2422b26dd2a9588266604f06c118ac9`.

### Additional callback state machine

A manual replacement initially dropped a cancellation and allowed a publication. We rejected it before timing and added the failure to the checks. A corrected candidate, `56851df8…` applied after `4386eb4c…`, matched all context and cancellation controls including 576 late trace and 384 concurrent settlement cases per revision. It changed Give's time by −0.07% and +0.30% in rare and dense JIT cases and increased both Native AOT times by 16.38% and 16.41% respectively. Allocations remained equal. We kept the simpler compiler-generated async method. The separate run retained 288 measured batches under the same order and lock. These numbers describe the two builds in that run only.

### Completed and held calls

The lab then compared the original build against the simpler candidate across 12 alternating blocks for seven workloads and both deployment modes. All 672 launches passed their work checks. Quote admitted one gate and skipped two callbacks on denial. Approved Quote admitted all three. In the held case the caller verified that lookup was pending and publication had not started before releasing the provider. Directory required three dependent callbacks. Balance admitted both independent reads before the first was released.

Completed sequential requests used 11.9–27.4% less batch time. Actual suspension improved by 6.5–8.8%. The four intervals for Balance all included no change. Balance still took about 9.5 times as long as C# for completed tasks. Raw SHA-256 `51b370387a28a33b7063d47068078f3e3c6732a77b0384cf4f0e1b65b37c367e`. Some individual readings were shorter than a timer tick, so the comparisons use batches.

The held paths still allocated more. On this .NET 10.0.16 arm64 JIT run, a 168-byte provider state plus a 184-byte Quote state replaced one 136-byte C# state, for **216 extra bytes**. Directory used a 176-byte outer state, for **208 extra bytes**. Native AOT showed the same difference in process totals. Object sizes were inspected only under JIT.

### Where the remaining time goes

To interpret the remaining gap we compared direct sequential C#, sequential C# with a separate execution-context boundary for every admitted provider, and the generated Give service. The middle arm also preserves trace order and cancellation and error semantics. The differences estimate what this particular implementation of those duties costs. The residual includes dispatch, generated code and any differences between the implementations of those duties. This experiment cannot isolate CIL dispatch.

In 12 balanced blocks, 144 launches measured completed calls. All three arms allocated equally within each case. The first three columns give median nanoseconds per request. The last two give median differences calculated within each block.

| Providers and mode | Direct C# | Isolated C# | Give | Isolation and checks | Remaining difference |
| --- | ---: | ---: | ---: | ---: | ---: |
| One · JIT | 12.66 | 39.23 | 52.76 | 26.49 | 13.59 |
| Three · JIT | 33.22 | 78.83 | 92.49 | 45.04 | 14.41 |
| One · Native AOT | 13.54 | 26.25 | 31.58 | 12.73 | 5.15 |
| Three · Native AOT | 32.15 | 65.56 | 69.00 | 33.47 | 3.88 |

The C# control reproduced about 66–91% of the gap. The residual changed little with the number of calls. This points to investigating fixed invocation overhead alongside provider costs. The figures describe a specific implementation on the same machine as the paired run. They set no minimum cost for the language. Raw gzip SHA-256 `f8bff0ef90f6fea06e4b3ea76680541208b6cca8973b7ecec8c11c6c9320e7d6`.

### Smaller unobserved callbacks

In a separate 288-launch comparison, `772a816a` specialized the runtime helpers for unobserved unary and binary calls. For a held lookup the excess over C# fell from 216 to 176 managed bytes in JIT and Native AOT. Timing for held requests was inconclusive. The three-provider completed JIT case took **3.86% longer**, with the middle paired interval from +2.32% to +5.33%. The AOT median improved 1.54% while the C# control moved the other way. Keep this as an allocation experiment. Raw SHA-256 `cd92217ee240482b6234c0a182a2c03559a10ece7f12b63b9fec2f63f74f3d9c`.

**Measurement policy.** Run one benchmark at a time with other builds and tests paused. Keep setup, warmup and the timed request boundary distinct. Preserve revision, environment, input, deployment, provider and worker policy, output digest, counts, raw samples and repeat order. Report allocation and latency separately. Investigate repeated regressions over 10%. Keep single-family results separate from portfolio and tail claims.

### Emitted tracing and provider context

Each comparison used 12 paired blocks and 432 serialized launches of the same three inputs with direct C#, isolated C# and generated Give. Times are median paired changes relative to `4386eb4c`. A minus sign means less time. Held bytes are the approximate managed allocation per request, including the provider. On both backends the baseline used 520 bytes, direct C# 304 and isolated C# 464. On completed requests all three used approximately 216 bytes.

| Candidate | Denied JIT / AOT | Completed JIT / AOT | Held JIT / AOT | Held bytes |
| --- | ---: | ---: | ---: | ---: |
| Slot 07 · trace selection | −8.09% / −6.33% | −6.84% / −5.92% | −1.45% / −5.36% | 448 |
| Slot 08 · explicit provider activation | −32.22% / +7.87% | −17.94% / +7.83% | +4.00% / +1.95% | 480 |
| Slot 09 · shared suspension with trace selection | +40.43% / +8.73% | +70.29% / +17.61% | −4.21% / −8.82% | 360 |
| Slot 10 · trace selection and provider activation | −46.82% / +0.88% | −30.12% / +1.72% | +1.50% / −2.28% | 448 |
| Slot 12 · trace selection and guard simplification | −15.91% / −14.33% | −10.63% / −9.67% | −3.07% / −6.36% | 440 |
| Slot 13 · trace selection, guard simplification and provider activation | −51.18% / −6.78% | −31.98% / −1.69% | +0.58% / −2.40% | 440 |
| Slot 14 · one shared continuation with live state | +24.26% / +4.21% | +48.16% / +13.39% | −13.48% / −13.29% | 312 |
| Slot 17 · guards and direct result transfer to one continuation | +16.98% / −6.39% | +40.27% / +6.57% | −16.37% / −17.22% | 304 |
| Slot 20 · guard simplification with deployment-specific activation | −51.02% / −13.85% | −32.26% / −10.43% | +0.11% / −4.55% | 440 |

Slot 07 emits two versions of the callback sequence. The observer is read once at invocation. The unobserved body needs no callback name, trace slot or recorder. It keeps the dynamic delegate checks and context restoration. The measured timing change includes both the new code and the smaller unobserved helper. It cannot be attributed to a lookup alone. Slot 08 keeps the baseline generated code and changes how the .NET runtime starts and settles a provider. Its standalone Native AOT regression rules it out as the default.

Slot 09 shares continuation state only if the provider leaves compatible contexts. A foreign context change during settlement still requires a second restoration. Its held allocation came within 56 bytes of direct C#, but the slower completed path excludes this version. Slot 10 kept two suspended scopes. It improved the JIT completed path and slightly regressed the Native AOT completed path. Each row has a separate paired baseline. Subtracting rows would mix those runs.

Slots 12 and 13 run the same generated Quote code. At compile time the emitter groups identical signed guards, uses the chosen arm directly at a qualifying join and saves only the first slot across suspension. A resume position is stored only on a pending or unsuccessful read. The authorization test count fell from five to one. Three completion tests and both traced and unobserved bodies remain. Slot 12 took 1.045× the matched C# time for completed JIT and 0.954× on Native AOT. Slot 13 took 0.787× and 1.045× respectively. Its held JIT paired interval spans zero. The same transformation preserves 8,192 Quote checks and exact trace identity.

Slot 14 reduced the managed allocation gap on held Quote from 216 to 8 bytes relative to direct C#. The two measured deployments agreed on a reduction of about 208 bytes per request. With compatible provider contexts, one typed continuation holds the live generated state. The slower completed path rules this version out as a default. This measurement covers Quote with a held lookup. Slot 18 tests Directory separately. The recorded input manifest for Slot 14 starts with `337b5d36`.

Slot 17 moved completion tests into the three provider helpers. Each helper fills the caller’s answer or pending operation directly. The unobserved Quote method now contains 79 IL instructions, down from 106 in Slot 12. These counts exclude the helpers. The held request used 304 managed bytes on both targets, matching direct C# and removing the original 216-byte gap. Held time fell to 288.35 ns on JIT and 150.90 ns on Native AOT. Completed calls took 128.08 ns and 73.38 ns respectively, so this version remains an experiment. The independent gates include 768 mixed synchronous and queued completions.

The lab retains the raw launches, intervals, control drift and manifests in `Benchmarks/ServiceVariants`. The SHA-256 prefixes in table order are `3b2c09fe`, `94423d2b`, `e6de44b1`, `6b091c02`, `cdf20cc3`, `9b3e4a4f`, `337b5d36` and `788539d9`.

Slot 18 ran the same code on Directory, where all three callbacks are mandatory. Holding the first callback reduced allocation from 440 to 232 bytes on each target, matching direct C#. Isolated C# used 392 bytes. Paired time fell 11.66% on JIT and 20.19% on Native AOT. The cached case took 44.20% longer on JIT, with a slowdown in every pair, and 4.59% less time on Native AOT. Cached requests used 72 bytes in all arms. All 672 controls and 24 traversals passed. The 288 serialized launches are recorded in `Benchmarks/ServiceDirectory/Slot18.md` and the raw digest starts with `d38d5a46`.

### Selected sequential implementation

Slot 20 keeps the Slot 12 generated guard and trace decisions. For an unobserved call the runtime checks `RuntimeFeature.IsDynamicCodeCompiled`. JIT uses explicit, stack-based provider activation. Native AOT uses ordinary async methods. The same .NET assembly ran both ways. Separate callback stacks on each target confirmed the dispatch. Both paths preserve the two restorations and check the actual provider result.

| Three-callback Quote | Mode | Direct C#, ns | Isolated C#, ns | Give, ns | Give / isolated | Give / direct / isolated bytes |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Completed | JIT | 32.86 | 77.69 | 61.35 | 0.787× | 216 / 216 / 216 |
| Completed | Native AOT | 31.89 | 64.90 | 62.20 | 0.956× | 216 / 216 / 216 |
| Held | JIT | 162.35 | 314.11 | 342.31 | 1.090× | 440 / 304 / 464 |
| Held | Native AOT | 82.29 | 165.89 | 171.75 | 1.038× | 440 / 304 / 464 |

Ratios are paired estimates. Times are medians of process medians. Every pair improved over the sequence baseline in the completed and denied cases. Held JIT showed no clear change, with a −0.80% to +0.47% interval. Held Native AOT improved by 4.55%, below the lab’s 5% threshold. The 432 launches and raw data are in `Benchmarks/ServiceVariants/Slot20.md` and `slot20.json.gz` with digest starting `6985eccd`. The study covers the whole change. Direct C# remains faster and omits the per-provider isolation and normalization obligations.

### Closing a proven read

Slot 16 used a separate 432-launch schedule in `Benchmarks/ServiceClosed` with archive `7b11d56d…`. In these closed-provider studies, `Lookup` computes the total expression `unchecked(x * 3 + 1)` and the held case suspends authorization. The bound and open exports come from one DLL. The compiler verifies both plans and the import order. It replaces one of the three delegates with integer multiplication and addition, retaining both dynamic providers. A stale revision falls back to the ordinary export. Observation or a cancelable token runs the original sequence with the same private implementation.

| Quote case | Target | Open ns | Bound ns | Direct / matched C# ns | Paired time change | Bound minus open bytes |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 47.31 | 52.92 | 12.12 / 44.03 | +11.30% | 0 |
| Denied | Native AOT | 29.57 | 32.22 | 14.27 / 26.63 | +9.29% | 0 |
| Completed | JIT | 82.03 | 72.96 | 24.43 / 64.57 | −11.43% | −71.93 |
| Completed | Native AOT | 60.52 | 50.48 | 24.12 / 47.64 | −17.04% | −71.93 |
| Held | JIT | 309.96 | 315.87 | 136.36 / 284.87 | +1.65% | −79.93 |
| Held | Native AOT | 170.53 | 159.01 | 76.02 / 149.94 | −6.63% | −79.93 |

The measured contrast includes the different entry signatures and task creation. Denied calls never reached the calculation. Both paid more for the bound path. Keep binding explicit. No inference about a dynamic callback follows from its name or a host assertion.

Slot 21 repeated the closed calculation with the combined build in 432 launches. The compiler now emits only the unobserved body inside the private core. The public selector still checks tracing and cancellation. The closed entry has two callback sites, down from three. The CIL inspection, paired report and compressed observations are in `Benchmarks/ServiceCore` with archive digest `1bd91749…`.

| Case | Target | Open ns | Bound ns | Direct / matched C# ns | Paired change | Bound bytes |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Denied | JIT | 25.04 | 23.14 | 12.11 / 43.85 | −7.55% | 0 |
| Denied | Native AOT | 26.60 | 26.67 | 13.39 / 25.59 | +0.27% | 0 |
| Completed | JIT | 59.88 | 45.90 | 26.94 / 67.51 | −22.65% | 144 |
| Completed | Native AOT | 58.63 | 47.47 | 24.19 / 49.37 | −19.01% | 144 |
| Held | JIT | 341.97 | 327.55 | 140.40 / 285.98 | −3.35% | 432 |
| Held | Native AOT | 167.36 | 154.24 | 77.20 / 150.69 | −8.50% | 432 |

Binding saved about 72 bytes on completion and 80 on held authorization. Held JIT was 14.52% slower than the isolated C# implementation and 1.57% slower than the original Give sequence. The open JIT call took 6.13% longer than the sequence. On Native AOT the bound call took 4.39% longer than isolated C# with the interval spanning zero. Direct C# was faster throughout. Denial on Native AOT split six pairs each way. These results include both the changed signature and implementation.

### Two independent reads

Slot 11 used 288 serialized launches in 12 paired blocks on the same machine. The compiler selected a fixed two-read join for Balance. It kept all five context boundaries and removed the generic frame, slot array and lazy cells. The independent checks covered both admission orders, both held reads, late faults, cancellation and chained notifications. The held timing case released the first read after checking that the second had completed. One top-level request was in flight.

| Provider state | Mode | Give before → after, ns | Direct / matched C#, ns | Paired time change | Give before → after, bytes | Direct / matched C#, bytes |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Completed | JIT | 253.90 → 91.48 | 28.67 / 78.43 | −64.07% | 1,536 → 432 | 72 / 432 |
| Completed | Native AOT | 254.20 → 98.92 | 26.84 / 86.54 | −61.23% | 1,472 → 432 | 72 / 432 |
| Held | JIT | 1,294.08 → 1,068.68 | 205.27 / 686.24 | −17.29% | 2,496 → 1,544 | 312 / 1,032 |
| Held | Native AOT | 936.98 → 772.55 | 100.49 / 348.83 | −17.65% | 2,432 → 1,544 | 312 / 1,032 |

The matched C# method keeps five async scopes and isolates each provider. Direct C# can skip the second callback on an immediate throw. Matched and Give admit it. Held Give still used 512 more bytes than matched C#. The `Benchmarks/ServiceBalance` report includes all 480 untimed controls, 24 full traversals, host load and control drift. Raw evidence starts with SHA-256 `77d81dd8`. The lab found no median control drift over 5%.

Slot 15 used another 288 launches to compare the original sequence build with private single-consumer `ValueTask` results in the specialized pair. Allocation on the cached case fell to 72 bytes. JIT took 196.01 ns and Native AOT 120.28 ns. Held calls used 1,496 bytes and took 1,143.57 ns and 796.45 ns respectively. The independent controls matched, including 1,024 double suspensions. Both timing medians were higher than in the separate Slot 11 capture. The two builds were never directly paired. The smaller cached allocation alone did not justify selecting this variant. Slot 15 raw evidence starts with `abf5e627`.

Slot 19 moved the operation, export name and both slot and import pairs into one immutable per-export descriptor. The emitter no longer passes those six values at each call. All five context boundaries remain in the generated service. A prior assembly with the original runner signature still works. The lab compared the full build with the same sequence baseline across 288 launches. All 48 paired changes favored Give's specialized build. The report in `Benchmarks/ServiceBalance/Slot19.md` records all 480 controls and 24 traversals, with raw digest beginning `6803bcc8`.

| Provider state | Mode | Give before → after, ns | Direct / matched C#, ns | Paired time change | Give / direct / matched bytes |
| --- | --- | ---: | ---: | ---: | ---: |
| Completed | JIT | 253.44 → 86.95 | 28.59 / 77.64 | −65.81% | 432 / 72 / 432 |
| Completed | Native AOT | 253.73 → 96.22 | 26.95 / 85.23 | −62.07% | 432 / 72 / 432 |
| Held | JIT | 1,290.64 → 1,059.50 | 203.73 / 686.88 | −17.78% | 1,464 / 312 / 1,032 |
| Held | Native AOT | 939.73 → 769.96 | 99.62 / 345.52 | −17.76% | 1,464 / 312 / 1,032 |

A follow-up removed a context boundary while waiting for both providers. A foreign completion then returned 10 instead of honoring cancellation. The CLR regression covers both release orders with tracing on and off. That change was rejected before timing. The 80-byte difference from Slot 11 comes from separate captures.

The active candidate retains both read captures and makes the .NET compiler select the span overload of `Task.WhenAll`. The generated success path has no two-element task array. Failures can still allocate one. In Slot 22, the lab compared this version, the descriptor and the same sequential baseline in 12 paired blocks. All 720 controls and 36 full traversals passed. The report in `Benchmarks/ServiceJoin/Slot22.md` replays the 432 launches from raw SHA-256 `b6eb19fde5deeff958009a9b1ecdc1c7893bfea517529b7470939847c098cc60`.

| Provider state | Mode | Direct / matched C# / Give, ns | Direct / matched C# / Give, B | Change from descriptor | Change from sequence baseline |
| --- | --- | ---: | ---: | ---: | ---: |
| Completed | JIT | 28.93 / 79.65 / 88.65 | 72 / 432 / 432 | −0.79% | −65.96% |
| Completed | Native AOT | 27.21 / 86.85 / 97.90 | 72 / 432 / 432 | +1.35% | −61.39% |
| Held | JIT | 204.60 / 688.40 / 1,059.72 | 312 / 1,032 / 1,432 | −0.30% | −18.37% |
| Held | Native AOT | 100.19 / 349.57 / 770.70 | 312 / 1,032 / 1,432 | +1.13% | −16.99% |

Held requests used 32 fewer bytes in all 24 comparisons with the descriptor. They still cost 400 bytes above matched C#. The time change for held calls spans parity in both modes. The completed AOT control ran 1.35% slower even though completed requests skip the join. No incremental time change crossed the 5% screen. The combined version beat the sequential baseline on time in all 48 pairs.

## Combined service comparison

**Measured on the frozen .34 review tree.** Both studies used the .NET 10.0.16 runtime `7677e31f` on one Apple M4 Pro. The admission checks included 80 service observations, 184 independent-read cases, 384 overlapping calls, provider lifetime, reentry, trace and cancellation controls. The lab checked 2,736 controls and 162 full traces before timing. The lead independently reconstructed the reports from the pinned evidence.

[Slot 23](Benchmarks/ServiceIntegrated/Slot23.md) used 1,512 ordinary and 432 separate closed-provider processes. Each client waited for its response before the next call. All 14 ordinary median comparisons took less time than signed `b100aeb`. Thirteen cleared the 5% screen. Lower ratios mean less elapsed time.

| Balance | JIT vs signed | Native AOT vs signed | JIT vs matched C# | Native AOT vs matched C# |
| --- | ---: | ---: | ---: | ---: |
| Both replies ready | 0.310 | 0.382 | 1.112 | 1.125 |
| Asset pending, Offset ready | 0.812 | 0.819 | 1.567 | 2.219 |

Waiting for Asset costs 400 extra managed bytes per request compared with the isolated C# implementation. The .NET 10.0.16 JIT layout check attributes 224 bytes to two suspended Capture frames, 120 to Join, 8 to Read and 16 each to Operands, Binary and RunDescriptor. Both implementations allocated a 72-byte WhenAll promise. In a separate untimed diagnostic with **both** reads pending, the totals were 1,792 and 1,272 bytes. The extra 120 bytes came from the second read’s Capture and Read frames.

Directory with a pending read took 8.46% more JIT time than the intermediate sequential build, despite using 72 fewer bytes. It took 0.92% less time than the signed baseline. A verified closed read reduced ready Quote time by 24.58% on JIT and 19.85% on Native AOT against its open path, saving about 72 bytes.

[Slot 24](Benchmarks/ServiceLoad/Slot24/Slot24.md) scheduled 16,000 requests per second in bursts of 16. All 2,359,296 replies settled, including 18,432 expected faults. Across 12 paired blocks the median scheduled-arrival p95 ratios to matched C# were 1.112 and 0.980 for ready JIT and AOT calls, and 1.041 and 1.045 with Asset pending. Four individual blocks exceeded 1.20. Every Give process and 133 of 144 processes overall had a queue, dispatch or window warning. **36 replies finished after the offer window.** Held AOT p99 was 1.497× matched, with about 23% more process CPU and 40% more managed bytes. These results describe one schedule and machine.

### One pending provider

[Slot 25](Benchmarks/ServiceJoinRun/Slot25.md) compares the frozen runtime with a CLR change that awaits the remaining task directly after one sibling succeeds. Both provider calls are admitted, and both callback restoration scopes and the join boundary remain. Independent checks matched 184 read cases, four foreign-context cases and 1,728 further observations. The two earlier comparisons exclude this change.

| Provider readiness | Paired JIT time | Paired Native AOT time | Change in managed bytes per request |
| --- | ---: | ---: | ---: |
| Asset pending, Offset cached | −4.46% | −2.76% | −72 |
| Asset pending, Offset freshly completed | −4.75% | −1.56% | −72 |
| Offset pending, Asset cached | −4.82% | −3.01% | −72 |
| Both pending | +0.19% | +0.75% | 0 |
| Both cached | −0.32% | −0.19% | 0 |
| Both freshly completed | +0.65% | +0.03% | 0 |

Retain this change for the allocation reduction. None of the Give time comparisons met the 5% screen. The primary case still takes 1.48× and 2.13× as long as matched C# respectively. The cached JIT control was noisy. Individual observations have inadequate clock resolution. The report keeps batch elapsed time and pending duration separate. This test controls task completion inline and makes no claim about network delay or offered load.

## Restart

Start with the signed revision above in an isolated archive. Verify [the regression commands](Experiments/LanguageBreadth/Give101.md) for the affected paths, then the [service contract](Benchmarks/MatchedNext/Service/Quote.msf). The persistent lead owns the queue, shared interfaces, timing slots, review, integration and scoped signature. Each owner sends a focused patch, digest, exact replay and limitations. Preserve the installed review extension, active profile, personal workspace, draft files and historical captures.
