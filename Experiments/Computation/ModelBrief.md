# The computation model as a language

Research brief, 2026-12-13

This [Developer Preview](../DeveloperPreview/Matrix.md) experiment asks whether the computation model can serve as a language. The [North Star](../../NORTH_STAR.md) describes the design goals. The syntax and encoding choices below are provisional.

## The promise

**Every valid portable computation can be saved, inspected and handed to an independent tool without changing its meaning.** Machines need a compact, deterministic representation. Humans need a precise way to read, author, diff and explain the same computation. If readability conflicts with semantics, improve the tools. Never remove information the model needs to run correctly or expose useful parallelism.

A frontend can stop after producing a model. Another producer can build one with no Give syntax, AST or source compiler. An application can link reusable definitions, analyze an individual entry and hand the verified result to an interpreter or compiler. Programs need not expose their original source. The model still reveals behavior and is not a confidentiality mechanism.

## One meaning, several representations

| Layer | Responsibility |
| --- | --- |
| Semantic model | Define legal programs and observable results. Give each operation, type, edge and boundary precise versioned semantics independent of storage, scheduler and backend. |
| Machine encoding | Preserve that information compactly. Support deterministic output, bounded decoding, version negotiation, validation and stable references between definitions. Measure size and loading cost before standardizing bytes. |
| Lossless text | Provide a deterministic assembly and disassembly format. A reader can inspect and edit it directly, see every meaningful dependency and round-trip it. Include qualified names, typed operands, stable local references and explicit obligations. |
| Explanatory views | Derive a concise listing, graph and source-linked explanations. Collapse repeated bodies, name common patterns and highlight demand or a critical path. Clearly label omitted detail, inferred facts and recorded observations. A summary never substitutes for a complete artifact. |

Keep presentation names, comments and source maps optional. Preserve all names and identities that affect linking, type identity, visibility or effects. Keep definition identity separate from invocation, occurrence, provider revision and resource identity. Avoid renumbering unrelated definitions after a small edit. Distinguish an exact artifact hash from a normalized model comparison. Do not assume either proves behavioral equivalence.

## Saved Give models

The complete schema identifier belongs to the wire format. For example,
a `give.entries.v1` package can contain a `give.computation.v1` body. The
reader checks both identifiers. An earlier prefix with the same version
number is incompatible. Rebuild those artifacts from source and update
dependent pins, including any package that embeds the changed bytes.
Within the Give format, keep the [versioned fixture hashes](../ColumnModelChecks/)
and the [Console example](../ConsoleChecks/Legacy.json) stable.

## What must survive a round trip

- **Organization.** Version, operation vocabulary, modules, public entry points, private reusable definitions, typed imports and exports, required capabilities and implementation pins where applicable. A package may retain several roots without becoming one flattened graph.
- **Values.** Width, signedness, arithmetic and failure mode, nominal identity, layouts, ownership, borrow lifetime, constructor constraints, projections and independent outputs. A target must preserve required semantics or diagnose unsupported features before execution.
- **Demand and permission.** Keep data dependencies, guards with polarity, branch selection, successful completion, ordering on shared resources, group joins, result roots and completion roots distinct. Preserve sharing versus repeated occurrences. A skipped, failed, canceled or committed operation has different consequences.
- **Composition.** Preserve calls, folds, iteration, stream boundaries and explicit handoffs. An ordinary call can leave inputs unused. An explicit publication may require the entire value. The model describes obligations. The host supplies capabilities and arbitration. A file cannot grant access to a live resource.
- **Analysis.** Explain what is required, conditional or unreachable, and why a check is retained or omitted. Derive proofs from verified inputs at each call site. Never trust unchecked flags from an artifact. Keep scheduling choices and a particular execution trace separate from the program.

## A reading test

This proposed listing shows the complete logic of one small example. Names and syntax may change. The first endpoint has a known amount. The second accepts any signed 32-bit amount. The host returns a nonzero integer for approval. The denied result is a demonstration convention.

```text
package Demo
  import Authorize() -> i32 ordered ledger
  import Header() -> i32 read
  import Publish(i32) -> i32 ordered ledger

  private Pricing.Quote(%amount: i32, %header: i32) -> i32
    %fee   = const.i32 5
    %price = add.checked.i32 %amount, %fee
    result %price

  export Api.Fixed() -> i32
    %amount = const.i32 100
    %ok     = Authorize()
    %header = Header()
    %price  = call Pricing.Quote(%amount, %header) when +%ok
    %write  = Publish(%price) when +%ok previous %ok on ledger
    %denied = const.i32 -1
    %answer = select %ok, %price, %denied
    result %answer
    complete %write

  export Api.Live(%amount: i32) -> i32
    %ok     = Authorize()
    %header = Header()
    %price  = call Pricing.Quote(%amount, %header) when +%ok
    %write  = Publish(%price) when +%ok previous %ok on ledger
    %denied = const.i32 -1
    %answer = select %ok, %price, %denied
    result %answer
    complete %write
```

A line declares an occurrence. Its position alone never requires eager evaluation. The return value does not consume the acknowledgement, yet the ordered write must settle or be legitimately skipped. Header must be bound and type checked even when no invocation will read it under today's linking contract. Changing just the second operand of the addition from %fee to %header makes the read necessary on approved requests. The endpoint bodies stay unchanged.

A useful human view should answer in under a minute which fee is used, why a header did or did not run, what must finish before return, and whether overflow is possible at each call. A useful machine view should let a tool derive those same answers without parsing the display.

## First experiment to assign now

1. **Inventory the existing contracts.** Start with [Plan](Plan.cs), [PlanDocument](PlanDocument.cs), [EntryPackage](EntryPackage.cs), [ScalarPlan](ScalarPlan.cs), [proofs](ScalarProof.md) and [model checks](../ModelChecks/). Identify what is explicit, derived, supplied by an enclosing schema or assumed by a backend. Separate what exists from proposed rules. Define a small typed profile before choosing an encoding.
2. **Build one end-to-end slice.** Have an independent producer and the existing Give path express equivalent behavior. Save, load, verify, analyze and run without the source frontend. Provide an actual readable listing and parser, and a compact encoding prototype for the same declared subset. Reuse existing verification. Reject unsupported constructs precisely. Preserve the supported Give schemas and their pins.
3. **Prove the round trip.** Compare normalized models after text → model → bytes → model → text and the reverse. Check deterministic re-encoding. Run checked and proof-guided paths against an independent oracle. Compare values, fault categories, required ordering and publication. Do not require one arbitrary order among independent events.
4. **Stress the boundary.** Test wrong widths, missing guards, stale roots, invalid predecessor joins, unexpected operations or versions, invalid references, truncation, duplicate definitions and excessive lengths. Reject before callbacks. Preserve unused and failing input tests. Add at least one model authored directly that exposes a limitation in the source language or one of the consumers.
5. **Measure and report.** Compare current JSON, readable text and prototype bytes on a tiny helper, a real domain example and a shared multi-entry workload. Show raw and equivalently compressed sizes, encode/decode and verification costs, allocation, edit locality and which checks or work changed. Record what would justify the extra format. No size goal licenses lost semantics.

### Existing evidence to reproduce

The first experiment used revision `c1597cc`. Use the fixtures in this checkout for repeatable tests. Keep generated packages and local observations outside the test inputs.

- Both modes agreed on 24 scenarios. A failing unused header had no effect on a quote of 105. When demanded it prevented publication. A denied request returned −1 without reading or publishing. Ten invalid model, access or binding cases were rejected.
- At the signed maximum plus five the checked entry runner reported overflow. Extracting the bare arithmetic body and compiling the individual slots with the [legacy PlanWasm emitter](../PlanWasm/) yielded −2147483644. The latter is documented wrapping arithmetic. These are different contracts. Preserve that distinction, including when extracting a reusable body. Specify an unambiguous operation or require its enclosing semantic profile. Never silently reinterpret one as the other. Check new numeric emitters separately.

## Integration and feedback

The persistent lead owns integration. Delegate isolated model work where available while the preview continues. Keep the computation assembly independent of the Give frontend and runtime. Avoid conflicting edits with the ongoing numeric backend work. A prototype can live in a separate experiment. No new permanent wire standard, source keyword or breaking migration is approved by this brief.

Acknowledge the assignment to 00 with the owner and first test. Report a first round trip, then the measured trade-offs and any semantic discrepancy. Bring back a runnable example, readable listing, artifact, conformance results, reproduction commands and decisions needing direction. Link the work from the progress ledger. Keep this brief as the shared direction and record evolving results separately.
