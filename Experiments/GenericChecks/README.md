# Explicit closed helpers in Give v3

A private helper can forward an owned value without inspecting its representation. One declaration works for a build initializer and an ordinary runtime expression.

```csharp
namespace Demo;

private T Identity<T>(T value) { return value; }
private T Choose<T>(bool test, T yes, T no) {
    return if (test) { yes } else { no };
}
private const int Base = Choose<int>(true, Identity<int>(5), 1 / 0);
public int main(int n) { return Identity<int>(n) + Base; }
```

The checked initializer yields 5. The unselected division remains dormant. The retained package can discard the build-only choice while retaining the integer identity needed by the caller. The final addition still checks overflow.

## Scope

* A private top-level helper has one fresh type parameter. A value helper uses it in the result and at least one input, directly or as the element of a [local record template](../GenericRecordChecks/README.md). A [comparison helper](../GenericForeachChecks/README.md#search-by-equality) can instead return `bool` by comparing two values of that parameter, directly or through another helper. Other inputs may be `int` or `bool`. Headerless applications use implicit private declarations.
* Both arms of every choice are checked before substitution, even in unused helpers. Forward the same type variable explicitly or let the compiler infer it from the inputs. For example, `Id(x)` inside `Pass<T>(T x)` can forward `T`. A repeated type variable needs consistent evidence at every input. A concrete caller using `int` cannot justify arithmetic on an unconstrained variable. The [collection operations](../GenericOperationChecks/README.md) show constructors, selectors and integer comparisons. Open bodies exclude host operations, contracts and cycles.
* A closed call needs an owned scalar or concrete record. Omit the type argument when the inputs determine it. A call can require the inference source profile even when an invalid operand prevents substitution. Private generic functions can be called from [another file in the same namespace](../../examples/collections/readings/README.md). The parser retains shift tokens and source spans. Uncalled declarations count for source versioning.
* The compiler checks one closed body per helper and element type. Its private label is chosen to avoid other declarations. Ordinary demand, conversion, validation and overflow rules still apply.
* The compiler follows helper dependencies on a work stack. It reuses completed helpers and rejects a call back to an active helper, including in an uncalled declaration. Concrete model ports and labels retain their representation checks. A scoped module may use private generic helpers behind concrete exports. Keep uses of private record templates in their declaring file. Basic helpers use `give.bundle.v20` or `give.module.v11`. [Module formats](../LanguageChecks/Modules.md#pin-an-imported-library) account for arrays, loops, imports and calls between files. A separate [public template library](../../examples/collections/README.md) can be imported from source or `give.module.v12`. Historical source readers reject these features.

Diagnostics use GV2085 for declaration and profile restrictions, GV2082 for invalid open expressions, GV2083 for cycles and GV2084 for invalid specializations. Ordinary call arity and type diagnostics still refer to the caller.

## Reproduce

From the checkout root with .NET 10 run

```sh
dotnet build Experiments/GenericChecks -c Release -m:2 -nr:false -p:NuGetAudit=false --artifacts-path tmp/generics
dotnet tmp/generics/bin/GenericChecks/release/GenericChecks.dll
```

[The cases](Program.cs) reread scalar and retained models and execute both checked and prepared paths. They cover lazy record projections, required predicates, explicit type errors, source locations, overloaded arithmetic, grouping, shifts, file visibility, stale edits, host dependencies, dormant definitions, long forwarding chains, cycles and nested scopes.
