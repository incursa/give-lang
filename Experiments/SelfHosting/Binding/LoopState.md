# Wide loop returns

Areas A, B and C and the Give engineering manager can review this under [ADR 0002, compilation scale](../../../docs/decisions/0002-values.md#compilation-scale).
[ADR 0007](../../../docs/decisions/0007-frontend.md) keeps source facts
independent of lowering. [ADR 0006](../../../docs/decisions/0006-evidence.md)
requires separate attribution for the reference and self-hosting paths.

Can lowering keep an early return's value separate from the fields needed
by the next iteration, while preserving the existing verified model?

## Historical reproducer

The separate 64-field check described below has been removed. The model
still checks the operand count and the activity budget of each plan.
Use the [array loop checks](../../ArrayLoopChecks/README.md) for width
regressions and measure retained plan size separately.

Parse this source with `SyntaxTree.ParseGiveText`, then call
`DataCompiler.BindGive`. For the scoped path prepend `namespace Readings;`
and a newline, change `int main` to `public int main`, and pass the parsed
tree to `GiveCompilation`.

```give
record Block { int a; int b; int c; int d; int e; int f; int g; int h; }
record Page { Block a; Block b; Block c; Block d; Block e; Block f; Block g; Block h; }

Page First(Page[] pages, Page fallback) {
    var last = fallback.a;
    for (var i = 0; i < Count(pages); i++) {
        if (pages[i].a.a > last.a) { return pages[i]; }
        last = pages[i].a;
    }
    return fallback;
}

int main(int n) {
    var r = Block(n,0,0,0,0,0,0,0);
    var page = Page(r,r,r,r,r,r,r,r);
    var previous = Block(0,0,0,0,0,0,0,0);
    var fallback = Page(previous,r,r,r,r,r,r,r);
    return First(Append(Append(Page[](),fallback),page),fallback).a.a;
}
```

The expected result is `n` when positive and zero otherwise. Both trees
parse cleanly. Both bindings originally reported `GV2044` on `for` with
74 fields required and 64 available. The [loop lowering](../../../Compiler/DataCompiler.BlockLoops.cs)
combines eight fields of `last`, 64 fields of the returned page and two
control fields. The [model reader](../../Computation/Iteration.cs) previously limited
one state to 64. No page is needed by a later iteration.

For a positive control, initialize `var found = -1;` before the loop,
replace `return pages[i];` with `found = i; break;` and insert
`if (found >= 0) { return pages[found]; }` before `return fallback;`.
Both paths accept this form. It relies on an immutable array and a pure
projection. Moving an arbitrary return expression after a loop could change
its inputs or perform an effect twice.

## Historical options and recommendation

* Keep the existing limit and use small phase results where they reflect
  the algorithm. [BindSignatures](Binder.gv) takes this approach. Its
  failures carry diagnostics and no partial type table. The caller
  constructs the failure result after the signature pass.
* Prefer a compiler change that tracks which fields are live on each exit.
  Use a retained continuation or a projection from immutable inputs when
  it preserves evaluation order, guards, ownership and completion. Verify
  each resulting body with the existing reader. This keeps old artifacts
  readable and requires no source changes.
* If a general solution needs a separate return channel in the model,
  review versioning, reader compatibility and all execution backends first.
  Increasing the field constant moves the failure to the next wider result.

## Acceptance checks

1. Exercise 64, 65 and 74 state fields. For 64 replace the last two blocks
   of `Page` with six distinct integer fields and update both constructors
   with six zeros. Add one integer and one zero for 65. The reference
   standalone path accepts 64. The scoped 64-field control independently
   reports `MS5299` for a 509-activity loop plan with a budget of 256.
   Neither 65-field path should report `GV2044` for width. Check both representation limits.
2. Compare both forms with no iterations, no match, a first match and a
   later match. Require equal values, diagnostics and ordered observations
   on the checked and prepared paths, then across CIL, Native AOT and
   WebAssembly where supported. Verify existing artifacts and rejection of
   invalid models. Preserve source spans and cancellation.
3. Run the [binding controls](README.md#run-from-the-repository-root).
   Inspect actual `BlockState` input counts. A late invalid signature must
   identify its file and span and publish no partial facts.

## Separate continuation verifier failure

For the historical reproducer, use the binding sources at `41f7403`.
In `CheckBody`, replace `return FinishBody(state);`
with the body of `FinishBody`, substitute the incoming `calls` for each
empty `CallBinding[]()` in those three failure branches, and remove the
unused helper. Run the binding controls. On the reference path
`GivePackage.BindComponent` fails during [entry verification](../../Computation/EntryRegistry.cs)
with `Invalid operation 'Parameter' at Frontend.Binding.CheckBody.Continuation.P0 slot 5.`
This happens before any candidate input runs. The caller can keep the
previous table and publish only successful results. Check both equivalent
forms against the same call facts and diagnostics before changing lowering
or the verifier.

[CheckBody](BinderBodies.gv) can store a resolved use as a symbol index
and its instantiated types. The caller expands successful uses to full
call identities against the immutable project table. This keeps previous
bodies' calls and the publication step outside the expression loop.
Check explicit and inferred substitutions and source sites on both the
whole-project and the staged paths.
