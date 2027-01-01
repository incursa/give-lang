# ADR 0004. Separate types, validation, constants and proof

**Accepted.** [Origin and alternatives](../design/001-architecture.md)

## Decision

Each mechanism answers a different question. Keep the evidence for its answer.

| Mechanism | Establishes | Does not establish |
| --- | --- | --- |
| Binding and type checking | A well-formed operation with compatible inputs and accessible declarations | Every runtime value satisfies a predicate |
| Constructor or precondition | A required predicate holds for this use, or evaluation fails | A universal law about the owner |
| Required build evaluation | The complete checked value for declared closed inputs | A fact for other inputs or permission to run host code |
| Verified theorem | A conclusion under explicit premises in the checker's vocabulary | Permission to change effects, guards, budgets or failures |
| Translation check | A stated relation between particular versions or transformations | Whole-compiler correctness |
| Differential test | Agreement on the observed inputs and paths | A proof for the entire domain |

Use ordinary pure Give logic for constants. Retain checked intermediate arithmetic,
selected branches, constructor checks and complete initialization. Track dependencies,
cycles, diagnostics and budgets. A changed pure dependency invalidates affected
build results. A failed required initializer produces no usable constant. A runtime
expression with a possible fault cannot be made mandatory merely because it is pure.

Treat the theorem, its derivation and a proposed rewrite separately. Verify
hypotheses at the exact use, including owner, version, range and guard. A suggestive
name, hash, trusted package or successful test cannot justify removing a check.
If proof is unavailable, retain ordinary checked behavior. Reject invalid required
evidence explicitly.

## Why this matters

For signed contributions `1, -1, 2147483647` the left-to-right total fits. Adding
the first and last contributions first overflows. Matching the mathematical sum
cannot justify a parallel reduction. Prove intermediate bounds or keep the original
order. A change to the implementation, selected inputs or arithmetic contract can
invalidate a previously valid argument.

[Required constants](../../Experiments/DeveloperPreview/Language.md#required-constants) · [Theorem checks](../../Experiments/LibraryProofChecks/README.md) · [Independent translations](../../Experiments/TranslationChecks/README.md) · Signed grouping (`Experiments/TranslationChecks/Grouped/README.md`) · Progress checks (`Experiments/TranslationChecks/Progress/README.md`)
