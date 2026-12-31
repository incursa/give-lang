# Composable statements and lexical scope

This is the first implementation priority in the [language design](../../LANGUAGE_DESIGN.md). The rules below describe the target. The [source reference](../DeveloperPreview/Language.md) documents the shipped subset.

## Initializers

In [Give 101](Give101.md), `int copies = 5;` is a binding statement in the same locations as `var copies = 5;`. Bind the right side before introducing the new name. The annotation constrains the initializer and all future assignments. It does not force a dormant producer or create an extra computation when the types already agree. A counted loop starts with `var i = 0` or `int i = 0`. An inferred local function still uses `var`.

The [checked cases](../ExpressionChecks/TypedLocalChecks.cs) include early returns, nested blocks, loop state, lambda captures, nominal records, lifetime and validator checks. [Module and bundle tests](../ExpressionChecks/typed_locals.py) rebind annotations on import.

## One block rule

A statement block contains zero or more statements. A block is itself a statement. Function bodies, branch arms and loop bodies use this same construct. A bare block introduces a scope. Extra braces alone never force a computation, serialize independent work or create an effect. Expression braces in a conditional value, interpolation delimiters and declaration containers have their own meaning.

An `if` or `else` arm may use a single `return expression;`, `break;` or `continue;` without braces. The exit still needs a valid target. A loop body requires braces. The [assignment grammar](../DeveloperPreview/Language.md#blocks-and-assignment) includes standalone increment, decrement and compound assignment. Earlier snapshots keep their values.

```gv
namespace Orders;
public int main(int rows) {
    var total = 0;
    for (var row = 0; row < rows; row++) {
        var subtotal = 0;
        for (var column = 0; column < row + 1; column++) {
            { var unit = 5; subtotal = subtotal + unit; }
        }
        if (subtotal == 5) { continue; }
        total = total + subtotal;
    }
    return total;
}
```

The target results for zero, one, two and three rows are 0, 0, 10 and 25. Each row has a fresh subtotal. The inner update survives its braces and the name `unit` ends there. The outer continue skips the addition for the first row. No collection or generic feature is needed.

## Binding and data flow

- Collect type and function signatures independently of file order. Within a block, resolve local names by lexical identity in source order. Bind the initializer before making its new name visible. Preserve closed constant checks. A local constant, when supported, is scoped and never writable.
- Each block has a child scope. Reject duplicate declarations and hiding a live local, index or parameter. Independent siblings can reuse a name. Reject references after scope exit, including from an adjacent arm. A loop index lives only in its loop. Each visit creates fresh locals. A captured value keeps its original binding.
- Assignment to a writable outer local produces the next version of that binding. Check against its existing type, including ordinary conversions. Earlier aliases retain their original producer. A selected arm that leaves the local unchanged passes through its input version. At a join merge only reachable fallthroughs. No implicit value for an unassigned path.
- Preserve demand separately for each output. A discarded pure binding can stay dormant even when its sibling is required. Type and authority checks still cover the entire source. Keep explicit serial work, ordered calls, validation dependencies and completion obligations. Preserve the historical named `serial` and `par` scheduling regions, whose locals currently belong to their enclosing scope. [Legacy tests](../LanguageChecks/Program.cs) depend on this. A bare nested block inside a region still has lexical scope.

## Exits and ownership

Resolve targets when binding. Normal completion continues after the statement. An inner loop consumes its own break or continue. Earlier updates survive either exit. A return goes to the enclosing function even through loops. A future lambda starts a new return destination and cannot jump to an enclosing loop across a function boundary. Check that every reachable function exit supplies a legal result. Preserve diagnostics inside inactive paths.

A loop evaluates its finite source once per invocation. Each admitted visit charges the same request budget, including nested visits. An inner break never requests the next inner item. Close acquired cursors exactly once, innermost first, including return, fault and cancellation. Keep already acknowledged writes observable. Skip suffix work after a taken exit. Do not silently authorize a new callback or expose an unselected effect.

Future `try` and `catch` bodies use ordinary blocks with a scoped handler binding. Before adopting syntax decide which demand is protected when a lazy producer is shared inside and outside the handler. Preserve the current value recovery operators, independent completion failures and host cancellation semantics. This decision does not block ordinary blocks.

## Compiler and model acceptance

1. Keep one recursive statement tree with source spans and lexical symbol identities. Each construct contributes only its new scope, allowed destinations and obligations. Keep a malformed inner edit from consuming the next valid sibling. Test definition, completion, hover and repair on both sides of a brace.
2. Lower incoming bindings, changed bindings on live paths, return values, targeted exits and completion obligations. Reuse the same control rules whether the body is inline or calls a helper. A helper's own return is local to it. Preserve the distinct demand and checked arithmetic rules of existing [finite loops](../ModelLanguage/Loops.md). Avoid enumerating possible combinations of syntactic parents.
3. Revalidate nested summaries transitively on input. Reject wrong state types, unbound exits, forged captures, hidden effects and missing completion edges before execution. Keep earlier profile meanings and replay tests. Add a version only where old representations cannot express or verify the behavior.
4. Verify checked, proof-guided and independent model behavior, effect traces, inactive faults, quota and cleanup. Test legal deep nesting and malformed inputs with bounded compiler resources. Include the editor and at least one independent caller. Record limits per target and any unsupported features explicitly.

## Independent source probes

From the repository root run these with Python 3.10+ and .NET 10.

```sh
python3 -B Experiments/LanguageBreadth/blocks.py --observe
python3 -B Experiments/LanguageBreadth/blocks.py --only control
```

[The probe](blocks.py) generates programs from one update and all 25 ordered pairs of five wrappers. It checks separate cases for lexical lifetime, multiple carried values, early exits and ordered output. Four inputs include zero and repeated visits. For pure code it compares standalone execution with checked and guided requests to a separately built package. Console cases check exact stdout and successful exit. Invalid programs must be rejected at the intended token. A parser error at an earlier brace stays open. The diagnostic positions use ASCII fixtures.

The implementation now checks all 58 cases in strict mode. See [the Orders lesson](../../examples/learn/Orders.gv), [the common statement reader](../../Compiler/Parser.Blocks.cs), [binding and joins](../../Compiler/DataCompiler.Blocks.cs), [private loop steps](../../Compiler/DataCompiler.BlockLoops.cs) and [the portable model](../ModelLanguage/Blocks.md). Try `./give test examples/learn/Orders.gv`. At three rows the total is 25. Replacing `continue;` with `break;` stops after the free row and returns zero. Moving the use of `price` past its closing brace gives `MS5105`.

A loop may carry owned scalars or concrete records within the [state limits](../ArrayLoopChecks/README.md). Read [nested record fields](../../examples/learn/Freight.gv) directly inside a loop. `foreach (var row in rows)` reads an owned array once and binds each item as a read-only value. Replacing `rows` in the loop leaves the traversal on the captured version. Retain borrowed data before capturing it. The host still admits one ungrouped ordered resource per loop. Cancellation and quota failures preserve committed effects. General mutable aliases, unknown-length iteration, grouped loop writes and exception handler syntax are open.

On `c9a509d`, 8 of 58 cases met the target and 50 were open, including all 25 wrapper pairs. This is a deliberately adversarial baseline. Observation mode reports rejected forms and misplaced diagnostics. A crash, accepted invalid program or incorrect runtime answer still fails. Use `--only scope`, `--only assign`, `--only loop`, `--only exit`, `--only compose` or `--only effects` for each slice. With no flags every case is required. Keep the strict suite as a regression check once all pass. This CLI check complements the separate verifier, editor and cancellation checks.
