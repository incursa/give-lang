# Operations on private homogeneous records

The [executable examples](Program.cs) implement lookup and replacement as ordinary Give helpers. The lookup below returns its fallback for any index outside the two fields.

```csharp
namespace Demo;

private record Row<E> { E first; E last; }

private T Read<T>(Row<T> x, int i, T fallback) {
    return if (i==0) { x.first } else { if (i==1) { x.last } else { fallback } };
}

private Row<T> Replace<T>(Row<T> x, int i, T v) {
    return Row<T>(if (i==0) { v } else { x.first },
                  if (i==1) { v } else { x.last });
}

private const Row<int> Data = Replace<int>(Row<int>(3,4), 1, 9);
public int main(int i) { return Read<int>(Data, i, -1); }
```

The user declaration supplies every field and the fallback policy. A selected field can avoid forcing unrelated fields. Checked publication of a whole constant still demands every field.

The open checker compares signatures using one abstract variable, a local homogeneous record applied directly to that variable, and concrete int and bool inputs. It checks both arms of every choice, including dormant declarations. Concrete operands retain their ordinary widths. Conditions accept Boolean and integer values. Logical operators require Boolean operands. A selector needs a declared field on a known template. A constructor takes one abstract value per field. Forwarding passes the same variable, including between declarations using different parameter names.

Comparing two values of `T` with `==` or `!=` requires [equality](../DeveloperPreview/Language.md#record-equality) at each concrete call. The requirement follows forwarded calls. Ordering, arithmetic and field access on an abstract variable remain outside this profile.

Concrete arguments can themselves be closed products. The tests exercise four and eight fields, two pages of four by four, and a single product of eight rows by four cells. The compiler registers the resulting private layouts before package ownership checks. Concrete layout and checked execution limits still apply. The resulting plans use ordinary operations and the existing deployment formats.

## Reproduce

Run from the checkout root with .NET 10.

```sh
dotnet build Experiments/GenericOperationChecks -c Release -m:2 -nr:false -p:NuGetAudit=false
dotnet Experiments/GenericOperationChecks/bin/Release/net10.0/GenericOperationChecks.dll
```

The tests reread scalar and retained models and compare checked and prepared execution to concrete expected outcomes. They also cover open errors, source edits, lazy failures, build-only pruning and distinct closed specializations. The finite examples do not establish equivalence for arbitrary layouts.
