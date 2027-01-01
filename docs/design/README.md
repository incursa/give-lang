# Give design notes

[Roadmap](../../ROADMAP.md) · [North star](../north-star.md) · [Decision register](../decisions/README.md) · [Composition requirements](../specs/composition.md) · [Execution requirements](../specs/execution.md)

Start here to change a rule. The [source reference](../../Experiments/DeveloperPreview/Language.md)
describes what authors can write today. A design note compares options. An
architecture decision record (ADR) records a settled choice. A test records
evidence for a specific implementation. These have different lifetimes.

## Notes by question

| Question | Note | Current disposition |
| --- | --- | --- |
| What belongs to the language, model, target or runtime? | [001. Architecture](001-architecture.md) | Adopted. See the decision register |
| What can consume a value of type `T`? | [002. Composition](002-composition.md) | Adopted. Bind each operation against its input types. Coverage across depths remains open |
| Should a method observe an unused field? | [003. Receivers](003-receivers.md) | Exploring. A change affects observable failures |
| When can CPU and GPU work share a request? | [004. Hardware placement](004-hardware-placement.md) | Exploring. Separate legality and runtime choice |
| When can the compiler build itself? | [005. Bootstrap](005-bootstrap.md) | Ready to Spec. Start with comparable declarations |
| How long can a pure result be reused? | [006. Reuse](006-reuse.md) | Exploring. Snapshot lifetimes and concurrent demand |
| What is portable across targets and developer tools? | [007. Delivery](007-delivery.md) | Exploring. Compare the same project |
| What happened to the direct C path? | [008. Direct C](008-direct-c.md) | Parked. Preserve the implementation |
| How can tools build Give programs and share binding decisions? | [009. Syntax and semantic model](009-frontend.md) | Adopted. P0 implementation and acceptance work remain |
| Can Give generate its own nodes, factories, visitors and rewriters? | [010. Syntax generation](010-syntax-generation.md) | Ready to Spec. Isolated experiment with a recorded seed |
| What should a Give application know about its devices? | [011. Portable BCL](011-portable-bcl.md) | Exploring. Compare Console hosts and apply the same checks to other system resources |

## Add or change a note

Copy the [template](_template.md) to `NNN-short-title.md`. Use the next unused
three-digit number and a lowercase hyphenated title. Declare exactly one status
on the first non-empty line under `## Status`. Use stable links and retain a
superseded decision's original rationale.

- **Idea** captures a new direction, which can also start in
  [Ideas & Explorations](../../ROADMAP.md#ideas--explorations).
- **Exploring** compares options and trade-offs.
- **Ready to Spec** means the preferred direction and acceptance criteria are clear.
- **Adopted** means maintainers settled the decision. Link to the ADR.
- **Parked** means maintainers dropped or deferred the direction. Record why.

A small implementation choice that preserves all contracts needs no new ADR.
For a new direction, link the affected inventory IDs and a concrete example.
Mark unconfirmed roadmap items `[confirm]`. Compare with the existing behavior
and record the consequence for old programs, modules, hosts and targets.

Consult the Give architecture and roadmap maintainer directly **before** adopting
a departure. Include the current rule, the smallest example, options, trade-offs,
a recommended choice and the test that could disprove it. Continue compatible
work while the question is open. Record the resolution, update the [roadmap](../../ROADMAP.md)
and link to the resulting spec, tests and code. Keep internal discussions out
of the published record.
