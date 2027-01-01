# Value contracts in Give

A shape accepts values with the right fields. An interface also requires
an explicit claim on the supplying record. Either view can require pure
predicates. This example uses a structural view of an immutable byte buffer.

```gv
shape Octets {
    bytes canonical;
    requires Sixteen;
}
shape Versioned extends Octets {
    requires VersionFour;
}
record Raw { bytes canonical; }

int Sixteen(bytes x) {
    return if (ByteCount(x) - 16) { 0 } else { 1 };
}
int VersionFour(bytes x) {
    return if (ByteAt(x, 6) / 16 - 4) { 0 } else { 1 };
}
int Version(Versioned x) { return ByteAt(x.canonical, 6) / 16; }
int main(bytes x) { return Version(Raw(x)); }
```

For the explicit form, change both `shape` declarations to `interface`
and declare `record Raw implements Versioned { bytes canonical; }`.
This permits projection of Raw to either interface. A separate record
with an identical layout must opt in explicitly.

- A contract extends at most one other declaration of its own kind.
  Inherited fields precede new fields and cannot be redeclared. Declaration
  order across types is immaterial. There may be up to 16 declarations in
  a chain, 64 fields and 16 distinct named requirements in total.
- A validator is an ordinary Give function returning `bool` or `int`. Its parameters
  match the exact types of all fields visible in its declaring contract, in
  order. Parameter names are local to the function. The current general
  limit of 32 function parameters applies. No serial regions or serial
  callees are allowed in a validator. Binding checks unused declarations too.
- True or a nonzero result accepts the value. False or zero raises a contract failure.
  Other failures inside a validator keep their own cause. Requirements run
  base first, then in written order. A zero-length input therefore fails
  `Sixteen` before any access to byte 6. The example checks length and
  the version nibble only. It makes no claim about variant or provenance.
- Checks belong to the requested projection. Constructing Raw creates the
  underlying record. A use demanding a Versioned field enforces all
  Versioned requirements, including those on other fields. Requesting just
  Octets demands only its own requirements. Ordinary lazy arguments and
  unselected arms stay dormant. A serial caller owes successful completion.
- The binder lowers requirements to scalar `Require` operations. Each next
  validator depends on the previous gate via `After`. Every projected field
  waits for the last gate. A static proof can eliminate a known-success
  check while preserving all dependencies and operand failures.

The `extends` header and `requires Name;` clauses in a shape or interface
are contextual syntax. Legacy Flow rejects contract declarations. Runtime
execution here uses the checked scalar plan. Targets without the required
operation must reject the plan. See [the tests](ContractChecks.cs) for
invalid declarations, proof decisions and both execution modes.

## Matching and operations

A record can inherit the fields and requirements of a shape with `extends`.
An explicit `implements` declares matching fields and checks requirements
when projecting. An implementation claim alone cannot prove a predicate.
Shape projection can also be implicit. An interface still requires opt-in.

`if (candidate is Versioned)` demands the fields of that view, then checks
requirements in order. A false predicate selects the other arm. An error
evaluating a field, a precondition or a predicate stays an error. Other
fields remain lazy. Inside the positive arm the same immutable slot may
reuse the established contract and its ancestors. No fact transfers to
a new record or across the join.

In Give v3, `candidate is Versioned` also works as an ordinary `bool`.
For example, `var valid = candidate is Versioned;` followed by `if (valid)`
can use the same positive fact. Parentheses, arguments, return values and
interpolation holes use the same test. It binds at relational precedence.
A false left side of `&&` skips the test. Equality demands both sides.
See the [compiler audit](../LanguageBreadth/CompilerOrder.md) for coverage
and source bundle compatibility.

See [Readable](../../examples/refinements/Readable.gv) for operations and
function clauses. Its named operations each bind to one shared Give helper. [Typed operations](Dispatch.md) can instead require a provider or declare a default and allow overrides. Function preconditions gate the body and postconditions can refer
to the completed `result`. These checks establish facts about values.
They cannot prove the origin of a byte sequence or a general law about
an implementation. The [regression suite](../RefinementChecks/) exercises
constructor failure, unused operations, guarded facts and linked modules.
