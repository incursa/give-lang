# Build the Give compiler in Give

## Status

Ready to Spec

## Problem

A compiler is a demanding client of collections, spans, names, generic types,
diagnostics and large loops. A successful comparison against an existing parser
alone cannot tell us who made the binding and code generation decisions.

## Direction and trade-offs

An independent [syntax generator written in Give](010-syntax-generation.md)
can start with a fixed description and a hand-written consumer. It can
exercise the language before the full frontend is ready. Keep generation,
parsing, binding and rebuilding the compiler as separate evidence.

Use the [reference compiler](../../Compiler/) to bootstrap. Keep the checkout
fixture (`Experiments/SelfHosting/README.md`) stable for general regressions.
The self-hosting effort owns the evolving frontend and adoption of new APIs.
A parallel comparison costs more than switching immediately but retains an
independent source of expected behavior. Attribute each stage to the actual
implementation, including any adapter or fallback.

## Graduation criteria

1. Compare tokens, trivia, recovered syntax, diagnostic order and UTF-16 spans.
   Include malformed edits and equal offsets in different files. Supply the
   same imports and generic context. Count unsupported inputs separately.
2. Compare declaration identity, signature, visibility, inferred substitutions,
   effects and types across editable and pinned dependencies. Change only the
   candidate syntax tree and require its consumer to observe the change.
3. Compare constant evaluation, failed validators, specialized plans and
   executable observations. A reference binder consuming two trees establishes
   parser evidence only. Check module versions before comparing bytes.
4. Starting from a recorded seed, have the Give implementation compile its
   next version, then have that version rebuild itself from the same sources.
   Compare artifacts or explain every nondeterministic difference. Both
   generations must pass the independent conformance corpus.
5. Account for remaining host logic and toolchain requirements. A compiler
   emitting CIL satisfies the target choice. A host still making semantic
   or lowering decisions leaves that part of the bootstrap open.

## Open questions

Which signature table is complete enough to replace first? Can both generations
handle the largest real sources under a declared memory budget? Which remaining
workarounds expose language gaps on a second application (`examples/collections/buckets/README.md`)?
