# Give scalability and linking

This is the implementation brief for the scalability thread. The [language queue](LANGUAGE_DESIGN.md#seven-language-priorities) continues independently. The [limits audit](Experiments/LanguageBreadth/Limits.md) and [replay](Experiments/LanguageBreadth/limits.py) at `1851658` establish the starting point. The [source reference](Experiments/DeveloperPreview/Language.md) describes what works today.

**A large, finite program should compile on a sufficiently capable machine.** Preserve the program's behavior when a proof runs out of time, a helper becomes large or an application gains another independent entry point. Keep explicit resource controls for compilers, readers and hosts. Explain real target limits to the programmer.

## What survives linking

Give excludes runtime reflection. No runtime operation enumerates arbitrary program declarations or invokes a private method discovered by name. Keep source navigation, debugging, offline model inspection and declared host bindings. A host may dispatch an input name through an explicit table of exported routes. The table defines its possible targets.

Access determines which references are legal. Export determines which contracts a particular artifact must preserve. The following rules guide implementation.

| Boundary | Decision |
|---|---|
| Local binding | Lexical scope. An unused pure binding can disappear. A mandatory write whose return value is ignored must still run. |
| `private` | Restrict members to their declaring type. Preserve the existing private namespace scope for top-level declarations. Moving code between files in the same scope keeps its meaning. |
| `internal` | Accessible in the same compilation package. Matching namespace text across independently built packages grants no access. |
| `public` | Accessible to importers within the visibility of the enclosing type. Reject signatures exposing inaccessible types. |
| Library artifact | Retain every advertised export, its public type and contract information, and all implementations and private dependencies required by that contract. A library may have no callers yet. |
| Final application | Start from its designated entry points, explicit re-exports, callbacks and required completion roots. Importing a library alone does not re-export its entire public API. |

The [checkout example](examples/access/README.md) exercises all three access levels. Unmarked operations inherit the visibility of their enclosing type. Fields follow the record as a whole until construction, projection, update and serialization support a consistent field rule. Existing eligible public application functions remain service entries by default. Repeated `--entry Qualified.Name` options select a smaller set. Source modules retain their public contracts and exact pins. No new export keyword is required.

### Before emitting a model

1. Collect declarations, resolve names, type-check bodies and check access across the source, including unreachable code. Keep errors for bad types, invalid contracts, illegal captures and malformed input models. Separate output expansion limits from source validity.
2. Walk backwards from each export and required completion. Follow operands, serial predecessors, guards, validators, resource ordering, captures, loop state and failure or cancellation handling. Keep all feasible branches and dispatch implementations. When uncertain, retain the dependency. Shared definitions must preserve distinct invocations.
3. Remove unreachable bodies, unused pure locals, dead constructions and unnecessary projections before charging expansion costs. A mere reference to a value need not force its evaluation. A demanded validator or ordered operation can keep an otherwise unused value alive. Preserve whole-value validation, layout, field order and ownership at public boundaries.
4. Emit and revalidate the smaller model. Verify equivalent values, faults, order and host observations in checked and proof-guided execution. Inspect the artifact as well as execution traces. An unused body that never runs but still occupies the artifact fails the removal test.

Source archives, debug maps and module pins may deliberately retain original source or identity. Test executable contents separately. Validate external artifacts before trusting any omission or summary. Preserve existing readers and the meaning of earlier signed plans.

### First acceptance case

Use the [nine-line example](Experiments/LanguageBreadth/Limits.md#a-small-reproducible-failure). Replace only the body of `main` with `return n;`. At the baseline even that edit produces MS5111 because the compiler charges an unreachable helper for expansion.

| Edit | Required observation |
|---|---|
| Return the parameter and keep R0 through R6 private | Compile an identity entry. No helper bodies, calls or values from those helpers survive. Compare with a source containing only the identity entry. |
| Assign R6 to a local that nobody consumes | Same result for a pure, lazy call. Inspect the surviving instructions and trace. |
| Restore the call to R6 | Reuse the definitions and return 960 at input 4. Check values, signed overflow and distinct argument paths. |
| Export R6 independently | Preserve it and its dependencies even when main ignores it. Exercise each route independently. |
| Introduce a type error in an unused helper | Report its real source location. A successful reachability analysis cannot excuse invalid source. |
| Add a demanded contract, ordered write or serial failure | Preserve the observable obligation, including earlier output on a later failure. Also test an unselected branch and a read with no consumer. |
| Change visibility or move a declaration between packages | Compiler, completion, navigation and package verification agree on accessible names. Test a private dependency needed by a public method. |

[Selection and retained-call checks](Experiments/ScaleChecks/README.md) compare the first two recommendations with the source budgets, artifact readers and executable behavior. These checks also cover the original layout used by existing bundles.

## Seven scalability recommendations

| Order | Work | Evidence that it helps |
|---|---|---|
| S1 | Reuse computations across standalone and service compilation. Start with the reachability rules above. | Identity, active and separately exported R6 cases. The 43-fee program compiles without repeated expansion. Changing an unreachable helper cannot invalidate unrelated executable bodies. |
| S2 | Support large individual bodies using a scalable representation or verified splitting. | Cross 255, 256 and 257 activities, then thousands. Check sharing across branches, short circuiting, overflow, failure order and cancellation. Review stack allocation and all consumer assumptions before increasing sizes. |
| S3 | Keep structured data and project fields on demand. | Cross 64 leaves and 16 levels. A one-field read stays small as unrelated fields grow. Validate invalid children and required contracts, retained values, scoped views and whole-record publication. |
| S4 | Scale packages, imports and incremental linking by dependency. | Cross 64 files, 1,024 declarations and 64 retained bodies in a chain. Preserve nominal identities and distinguish cycles from depth. Rebuild only affected summaries, compare with a clean build and exercise independent service roots. |
| S5 | Align representational capacity across model tools. | Round-trip 4,096 and 4,097 activities, then a large application through supported JSON, readable and compact profiles. Compare canonical contents and execution. Identify unsupported operations separately from size. |
| S6 | Separate proof effort, compiler resources, input validation and runtime policy. | Exhaust each budget independently. Proof exhaustion retains checks. Resource refusal reports phase, observed quantity, units, applicable setting or target constraint and avoids a partial artifact. Verify a larger permitted build and unchanged behavior on retry. |
| S7 | Maintain large adversarial source and direct-model tests. Start fixtures alongside S1. | Keep the small reproductions, tariff growth cases and independent model tests below. Record observed limits, success and rejection causes. Retire historical rejection expectations as capabilities grow. |

### Resource policy

Use the actual cost where possible. A compiler can spend more memory or time on a large project. Allow explicit settings for expensive compilation and analysis. Keep conservative reader limits for untrusted documents, validate sizes before allocation and distinguish wire bytes, decoded units, live memory and work actually performed. A serialized JSON cap must not silently define a language rule.

If a proof cannot finish, stop proving and keep the runtime checks. Where the host controls execution, support cancellation and explicit quotas. Charge a loop only for iterations it admits. An early exit must leave the suffix untouched. Give cannot guarantee memory availability or intercept every allocation failure in CIL or other host runtimes. Describe that boundary honestly. Test small imposed limits safely instead of exhausting the machine.

### Large adversarial tests

The [large-port replay](Experiments/LanguageBreadth/large_ports.py) exercises the three tariff tiers. Build Library and RequestHost using [the audit commands](Experiments/LanguageBreadth/Limits.md), then run `python3 -B Experiments/LanguageBreadth/large_ports.py --through 1000000`. It checks each disjoint group against an independent result oracle and reports the combined package separately. Add `--require-whole` to require a single package at every tier. Keep the large replay separate from ordinary release checks.

- Generate meaningful **100,000, 500,000 and 1,000,000 line** programs in increasing tiers. Use the [tariff generator](Benchmarks/Preview/Project/generate.py) as one family. Include independent endpoint sets, shared helpers, wide schemas and deeply layered calls. Vary one axis at a time. Record actual counts, including files, declarations, dependencies, live bodies, largest body, total activities and encoded bytes.
- Author equivalent models directly so a parser limit cannot hide a model limit. Include many unreachable bodies, many uses of one body, live and dead branches, long chains, large valid graphs and malformed edges. Verify a small independent result oracle, callback counts, active failures and dormant faults.
- Compare clean and incremental builds after adding a private unused helper, a used helper, an unrelated public route and a changed validator. Preserve source diagnostics and export semantics. Reopening an old pinned artifact must still work.
- Keep a small deterministic set in ordinary checks. Run large tiers separately with explicit resource budgets, temporary output, cancellation, cleanup and a reproducible generator seed where applicable. Report blocked tiers and their first failed phase. Do not count padded source or unrelated file copies as a successful large application.

## Coordination

The scalability thread works from isolated snapshots and sends verified patches and replay commands to the language implementation owner. The language thread owns the live compiler, scope syntax, editor and integration. Coordinate shared files before changing them. Record the base revision, case, observed result, compatibility implications and next action at each milestone. The coordinator reviews semantic questions and reports progress. Performance measurements remain regression evidence while the language work continues.
