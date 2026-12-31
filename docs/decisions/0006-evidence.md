# ADR 0006. Use real applications as independent design checks

**Accepted direction.** [Origin](../design/001-architecture.md)

## Decision

Give should own the algorithm, including input traversal, buffer operations,
reduction, error handling and checksums. A host can supply an explicit service,
perform deployment or measure a call. Report host contributions precisely.
Preserve C# as a consumer, reference implementation and development tool.

**Write Give in Give.** The independent frontend owns the evolving lexer, parser
and binder. The checkout keeps a stable integration fixture. Exercise ordinary
collections, typed interfaces, source spans and bounded control flow. Start
with differential checks and preserve every unexplained mismatch. A successful
parse or a plan produced by a C# binder is different from a compiler that rebuilds
itself. See [bootstrap criteria](../design/005-bootstrap.md).

**Compare against Blood and Rust.** Treat claims as questions to reproduce. Use
the same algorithm, input, required work, arithmetic, allocation boundary and
output checks when isolating code generation. Run a second comparison allowing
idiomatic demand, reuse and scheduling. Report the two separately. Distinguish
stock Give from experimental lowering, host-assisted ports and partial kernels.
A matching checksum is necessary and can still miss incorrect intermediate work.

**Use another domain.** Exercise the same capability in at least one unrelated
consumer. A typed parser stack and a parcel desk test storage. A token with
trivia and a ticket with notes test module boundaries. An inventory and a
packet reader challenge different failure and lifetime rules. Keep these
applications out of compiler policy.

## Consequences

Publish the model and input identity, machine and toolchain, target, worker
policy, measurement boundary, correctness evidence, sample distribution and
limitations with a comparison. Separate cold startup, warm work, end-to-end
time, memory and work avoided. Include losses and unavailable targets. An
optimization proposal needs a reproducer and a counterexample before promotion.

Frontend fixture (`Experiments/SelfHosting/README.md`) · Tickets (`examples/collections/buckets/README.md`) · Bitset (`examples/bitset/README.md`) · [Research log](../../GIVE_ROADMAP.md) · [Measurement protocol](../../Experiments/DeveloperPreview/Matrix.md#performance-protocol)
