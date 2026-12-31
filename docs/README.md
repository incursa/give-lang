# Give architecture and product direction

Start with the [north star](north-star.md) and [current roadmap](../ROADMAP.md).
The [decision register](decisions/README.md) connects accepted decisions,
open questions and the language inventory. The [design notes](design/README.md)
explain the options and evidence behind them.

For a handoff, use the [work areas, dependencies and assignment brief](work/README.md).

## Working on the compiler

Give source or a constructed tree goes through one semantic analysis into
a verified computational model. That model can be compiled independently
to CIL, Native AOT via CIL or WebAssembly. The runtime can exploit CPU
intrinsics and eligible GPU work within the selected deployment.

| Question | Start here |
| --- | --- |
| What does the frontend promise? | [Syntax and semantic model](decisions/0007-frontend.md) · [Construction and editing tests](specs/frontend.md) |
| What did we learn from Roslyn? | [Implementation and measurements](research/roslyn.md) · [Syntax generation in Give](design/010-syntax-generation.md) |
| Where does composition break down? | [Compiler audit](specs/semantic-audit.md) · [22 paired programs](specs/semantic-probes.md) · [Composition checks](specs/composition.md) |
| Which work can be skipped, reused or overlapped? | [Execution order](decisions/0003-execution.md) · [Verification](decisions/0004-verification.md) · [Placement](decisions/0005-placement.md) |
| What should a target or host preserve? | [Compilation](decisions/0001-compilation.md) · [Execution checks](specs/execution.md) |
| How do we know the language can support its own compiler? | [Bootstrap plan](design/005-bootstrap.md) · [Independent evidence](decisions/0006-evidence.md) |

## Reading the evidence

An accepted rule describes the intended behavior. A test specification
states what to verify. Results in the audit and research notes refer to
the builds they name. Some development examples and implementation paths
are ahead of the published compiler. Those paths are listed as code where
the corresponding file or section is still pending publication.

Use the [language reference](../Experiments/DeveloperPreview/Language.md)
for usage and the [change instructions](../AGENTS.md) when proposing a
different rule. Keep new evidence separate from an architecture decision.
