# Give as a language and a portable computation

## Status

Adopted

## Problem

A change as small as moving an expression into a library can expose an accidental
barrier. An executable that silently changes its toolchain when a programmer adds
a write has a similar problem. Both let implementation choices leak into the
programming model.

## Decision history

The early graph experiments compared whole-call waiting with independently ready
outputs. The [ordering regression](../../Experiments/SpecAttest/README.md)
showed why removing a wait also requires a separate proof of permission.
[Application trials](../../Experiments/Computation/LanguageCoverage.md) exposed
cases where a field, helper and method could have different costs and failures.
Hardware trials showed that the best placement depends on input size and work.

These observations led to the following settled choices. Each record states the
boundary, rationale, consequences and evidence. Adoption applies to the rule.
It does not certify every current implementation.

- [0001. Two compilation stages and developer-selected targets](../decisions/0001-compilation.md)
- [0002. Type-directed composition](../decisions/0002-values.md)
- [0003. Independent readiness, permission and execution order](../decisions/0003-execution.md)
- [0004. Validation, compile-time evaluation and proof](../decisions/0004-verification.md)
- [0005. Automatic placement within a deployment](../decisions/0005-placement.md)
- [0006. Self-hosting and independent application evidence](../decisions/0006-evidence.md)
- [0007. First-class syntax trees and shared semantic analysis](../decisions/0007-frontend.md)

## Consequences

An implementation may change the physical plan without changing the source
contract. An unresolved semantic question must stay visible in a separate note.
The [decision register](../decisions/README.md) maps existing research to those
decisions and questions.
