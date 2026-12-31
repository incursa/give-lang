# What Give can learn from Roslyn

[Frontend decision](../decisions/0007-frontend.md) · [Acceptance tests](../specs/frontend.md) · [Generation pilot](../design/010-syntax-generation.md)

The most useful separation is between the structure we can share, the place
where that structure occurs, and the meaning it has in a particular compilation.
A tool can build a tree before it knows its meaning. Two uses of the same
subtree can bind to different symbols or run under different guards.

## What the implementation does

These links pin the SDK implementation in `dotnet/dotnet` and supporting
design notes and tools in `dotnet/roslyn`. The observations concern C#.
The last column gives recommendations for Give.

| Question | Roslyn implementation | Application to Give |
| --- | --- | --- |
| Where does a node live? | A [green node](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/Syntax/GreenNode.cs#L35-L55) stores structure and full width. It has no parent or absolute position. The [red view](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/Syntax/SyntaxNode.cs#L137-L165) creates children on demand with parent and position. Concurrent readers can race to build a wrapper and publish one. | Keep reusable structure independent of position. Identify each occurrence by snapshot and path within its document. A memory address or a span alone cannot identify it. |
| What should occupy memory on every node? | Compact flags and slots, value-type tokens and trivia, and [specialized representations for lists](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/docs/compilers/Design/Red-Green%20Trees.md) reduce common costs. Rare diagnostics and annotations can live in side tables. A [small-node cache](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/Syntax/InternalSyntax/SyntaxNodeCache.cs#L15-L44) uses cheap identity comparisons. | Measure object count, traversal, large lists and retained snapshots before choosing a layout. Cache capacity may change cost, never whether a program compiles. |
| What can an edit reuse? | [WithChangedText](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Syntax/CSharpSyntaxTree.cs#L531-L575) uses change history. The parser [widens affected ranges](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/src/Compilers/CSharp/Portable/Parser/Blender.cs#L56-L80) and [checks candidate reuse](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Parser/Blender.Reader.cs#L215-L274) for changed context, diagnostics and incomplete syntax. [Large expressions and damaged input](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/docs/compilers/Design/Incremental%20Parser.md#L451-L483) can reduce reuse. | Carry the old version and edits from the editor. Invalidate enough surrounding syntax for token boundaries and recovery. Fall back to a fresh parse whenever the evidence runs out. |
| Which code is mechanical? | [Syntax.xml](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Syntax/Syntax.xml#L691-L725) declares node kinds, child categories and tokens. The [syntax generator](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/src/Tools/CompilerGeneratorTools/Source/CSharpSyntaxGenerator/SourceWriter.cs#L116-L150) emits both node layers, factories, visitors and rewriters. | Have a Give program generate the repetitive structural code for Give. Keep grammar disambiguation, binding and evaluation rules explicit and independently tested. |
| What can stay valid across files? | The [declaration table](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Declarations/DeclarationTable.cs#L15-L38) separates stable declarations from the latest change. A [tree semantic model](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Compilation/SyntaxTreeSemanticModel.cs#L1054-L1065) can select a smaller member context. | Track which signature, body, owner, substitution or constant the answer used. A private body edit may spare an unrelated caller's type check while changing its build-time result. |
| How much has to bind for one question? | A [member model](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Compilation/MemberSemanticModel.cs#L2144-L2160) chooses a binding root. [An inner statement](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Compilation/MemberSemanticModel.cs#L2411-L2426) already queried can be reused while binding its enclosing loop. [Operations](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/Operations/IOperation.cs#L13-L59) expose implicit work that has no separate token. | Reuse resolved answers across editor queries and lowering. A node can have several operations including a conversion. A loop supplies control flow around the same [block binding](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Binder/Binder_Statements.cs#L1903-L1932) rules. |
| How many passes? | [Flow analysis](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/FlowAnalysis/AbstractFlowPass.cs#L438-L449) repeats when previously consumed state changes. [Loop tails](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/FlowAnalysis/AbstractFlowPass.cs#L708-L716) feed facts back to their heads. | State the dependencies, join rule and convergence condition of each analysis. Revisiting a fact must never repeat an observable computation. |
| Who owns cached results? | A [plain compilation](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Compilation/CSharpCompilation.cs#L2620-L2652) can create a new model on request. A [workspace document](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/src/Workspaces/Core/Portable/Workspace/Solution/Document.cs#L30-L42) can keep a weak reference. An [analyzer provider](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/DiagnosticAnalyzer/CachingSemanticModelProvider.cs#L14-L24) retains models until cleared. [Method compilation](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/CSharp/Portable/Compiler/MethodCompiler.cs#L1168-L1185) can share bound work with a configured provider. [Diagnostic queries](https://github.com/dotnet/dotnet/blob/35b593bebfcba58f8e78298cef14c2761f5d86c6/src/roslyn/src/Compilers/Core/Portable/Compilation/SemanticModel.cs#L341-L375) differ in what they retain. | Use one view during a request or analysis batch. Give every long-lived cache an owner and a release point. Make reconstruction safe. Measure diagnostics separately from hovering a symbol. |

The [Roslyn team reports](https://github.com/dotnet/roslyn/blob/3d56c95bad984d562e02812340f7f0b9c7d11723/docs/compilers/Design/Red-Green%20Trees.md#L202-L214) about 55% hits
for eligible nodes while parsing Roslyn itself. The cited cache holds 65,536
entries and handles up to three children. Neither number is a source limit
or a performance target for Give.

## Three small experiments

Local probes used the C# compiler assemblies from .NET SDK `10.0.302`,
Roslyn `5.6.0-2.26329.109`, source revision
`35b593bebfcba58f8e78298cef14c2761f5d86c6`. These are observations on that
implementation. The examples specify how to repeat the comparisons.

### A printable tree can change meaning

Build a method returning an `int` with `SyntaxFactory.BinaryExpression`
and numeric literal nodes. Place it in a class and normalize whitespace.
Compare `CSharpSyntaxTree.Create(root)` with parsing `root.ToFullString()`.
Query the return expression with `GetConstantValue` and check diagnostics.

| Directly constructed tree | Bound directly | Printed without explicit grouping | Bound after reparse |
| --- | --- | --- | --- |
| `Multiply(Add(2, 3), 4)` | 20 | `2 + 3 * 4` | 14 with no error |
| `Add(2147483647, Subtract(1, 1))` | 2147483647 | `2147483647 + 1 - 1` | CS0220, constant overflow |

Adding explicit parenthesis nodes restored both results. Formatting whitespace
does not reconstruct missing parentheses. For Give, the builder must make
necessary grouping real in the constructed document. A formatter can then
change whitespace independently. [FE02](../specs/frontend.md#construction-and-printing)
covers both counterexamples.

### Same text, different amount of reusable work

Parse a class with 100 methods numbered 0 through 99. Each has the form
`public static int M50(int x) => x + 50;` with its own number. Change
only the literal in `M50` to `50000`. Compare corresponding method nodes
with `IsIncrementallyIdenticalTo` and public reference equality.

| Way to supply the final text | Shared underlying methods | Same public method objects |
| --- | ---: | ---: |
| Apply `WithChanges` to the original text, then `WithChangedText` to the tree | 99 | 0 |
| Pass a new `SourceText.From` with the same final contents to `WithChangedText` | 0 | 0 |
| Parse the final text afresh | 0 | 0 |

The incremental result matched fresh syntax and printed the exact final
text. Method 90 moved three UTF-16 units. A reused subtree can have a new
location. Retaining every public node would defeat part of the benefit.

### Same caller, different binding

Keep this C# caller tree in one library compilation. Replace only the other
tree declaring `public static TYPE Get() => default;` on `Api`.

```csharp
public class Client {
    public static long Read() => Id(Api.Get());
    static T Id<T>(T input) => input;
}
```

Use `ReplaceSyntaxTree`, then `GetSymbolInfo` and `GetTypeInfo` on the
same outer invocation. An `int` result selected `Id<int>` with a conversion
to `long`. A `long` result selected `Id<long>`. A `string` result produced
CS0029. The first model still answered `int`. The caller text, node and span
were unchanged. This is a regression test for any proposed semantic cache.

### Allocation observations

On the same inputs, warm each action three times. Sum
`GC.GetAllocatedBytesForCurrentThread()` deltas over 32 calls per batch
and compare result checksums. Repeat the batch. Precreate the two text
inputs. Always edit the same original tree and request its root's full span
length. For the query, use the original `int` compilation with concurrent
build disabled and no custom model provider.

| Action | Batch 1, bytes | Batch 2, bytes |
| --- | ---: | ---: |
| Apply known change | 205,568 | 205,568 |
| Supply unrelated text with identical final contents | 931,072 | 931,192 |
| Query invocation type on the held model | 3,072 | 3,072 |
| Request the model again for each type query | 166,912 | 166,912 |

These figures measure calling-thread allocation only. They say nothing
directly about elapsed time, live memory, whole-solution performance or
potential Give speedups. The controls suggest measuring change history and
query lifetime first, before investing in node packing or interning.

## Where to measure Give

At the initial audit, [editor synchronization](../../Experiments/Editor/server/Program.cs)
sent complete documents and [tree updates](../../Compiler/SyntaxTree.cs)
parsed the new text again. Preserve correct full replacement. Compare it
with carrying validated ranges or deriving a conservative difference when
only replacement text is available. Keep syntax reuse distinct from the
[package binder's](../../Compiler/GivePackage.cs) dependency checks.

Measure a cold parse, a trivia edit, a token-boundary edit, a broken file
and repair, a large generated expression, many small members, a signature
change and a body-only constant change. Record work units, response latency,
allocated bytes, retained memory after closing documents and cancellation
separately. Compare text, diagnostics, symbols, operations, source maps and
execution against a fresh compilation before interpreting speed results.
