# Give refinement checks

Run from the checkout root with .NET 10. The runner loads [Uuid.gv](../../examples/give/Uuid.gv)
through a pinned Give module, binds consumers, serializes each scalar plan,
then executes it with reference and proof-guided checks.

```sh
dotnet build Experiments/RefinementChecks -c Release -m:2
dotnet Experiments/RefinementChecks/bin/Release/net10.0/RefinementChecks.dll
```

## What stays true after a read?

[Readable.gv](../../examples/refinements/Readable.gv) models a cursor as an
immutable snapshot of its data and remaining length. A successful check
describes just that snapshot. Reading leaves it untouched. Advancing returns
another value and checks both its own invariant and the change from the input.

```give
Cursor Advance(Readable src)
    requires (0 < src.remaining)
    ensures (result.remaining < src.remaining)
{
    return Cursor(src.data, src.remaining - 1);
}
```

A new cursor with remaining length above the data length fails the inherited
invariant. Returning the original valid length fails the postcondition.
The sample reads the first byte through the original snapshot and the second
through the new one. For the bytes FF 22 the result is 65314.

| Form | Participation and checks |
| --- | --- |
| `record External { int remaining; bytes data; }` | Supplies matching fields in any order. Projecting to Readable checks the requested view. |
| `record Cursor extends Readable { }` | Inherits fields in base order and all requirements. Demanding even an added field checks the inherited invariant. |
| `record T implements Readable { ... }` | Explicitly promises to supply its own matching fields. The compiler checks the declaration. Requirements run on projection. |
| `interface` | Same operation and predicate rules. A matching record must explicitly claim participation with `implements`. |

A shape or interface can declare `operation Read;`. It names a shared pure
function with the declaring contract as its first parameter. Both
`src.Read(0)` and `Read(src, 0)` use that function. A demanded operation
observes its entire declared receiver even for a constant result. Unrelated
extra fields are outside that view. Operation names are unique across the
linked source, and member syntax currently takes a simple variable receiver.
Per-provider methods, mutable receivers and dynamic dispatch remain open
design questions. A host returning mutable data would need to supply a fresh
immutable snapshot to be checked at each transition.

## UUIDs and failure behavior

[Constructors.gv](../../examples/refinements/Constructors.gv) adds checked
V4 and V7 constructors over the [portable module](../UuidChecks/README.md).
The V7 postcondition extracts the timestamp and compares it with the caller's
input. A test deliberately changes the timestamp while producing a valid
V7 layout. Only the output condition catches that mistake.

[Version7.gv](../../examples/refinements/Version7.gv) accepts untrusted bytes.
The size check runs before inspecting the variant and version bits.
`if (candidate is Timestamped)` returns false for a failed predicate, so
the example can return -1. A match demands
the selected fields, even when the target has no validators or a constant
predicate. This observes constructor and function checks on the candidate
while leaving unrelated fields lazy. An actual fault in a predicate propagates.
An incompatible field layout or undeclared interface is a binding error.
In the true branch the compiler can reuse the exact checked view of the same
immutable value, including an alias. It cannot transfer that fact to another
value or the other branch. An inherited check also covers projection back
to a base contract. No general implication solver is involved.

Function clauses take one ordinary Give condition each. A precondition can
use parameters. A postcondition can also use `result`. Neither can see body
locals. A false required condition raises ContractException. The precondition
gates the body, and the postcondition observes the completed result before
release, including all fields of a record. Unused pure calls and unselected
arms stay lazy. Serial callers still demand completion. Serial helpers in
predicates and operations are rejected.

The compiler uses ordinary scalar gates, guards and source spans. Modules
with new syntax use `give.module.v2` and export the named
operations and function conditions. Module reading verifies the metadata
against source even with a fresh SHA-256 pin. Existing modules retain v1.
The tests pin one unchanged module byte for byte and reject metadata edits
and schema substitutions. See [module boundaries](../LanguageChecks/Modules.md).
The 256-node expansion budget and built-in scalar program boundary remain.
This suite runs on .NET. The [cross-target checks](../LanguageChecks/unified.py) also run Readable on JavaScript.
