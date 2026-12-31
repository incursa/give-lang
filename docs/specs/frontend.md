# Syntax tree and semantic model requirements

[ADR 0007](../decisions/0007-frontend.md) · [Design](../design/009-frontend.md) · [Compiler audit](semantic-audit.md) · [Composition](composition.md)

These are acceptance requirements. Record what passes on each path.
A successful text round trip alone leaves constructed trees untested.

## First delivery

Use the same small application for two pieces of work. Expose a complete
constructed document to the ordinary binder. Make the result of a resolved
member call available to generic inference and the editor.

```give
namespace Demo;

record Foo {
    int value;
    operation int Get() { return self.value + 1; }
}

private T Id<T>(T x) { return x; }

public int main(int n) {
    return Id(Foo(n).Get());
}
```

1. Parse this source. Independently construct the document with node and
   token builders, including its namespace and visibility. Supply references
   and project options separately. The builder gets no source buffer, saved
   offsets, resolved symbols or precomputed type answers.
2. Submit both trees to the same compilation service. For the constructed
   input, disable text parsing of that document and require binding to
   succeed. Record the selected `Foo.Get`, its `int` result, `Id<int>`
   and the source occurrence for the argument. Compare the explicit
   `Id<int>(Foo(n).Get())` and the field control `Id(Foo(n).value)`.
3. Lower, verify, reopen and run both models. For input `7` expect `8`
   from the method and `7` from the field. Repeat checked and prepared.
   Replace only the literal `1` with `2` in the constructed tree. The new
   compilation must return `9`. The original must still return `8`.
4. Print the changed tree, parse that output in a separate check and
   obtain `9` again. Verify positions against the actual printed document.
   A compiler that silently rereads the old source fails step 3 even if
   the printer passes step 4.
5. Change `Get` to a missing member and check its diagnostic at the use.
   Try `Id<int>(false)` and a malformed constructed node. Reject each at
   the appropriate boundary. No invalid program may produce an executable
   model. Compare the same cases through an unrelated library caller.

This first delivery addresses the producer case in the [audit](semantic-audit.md).
The remaining P0 cases stay open until their own checks pass.

## Construction and printing

For FE02, supply a tree with these child relationships and no explicit
parenthesis tokens. The high-level builder must preserve the requested
grouping. Check the direct tree without parsing text. Separately print it,
parse the result and compare resolved operations, diagnostics and outcomes.
Verify grouping tokens, trivia and UTF-16 positions against the exposed text.
Extra safe parentheses are allowed for generated syntax. Preserve authored
parentheses exactly on untouched parsed syntax.

| Constructed relationship | One valid rendering | Required result | Control if grouping is lost |
| --- | --- | --- | --- |
| Multiply a sum by four | `(2 + 3) * 4` | 20 | 14 |
| Subtract a difference on the right | `9 - (4 - 1)` | 6 | 4 |
| Add a difference to the largest signed 32-bit integer | `2147483647 + (1 - 1)` | 2147483647 | Checked overflow at the first addition |

Also put a keyword beside an identifier that would join it when printed,
and place the same immutable child in two argument slots. Replace only one.
Check fresh and old occurrences independently. A raw factory may reject a
structurally impossible combination. It cannot quietly change the meaning
of an accepted input. See the [Roslyn controls](../research/roslyn.md#a-printable-tree-can-change-meaning).

## Incremental analysis

For FE05 and FE11, compare a known range edit, a full document replacement
and an unrelated fresh parse of the same final text. Change a literal in
one of 100 functions so the later functions move. Check answers and positions
even when no reuse was possible. Then keep the caller tree identical while
changing only the imported result type in `Id(Get())`. Check the inferred
type argument, conversion or diagnostic, undo and the earlier view. Change
the imported body without changing its signature and recheck a dependent
constant. Test a canceled request, concurrent readers and closing the project.
Record parser work, binding work, allocations and retained memory separately.
The [Roslyn measurements](../research/roslyn.md#allocation-observations)
are comparison methods. They set no acceptance threshold for Give.

## Acceptance matrix

| ID | Exercise | Required observation |
| --- | --- | --- |
| FE01 | Round-trip parsed source with imports, modifiers, comments, blank lines, mixed endings, a non-BMP character and incomplete syntax. Repair it. | Exact original text, token and trivia order, UTF-16 locations, missing tokens and recovery. Repair agrees with a fresh parse and leaves the old tree unchanged. |
| FE02 | Build, edit, print and compile the first example without an input file. Also construct `(a+b)*c` and `a+(b+c)`. | Direct compilation consumes the tree. Reparsing printed code preserves the intended operators and grouping, including under checked overflow. Reject incompatible child kinds and forged origin claims. |
| FE03 | Query the same invocation from checking, generic inference, hover and lowering. Move it into a member, contract, local function and lambda. | One resolved declaration, substitution, type, conversion and required obligations for each context. Capture, shadowing and access follow the actual scope. Asking a type question issues no host requests. |
| FE04 | Bind forward references in reversed file order. Query a consumer before a dependency settles, then supply the declaration. Exercise a legal cycle, an illegal cycle and unresolved overloads. | Pending answers are revisited. Results, ordered diagnostics and spans agree with a fresh completed compilation regardless of query order. Invalid or ambiguous references never become guessed successes. |
| FE05 | Use identical syntax under two different owners, scopes or generic substitutions. Change a signature, a constant dependency, a validator, an import and a pin independently. Undo each edit. | Invalidate affected facts, including dependants outside the edited file. Retain the earlier snapshot. Cold and incremental results agree. Cancellation never makes partial evidence authoritative. |
| FE06 | Run the same ordinary block in a function body, nested block, conditional, counted loop and `foreach`. Use a local, a helper and a grouped call to supply an array to `Count`. | Same expression, declaration and statement rules in each legal context. Verify zero visits, conditional demand, joins, early exits and loop-carried state. Reject out-of-scope reads, illegal transfers and unproved progress. |
| FE07 | Compare `Count(xs)`, `Count((xs))` and `(Count(xs))` as a cursor limit. Group the whole conditional of the [bounded call](semantic-audit.md). | Grouping alone preserves binding, progress evidence and demand. A changing limit, a shadowed operation and a nondecreasing call each need their own check. A valid argument type alone proves no loop invariant. |
| FE08 | Feed nested `Box<Pair<int,int>>`, arrays of records containing arrays and chains of calls and indexes into inferred and explicit helpers. Add and remove an unused local in an open body. | Match resolved type structure, owner and constraints recursively. Keep uncalled open bodies checked. Reject wrong owners and unsupported operations on unconstrained parameters. Cross the [old cutoffs](composition.md#source-size-and-representation) without source workarounds. |
| FE09 | Rename across editable files including captures, sibling scopes, identical spellings and a read-only dependency. Try a collision and an edit during preview. | Select by symbol identity, preview exact edits, rebind and compare all affected references. Preserve unrelated names, comments and literals. Reject unsafe, incomplete or stale edits without a partial rename. |
| FE10 | Debug repeated calls to the same helper, including an expanded call and a generated document. Change one source after binding. | Use the correct document, version, span and call occurrence. Withhold ambiguous or stale mappings. Removing optional source maps cannot change executable behavior. |
| FE11 | Compare reused versus fresh analysis after reordering queries, evicting cached information or canceling work. Count actual analysis and required constant evaluations. | Under identical conditions an unchanged, available result is reused. New evidence revisits the dependent questions. No speculative evaluation of a skipped fault or effect. Record time and retained memory separately from correctness. |
| FE12 | Feed a tree from an independent frontend to the same binder. Reload the resulting model without source. | Identify which frontend, binder and lowering ran. Compare the [bootstrap evidence](../design/005-bootstrap.md), source and pinned dependencies, and each [selected target](execution.md#target-selection) independently. No new target or mandatory syntax serialization. |

Keep the [22 paired programs](semantic-probes.md) in the regression set.
Retain negative tests for unsupported grammar, bad owners, real capability
limits and malformed saved models. A capability refusal belongs at the
boundary that imposes it. Distinguish an architecture decision from working
checkout, packaged and installed behavior.
