# Library proofs for computational model rewrites

The [working example and checker guide](../LibraryProofChecks/README.md) reproduces this decision using ordinary generic predicates, inferred Give proofs and an independent JavaScript producer. The [reloaded artifact check](README.md#independently-checking-a-read-replacement) tests the resulting execution model separately.

## Decision

A library can supply reusable knowledge about operations in the computational model. Its author states a theorem, supplies checkable evidence and suggests a direction for rewriting. The independent checker decides whether the evidence establishes the claim. The optimizer decides whether applying a proved rule is worthwhile. Programs using the library need no proof annotations.

The first acceptance case is the [FastId decoder](../../examples/fastid/frozen/Alphabet.gv) built with the [collections library](../../examples/collections/FrozenDictionary.gv). The target is **216 bytes of stored columns for the selected Digit entry**, including the column header. Measure the executable model, proof evidence and total serialized sizes separately. See the [scorecard](../../GENERICS_PROGRESS.md) for implementation status and [baseline controls](../FastId/specialize.md) for the two libraries.

## What the library supplies

Keep three artifacts conceptually distinct, even when packaged together.

1. **Theorem.** State the typed operations, quantified variables, assumptions and conclusion. For the first rule, reading a valid position of a frozen integer sequence that contains its own indices returns the index.
2. **Proof.** Derive the conclusion from checked model semantics and explicit premises. Library authors may compose previously checked lemmas. A library name, source comment, signed digest or successful sample cannot establish a premise.
3. **Rewrite.** Suggest replacing the read with its existing index producer under the same demand conditions. Other uses of the sequence may still need the data. Independently check each transformed artifact.

The library must contribute actual evidence or a checkable derivation. A marker that enables an implementation-specific compiler shortcut would fail this design. Keep evidence declarative and bounded. Loading a proof grants no host capabilities and executes no plug-in. Resolve typed operations by their semantics and versions. Never assume that an overloaded operator or user method has a law merely because its spelling matches.

## First rule and proof obligations

The following is mathematical notation. It proposes no Give syntax.

~~~text
A is a closed, validated, immutable int column of length n.
For every j in [0, n), decode(A, j) = j.
On every path demanding this read, the computed index i is in [0, n).

Therefore ColumnGet.int(A, i) = i on those paths.
~~~

The value argument is substitution of i for j. Two separate checks make it useful in a compiler.

* **Table evidence.** Check the exact type, encoding, extent and all cells of the immutable input. A finite scan can prove the identity premise for that column. Validate once per distinct immutable input within the proof budget. A zero-length column has no legal read.
* **Use-site evidence.** Derive the index bounds from the calling context and the guards of this read. Follow all reachable calls, including loop steps, shared helpers and other selected entries. Keep a shared body general if facts disagree, or specialize a separate copy with verified callers.

Preserve index evaluation, sharing, fault order, validation, earlier obligations and any observable effects. A failing producer is different from an already materialized constant. The rule cannot suppress a bounds failure or turn a dormant producer into demanded work. After rewriting, remove data only if no remaining observation needs it. Retain any other reference that publishes or enumerates those values.

## Applying the rule to FastId

The [encoder](../../examples/fastid/dictionary/Encoding.gv) determines the positions. Both baseline specialized models have SHA-256 `ff33dbc0987507117eee4c9f143d0e3b348e0e0e645352be61da927164c51405`. The observations below describe this fixture only. No digest, length, entry name or alphabet belongs in a compiler rule.

| Stored column | Baseline contents | Encoded bytes | Target |
| --- | --- | ---: | --- |
| Values | 32 integers, exactly 0 through 31 in order | 172 | Eliminate if unobserved |
| Offsets | 43 integers, each of 1 through 32 once and eleven zeros | 216 | Retain byte-for-byte |

Outside the character range the lookup returns a miss without accessing an offset. Inside it, subtracting one from the stored offset gives a row in `[-1, 31]`. The negative row selects the fallback. Only rows in `[0, 31]` reach the values read. The theorem applies there. The eleven zero cells include three character codes remapped by the caller before lookup, leaving eight reachable in-range gaps. Keep aliases and fallback semantics intact. The proof only needs to replace the successful read. No assumption about the fallback value is required.

## Validation and failure policy

* Compare the same sources and pinned inputs with and without the library proof. Preserve the 388-byte baseline without it. For the proved decoder expect the unchanged 216-byte offsets, no values payload and no substitute copy elsewhere. Retain both models and their hashes. Use the [independent translation checker](README.md) on reloaded artifacts, including all Unicode scalar inputs to Digit. Keep sample replay and C# comparison results separate from proof.
* Exercise an unrelated library consumer with different sizes and names. Change a value while keeping the length fixed. Redirect a valid offset to another row, then make it exceed the length. The former can remain eligible after fresh checking. The latter must preserve the checked failure. Include mixed callers, dormant faults, earlier failures, an empty column and an additional export that needs the original values.
* Bind evidence to the semantics, inputs, selected roots and assumptions it actually uses. Reject tampered evidence, stale dependencies and circular derivations. Revalidate changed applications of reusable theorems. A missing premise, unsupported operation or exhausted budget leaves the prior computation in place for this rewrite. Surface concrete contradictions as defects and retain reproducible witnesses.
* Require the same observable behavior under the declared [translation contract](README.md#what-a-proof-covers). State work and call metering separately. An eliminated read can reduce logical byte charges. If exact quota behavior is required, preserve those charges or decline the rule.
* Use deterministic rule selection and bounded search. A reversible mathematical identity supplies no reason to rewrite indefinitely. Keep proofs outside runtime execution. A proof for this model transformation makes no independent claim about a native backend, timing or parallel schedule.

## Beyond columns

Apply the same distinction between theorem, proof and application to arithmetic, encodings and domain libraries. Checked integer addition of zero preserves the demanded operand. Cancelling an addition followed by subtraction also needs evidence that the intermediate addition succeeds. Replacing a multiplication by zero with a literal can hide a demanded failure. A rule over mathematical values alone cannot settle these questions.
