# Bind the value before choosing its representation

Give applies the [same expression rule](../../LANGUAGE_DESIGN.md#carry-the-value-rule-through-the-whole-language) at every ordinary value position. A compiler change has to preserve it across scopes and execution targets.

## What has to stay the same?

Compare a single expression with its parenthesized form and with a fresh, single-use local in the same lexical and demand context. Each must resolve to the same type, including record identity, and permit the same uses. Preserve validation, failure behavior, observable reads and required effects. The compiler may generate different instruction sequences. It may need extra storage for a binding.

For example, these two expressions both supply a Boolean.

```gv
var valid = candidate is Versioned;
var accepted = valid && enabled;
```

```gv
var accepted = (candidate is Versioned) && enabled;
```

The old parser recognized `is` only at the outer boundary of a condition. It rejected even `if ((candidate is Versioned))`. Give now parses the test at relational precedence and produces a Boolean. The right side names a shape or interface. Positive knowledge belongs to the receiver that was tested. A new value assigned to the same variable still owes its own validation. A fault while evaluating the validator is distinct from a false result.

The comparison assumes the same binding and demand. Replacing two calls with a single local can deliberately share a read. Moving a read outside an iteration can change its frequency. Moving a computation out of a guarded or serial region can change its obligations. A short-lived view still cannot escape by being named, and an owned result can still depend on a pending read from that view.

## When a local introduces a wait

A `serial` region makes each statement wait for the preceding statement to finish successfully. Nested calls inside **one** statement can still produce a value while other work in that statement is pending. A fresh local that introduces another serial statement changes the demand context.

```gv
namespace Ship;
ordered ledger int Write(int value);
record Line { int cost; }
record Order { Line line; }
int Ignore(Line item) { return 4; }

public int main(int n) {
    var order = Order(Line(1 / n));
    var result = 0;
    serial send {
        result = Write(Ignore(order.line));
    }
    return result;
}
```

At `n = 0`, `Ignore` returns `4` without inspecting the line. The host receives `Write(4)`. The serial statement still owes completion of `order.line`, which fails with division by zero. The request fails even though the callback ran.

Replace the statement inside `serial send` with these two statements.

```gv
var saved = Ignore(order.line);
result = Write(saved);
```

The first statement must now complete before the second can start. The same division fails, and the host receives **no callback**. Inspecting the retained plan shows the line projection among the `after` dependencies of the second write form.

| At `n = 0` | Ordinary braces | `serial send` |
| --- | --- | --- |
| `Write(Ignore(order.line))` | Calls `Write(4)` and returns `4` | Calls `Write(4)` and fails |
| Save `Ignore(order.line)`, then `Write(saved)` | Calls `Write(4)` and returns `4` | Fails before calling `Write` |
| `Write(order.line.cost)` | Fails before calling `Write` | Fails before calling `Write` |

The last row requires the actual cost as data. Parentheses never introduce a wait. The [compiler order checks](../ExpressionChecks/CompilerOrder.cs) verify these observations and the equivalent cost helper, in ordinary code and in a loop, through checked and guided execution.

The callback log records invocation. It cannot establish that a host made a durable change. A failed request cannot undo a callback. When publication requires successful validation, put the required check before the write and use a host protocol that controls [durable publication](../PlatformStudy/). An explicit success dependency or an editor warning for this case remains a design question. Existing scheduling and plan formats are unchanged.

## Audit of the Give v3 compiler

| Area | Decision and checks |
| --- | --- |
| [Parser](../../Compiler/Parser.cs), [blocks](../../Compiler/Parser.Blocks.cs) and [traversal](../../Compiler/SyntaxNavigation.cs) | Use the expression grammar in conditions, arguments, assignments, initializers, returns, endpoints, interpolation holes and loop sources. A bare condition can retain its earlier node for compatibility. Both representations invoke the same contract checker. |
| [Binding](../../Compiler/DataCompiler.cs), [operations](../../Compiler/DataCompiler.Operations.cs) and [operators](../../Compiler/DataCompiler.Operators.cs) | Resolve each receiver and operand before member selection, width conversion or operator lookup. A static qualifier denotes a declaration. A conflicting local is rejected at declaration. A type test can flow into a call, a lambda, equality or short circuiting. Reuse a successful test through Boolean representation changes only for that exact producer. |
| [Writable calls](../UpdateChecks/) and [predicates](../../examples/collections/predicates/) | A marked binding identifies the place to replace. An ordinary argument, including another read of that binding, still supplies a value from the earlier snapshot. Check that unused replacements stay lazy, the first false row stops the traversal and a callback on an empty array stays dormant. |
| [Theorem binding](../../Compiler/GiveTheorems.cs) | Resolve the helper, lambda parameter and row expressions before interpreting premises. Compare the generated proof against an explicit derivation and verify the reloaded bytes independently. A citation names a premise, so reordering the premises must change the citations. |
| [Loops](../../Compiler/DataCompiler.Iteration.cs), [block state](../../Compiler/DataCompiler.BlockLoops.cs) and [local calls](../../Compiler/DataCompiler.Lambda.cs) | Free names identify possible dependencies. Use the bound operation to decide which projections, guards, validators and effects the step needs. A read of a scalar field should not require carrying an unrelated field. Selecting the entire product can impose additional obligations. Check local and forwarded projections, zero visits, break, multiple uses and ordered work. |
| [Collections](../../Compiler/DataCompiler.CollectionPlan.cs), [indexing](../../Compiler/DataCompiler.Index.cs) and [interpolation](../../Compiler/DataCompiler.Interpolation.cs) | Bind values before checking capabilities. Stream targets may require a closed bound and a single ordered chain. A decoder identifier, named fold step or named outcome handler is a symbol position. The other operands are ordinary expressions. |
| [Constants](../../Compiler/DataCompiler.Constants.cs), [liveness](../../Compiler/DataCompiler.Liveness.cs) and [records](../../Compiler/DataCompiler.Records.cs) | Check declarations including unused ones. Determine purity on the bound graph. Preserve contract, guard and completion edges when pruning. A projected field can depend on validation of the original record. Whole publication demands every published field. |
| [Entry emission](../../Compiler/DataCompiler.Package.cs) and [verification](../Computation/EntryRegistry.cs) | An unsupported active scalar recovery, option, result capture or fold gets a source diagnostic naming the operation before entry serialization. Keep independent model verification. The same expression through a local must face the same target boundary. |
| [Editor](../Editor/server/Give.cs) and [member navigation](../Editor/server/GiveMembers.cs) | Get local types from the successful source or package binding. Use syntax for recovery in incomplete buffers. Map type-test targets to their declarations. Direct string metadata can supply editor advice without changing execution. |

A declaration name, assignment destination, loop binding, literal resource, type name, or statement-only output operation has its own grammar. An expression cannot supply a new binding or permission by returning the right primitive. Code that dispatches on raw syntax should explain which such role, source span, recovery need or historical representation requires it.

## Run the checks

From the repository root, run the following with the .NET 10 SDK, Node and Python.

```sh
dotnet run -c Release --project Experiments/ExpressionChecks
dotnet run -c Release --project Experiments/RefinementChecks
dotnet build -c Release Experiments/Library
dotnet build -c Release Experiments/RecordRunner
python3 -B Experiments/ExpressionChecks/compiler_order.py
sh Experiments/Editor/build.sh
```

[CompilerOrder.cs](../ExpressionChecks/CompilerOrder.cs) discovers the compiler's concrete expression classes and its typed operand properties in the test process. A new class or position without a successful example fails the suite. Two earlier syntax forms, named control regions and result ports, belong to other source profiles. This inventory measures coverage. It cannot prove arbitrary combinations equivalent. Every new construct still needs a case that asserts its semantics, a wrong-type case, and a demand or failure case where appropriate.

The [predicate and update checks](../ExpressionChecks/CompilerOrder.Predicates.cs) cover all three theorem positions and compare direct, grouped and saved values at runtime. Sixteen theorem variants check explicit and inferred steps with both premise orders. Runtime cases compare 540 observations across scalar and retained models in checked and guided execution. They check visits as well as values and faults. The negative cases change a type, a name, the conclusion or a premise reference.

The current matrix compares eight integer producers in direct, grouped and local form at 35 uses, including signed starts, numeric indices, bit replacements and [closed alternatives](../ArrayChecks/alternatives/README.md). Each of the 840 programs runs on both the scalar and retained paths, each checked and guided. The syntax inventory covers 45 operand positions. These include both positions of `Recover` and `Optional` and the operand of `Attempt`. Three uses of `Fold` and `FoldBytes` cover both paths. A second matrix covers 108 uses of type tests. A third uses nine field producers in all 25 ordered pairs of a plain statement, a block, a branch, a counted loop and a byte loop. With two guards, six inputs and four execution paths, those 450 programs check 10,800 outcomes. See [the lowering](../../Compiler/DataCompiler.Captures.cs) and [Freight](../../examples/learn/Freight.gv). The [cross-type suite](../ExpressionChecks/Substitution.cs) covers additional return types, nested receivers and host observations. [Blocks](Blocks.md) covers statement nesting and scope.

## Compatibility and limits

An ungrouped type test in an existing condition keeps its original plan. A program using a type test as an expression requires `give.bundle.v11` even when it occurs only in an uncalled helper. The [archive tests](../ExpressionChecks/compiler_order.py) check both cases, old labels with recomputed hashes, refusal under legacy lowering, and independent JS execution. No new execution instruction is needed. The standalone open-contract path supports shapes and interfaces. A retained package continues to require concrete records. Recovery and folds can be placed in a linked scalar part. These target boundaries, lifetime rules, budgets and legacy source profiles remain distinct from value substitution.
