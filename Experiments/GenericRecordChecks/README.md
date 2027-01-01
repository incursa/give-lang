# Private concrete record applications

Use one fresh parameter on a private data-only record. At least one field must use the parameter directly, in its array or in another [record application](../GenericForeachChecks/README.md#store-a-record-in-a-field). Other fields may use `int`, `int[]` or `bool`. The [bin labels](../CollectionContracts/LabelBatch.gv) combine private storage with a public lookup result.

```csharp
namespace Demo;
private record Pair<T> { T first; T second; }
private record Box<T> { T value; }
private const Pair<int> X = Pair<int>(3,7);
private T Pick<T>(bool b, T x, T y) { return if (b) { x } else { y }; }
public int main(int n) {
    var v = Pick<Box<Pair<int>>>(n>0, Box<Pair<int>>(Pair<int>(n,1/0)), Box<Pair<int>>(X));
    return v.value.first;
}
```

The projection returns a positive input or 3. Publishing the entire chosen product would also demand its second field. A constant initializer must publish every field successfully, even when only one field is subsequently used.

* The parser keeps the token tape. A local template name and a complete argument slot introduce a constructor call. The type parser counts closing characters in shift tokens without changing expression precedence. Both source flags include dormant record declarations. Only `UsesClosedGenerics` includes a helper alone.
* Before ordinary binding, validate all open declarations. Close each template and actual element type once. Local concrete records take precedence over contextual primitive spellings. Record labels are limited to 200 characters and depth to 32. The expanded descriptor must fit a host string. The parser tracks incomplete type arguments on a work stack. It checks the full type spelling before the binder validates each concrete layout.
* Follow nested field applications before checking the enclosing layout. A reference to an unfinished record reports a cycle at the field that closes it. Two fields may reuse a completed layout. Each contributes its own scalar leaves. The open check and concrete substitution use a stack of pending work so declaration order and the depth of an invalid chain do not determine which fields can be visited.
* The compiler chooses fresh private labels disjoint from the file's identifiers and implicit results. The label is visible in an ordinary model descriptor and can change with source edits. It supplies no exported constructor, type alias or authority. Ordinary records still enforce argument types, nominal identity, validators, checked evaluation and publication.
* Declare and use a private template in the same file. Other files can [contribute to the namespace](../GenericScopeChecks/README.md). Explicit public and internal ports cannot carry private applications. Headerless scalar applications can publish whole products. Use a namespace to pack a library that declares private templates. The public operations can use them internally even without any array storage. Keep private templates separate from host hooks. For reuse across files, import a [public template library](../../examples/collections/README.md). Use the current Give source profile. Open shape constraints, record methods and inferred constructors remain outside this profile. The concrete layout uses the existing record model.

## Reproduce

Run from the checkout root with .NET 10.

```sh
dotnet build Experiments/GenericRecordChecks -c Release -m:2 -nr:false -p:NuGetAudit=false
dotnet Experiments/GenericRecordChecks/bin/Release/net10.0/GenericRecordChecks.dll
```

The executable checks concrete cases on reread scalar and retained models with checked and prepared execution. It also exercises refusal diagnostics, stale source edits, naming collisions and separate namespaces. These tests do not establish equivalence for all programs.
