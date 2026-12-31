# Working on Give

## Roadmap, North Star, and Design Notes

Read the [roadmap](ROADMAP.md), [north star](docs/north-star.md), and relevant
[design notes](docs/design/) before scoping work. Ground changes in repository
facts. Capture new directions in `docs/design/` or `ROADMAP.md` and update
`ROADMAP.md` when items ship or priorities shift. Keep `docs/north-star.md`
concise and link to settled ADRs and specs. Write public-safe plain Markdown.
Mark unconfirmed bets with `[confirm]`. Never invent dates or commitments.

Follow the [roadmap and design standard](https://github.com/incursa/public-workflows/blob/d8a21d3b744a1d52c75d32fa52bc3c360bab4201/docs/roadmap-and-design-standard.md).
Use [ROADMAP.md](ROADMAP.md) for priorities and [GIVE_ROADMAP.md](GIVE_ROADMAP.md)
for the detailed research history.
Use the [work area map](docs/work/README.md) to identify the owner of a
shared interface and agree on the files and checks before parallel changes.

## Before changing architecture

1. Look up the affected rule in the [decision register](docs/decisions/README.md),
   [source reference](Experiments/DeveloperPreview/Language.md) and
   [current language inventory](Experiments/LanguageBreadth/Surface.md).
   Check the actual code, tests and compatibility profiles. Older research and
   measurement reports supply evidence. They cannot supersede an accepted rule.
2. Identify the affected layer. Source compiles to a verified computational
   model. The developer chooses CIL, Native AOT via that CIL or WebAssembly.
   Automatic scheduling, CPU intrinsics and device placement operate within
   that choice. Never silently change targets or reactivate direct C.
3. For frontend changes, follow [ADR 0007](docs/decisions/0007-frontend.md)
   and its [checks](docs/specs/frontend.md). Reuse the compilation's resolved
   facts across inference, lowering and tools. Test parsed and constructed
   programs as that boundary becomes available. Check the [grouping
   controls](docs/specs/frontend.md#construction-and-printing) for builders
   and printers. Keep the [generator pilot](docs/design/010-syntax-generation.md)
   independent until its output passes review.
   Check [composition](docs/specs/composition.md) and
   [execution](docs/specs/execution.md). For any type `T`, bind the next
   operation against the previous result's type and obligations. Never
   require a producer spelling, a temporary local or a special nesting
   depth. Test a user-defined type, an unrelated caller and a refusal.
   Keep [model and host limits](docs/decisions/0002-values.md#compilation-scale)
   out of the source grammar. Increasing a fixed cutoff alone leaves the
   same defect in a larger program.
4. **Consult the Give architecture and roadmap maintainer directly** before
   deciding a new architectural rule or departing from one. This includes
   changes to observable behavior, public types, model formats, authority,
   proof assumptions, supported targets or compatibility. Route the question
   to the designated architecture conversation, not a benchmark or feature
   discussion. If no direct route is available, ask the maintainer for a
   handoff. Silence does not decide the question. Continue independent work
   that respects the current contract.

For review, give the decision ID, the smallest example, expected and actual
behavior, affected consumers and targets, options, recommendation, compatibility
cost and tests. Keep private routing details outside public documentation.
Routine implementation within an accepted contract needs no extra approval.

## Evidence and handoff

- Keep implementation, self-hosting and comparison work distinct. The frontend
  owns its application. Performance work supplies reproducible comparisons.
  Architecture settles cross-cutting choices with the maintainer.
- Record a settled change in an ADR. Link it from its design note, update the
  register and roadmap, then connect the spec, tests, code and user guide.
  Identify any rule it replaces. Keep unresolved alternatives visible.
- State what was checked, on which path and which version. Distinguish a
  fixture, working checkout, packaged tool, installed extension and release.
  Do not infer correctness from a speedup or describe sampled tests as a proof.
- Run `python3 -IB Experiments/DeveloperPreview/links.py` and `git diff --check`
  for documentation changes. Run the [standard validator](https://github.com/incursa/public-workflows/blob/d8a21d3b744a1d52c75d32fa52bc3c360bab4201/scripts/validate_roadmap_design.py)
  with `--strict` against the repository root for roadmap and design changes.
  Follow the [conformance guide](Experiments/LanguageChecks/README.md) for
  the affected implementation. Coordinate build and measurement time, reuse
  current outputs and clean up only task-owned processes and files.
