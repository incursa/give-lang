# Composition requirements

[ADR 0002](../decisions/0002-values.md) · [Design](../design/002-composition.md) · [Source contract](../../Experiments/LanguageChecks/Language.md)

The [compiler audit](semantic-audit.md) maps the requirements to outstanding
decisions in the implementation. [Run the paired examples](semantic-probes.md)
to distinguish a parse failure from a binding or execution failure.

These are acceptance requirements for language work. The links identify existing
controls. The ten-level exercise (`Experiments/ArrayChecks/Components.md`)
covers Give modules and .NET publication. The complete cross-product and
target parity remain to be demonstrated. Record pass, explicit limitation, unexpected difference or
untested for each path. A refusal verifies a boundary and leaves support open.

## COMP-01. Substitute by resolved type

For an ordinary position requiring `T`, check the producer's resolved value and
allowed conversion to `T`. Apply guard, visibility, lifetime, authority and any
explicit phase requirements independently. An expression's spelling cannot
disqualify it. Redundant parentheses cannot change binding or permissions.

### Generate cases by type

Choose a type, generate its producers and apply all compatible consumers.
Run the same generator for a user-defined `Foo`, a closed `Box<Foo>`, a
collection of records, a number and a Boolean. Match the expected type of
each position. A generic function can supply or receive a value of any of
these types when its declared constraints permit it.

1. Supply a parameter, constructor, local, field, indexed element, free call,
   member call, imported helper or selected branch. Add redundant parentheses
   independently at every step. Include literals and constants where defined.
2. Receive each result as a typed local, inferred local, argument, return,
   constructor field, replacement element and operand of each operation that
   type supports. Feed each new result into another compatible operation.
3. Compare a direct chain such as `Use(order.lines[i].parts[j].Get())` with
   one that names each intermediate value in an ordinary pure context. Move the
   split after every prefix. Require the same resolved type and permitted next
   operations. Avoid introducing a serial boundary or duplicating evaluations.
4. Replace one index with the wrong type, remove a member or return an
   identically shaped foreign `Foo`. Require a diagnostic at the failing use.
   Change the first index to be out of range separately and check its runtime
   failure. A later lookup must never manufacture a valid value from that fault.
5. Compare `n + m`, `((n + m))` and a helper returning the same sum as inputs to
   a second operation. Preserve the evaluation tree. With checked integers,
   `(max + 1) - 1` can overflow even though `max + (1 - 1)` fits.

Resolve recursive calls by signature too. Check cycle admission separately
with the [bounded call](../../Experiments/DeveloperPreview/Language.md)
and a rejected general cycle. A missing proof of progress and an incompatible
argument are different errors.

### Generic iteration control

```give
namespace Demo;
record Foo { int value; }
private T Last<T>(T[] xs, T seed) {
    T result = seed;
    foreach (T item in xs) { result = item; }
    return result;
}
public int main(int n) {
    var rows = Append(Foo[](), Foo(n));
    return Last<Foo>(rows, Foo(0)).value;
}
```

Change only `xs` after `in` to `(xs)` and `((xs))`. Each program should
accept the same type and return `n`. With an empty array each should return
the seed's value. Repeat with an immutable alias, a field, a pure identity
helper, a concrete loop and an imported generic declaration. Check the open
declaration, the closed use and the module profile separately.

In the editor compiler snapshot `f5f80e472c69` the first grouped form gave
`GV2082` at the opening parenthesis. The direct form bound successfully.
The [iteration checker](../../Compiler/GiveGenerics.Foreach.cs) classified
the source by syntax before invoking inference, which already handled groups.
Preserve genuine restrictions on changing an active iteration source,
inaccessible fields and incompatible element types. Grouping must neither
bypass a restriction nor introduce one.

### Boolean control

This is one instance of the general matrix.

| Boolean producers | Boolean consumers |
| --- | --- |
| Literal, named constant, parameter, inferred or typed local | Condition, guard, local initializer, return |
| Field, getter, operation, free or imported function | Function argument, generic argument inferred from a value, record field initializer |
| Indexed element, comparison, negation, selected branch, nested composition | Left and right operand of equality, conjunction and disjunction, predicate result |

Test both truth values and all four pairs where inputs vary. Make binary
operands asymmetric. Add a right operand which faults or asks for a read.
`false && right` and `true || right` must leave it dormant. Equality needs
both Boolean values. An inaccessible name in an unselected arm still fails
binding. A selected read needs explicit approval. Reusing one binding must
not duplicate it. Comparing a pure predicate with a fresh read tests
admissibility and effects separately.

The [Boolean suite](../../Experiments/ExpressionChecks/Program.cs) already
combines 13 producer forms in ordered pairs across eight contexts. Extend that
design to imports, indexed elements and other types. The [value matrix](../../Experiments/LanguageChecks/ValueMatrix.cs)
is an independent integer control. Repeat with a nominal record and a closed
generic collection. Compare helper, member and direct field behavior against
the [recorded receiver difference](../design/003-receivers.md).

## COMP-02. Explain genuine constraints

| Change one fact | Expected observation |
| --- | --- |
| Replace a constant with an equivalent closed pure calculation | Same value in the same build position, including checked failures |
| Replace it with a runtime parameter in a required build position | Diagnose the unavailable build input |
| Pass an expression to a writable parameter | Require a writable location, even if its value has the right type |
| Return a borrowed leaf inside several owned wrappers | Reject the escaping borrow at the relevant path |
| Pass a second owner's record with identical fields | Reject the nominal mismatch. A compatible structural view may accept it where permitted |
| Break a mandatory predicate while projecting another field | Observe the required failure before use |
| Replace a selected argument with a grouped expression | Preserve the number of evaluations and the original diagnostic origin |

Keep type errors distinct from valid programs unsupported by a selected target.
Check the same expression in the editor and compiler.

## COMP-03. Carry a finite family through every layer

Define a parameterized family for tests. The following is a **generator recipe**,
not new Give syntax. Generate ordinary named records. Use no application-side
encoding, hand-flattened columns or single-visit loops.

```text
Leaf = { valid: bool, value: int }
Level1 = { label: string, children: Leaf[] }
LevelN = { label: string, children: Level(N-1)[] }
```

1. Start with depths 1, 2, 3 and 10, then exercise the actual limits of each
   representation. Use a single spine with empty siblings to keep data growth
   linear. Include sibling counts 0, 1 and 3 and shared immutable child values.
   Construct a second wide family at fixed depth to isolate width.
2. Declare the family together first. Pass it through a pure producer, an
   ordinary forwarding helper, a closed generic identity and a separate
   consumer. Repeat with two declaration orders, source, mixed imports and
   exact dependency pins. Vary the declaring owner separately.
3. Ask for the outer count, one leaf, an updated copy and the whole value.
   Verify every length, label and value after a leaf replacement. Keep the
   original live. Alter a child through a second alias and check the snapshot.
4. Put a fault in an unused payload. The count must not depend on that payload
   unless a mandatory check or documented completion edge requires it.
   Reading a whole column can demand multiple rows. Measure the actual
   boundary. Full publication must report the fault without a partial result.
5. Tighten the leaf validator without changing its shape. Reject stale pins.
   Verify old snapshots under old bindings. Reject a structurally identical
   foreign leaf, a cycle, bad index and invalid length independently.
6. Repeat on tokens and trivia, then on ticket queues and notes. Vary names
   and depths without changing production code. A fix keyed to a type name,
   level or fixture cannot close this requirement.

Existing controls include module arrays (`Experiments/ArrayChecks/ModuleArrays.cs`),
nested reports (`Experiments/ArrayChecks/BatchRecords.cs`), per-token trivia (`Experiments/ArrayChecks/NestedCollections.cs`),
private storage (`Experiments/ArrayChecks/PrivateCollections.cs`) and
typed queues (`Experiments/ArrayChecks/TypedBuckets.cs`).

## COMP-04. Identify the first failing boundary

Use each row independently. Record the earliest failure, owner and field path,
measured size versus limit, diagnostic span and any output already visible.

| Boundary | Check |
| --- | --- |
| Parse | Preserve nesting, precedence and source spans. Recover at a malformed token without losing the following declaration |
| Bind | Check the producer's type, owner, visibility, inference and refinements. Distinguish syntax recovery from a semantic refusal |
| Pack and import | Selected version, complete dependency validation, same source meaning, stale digest refusal |
| Lower and reload | Type and occurrence identity, guards, obligations and direct typed calls survive a round trip |
| Checked, prepared and specialized | Same demanded values, validation, failure precedence, observable work and quotas |
| Component and host | Snapshot inputs, detach successful outputs, preserve wide IDs, reject bad data before publication |
| Selected compilation target | Execute where supported. Otherwise name the unsupported capability before output |
| Debugger | Locate the actual call or withhold the mapping. An edit invalidates stale evidence |

The [array resolver](../../Compiler/DataCompiler.Arrays.cs) already walks child
layouts. The [record reader](../../Experiments/Computation/RecordLayout.cs) has
original and extended bounds of 16 levels and 64 leaves, or 32 levels and 256
leaves. They count representation structure. Neither pair promises that many
nested collections. Test depth, field count, logical data size, live allocation
and execution budgets independently at the limit and one beyond it.

The [module contract](../../Experiments/LanguageChecks/Modules.md)
currently restricts public families and owners. A bare scalar array, a named
record with an array, direct `T[][]` syntax and a recursive type are different
questions. A typed component
accepting one family does not establish support for a service, scalar link or
every backend. Preserve working historical formats while closing each gap.

### Source size and representation

Under [ADR 0002](../decisions/0002-values.md#compilation-scale), these numbers
are former failure points to cross in tests. They are never the new maximum.
Vary each dimension independently with a generator. Compare a small version,
the adjacent cases and a substantially larger version under the same policy.

| Pressure | Regression to cross | Independent observation |
| --- | --- | --- |
| [Expression parser](../../Compiler/Parser.cs) | 63, 64, 65 and 320 additions, then redundant groups alone | Evaluate the same left-associated sum through named values. Preserve grouping of checked arithmetic and the first fault |
| [Access chains](../../Experiments/ArrayChecks/CollectionLimits.cs) | 31 and 32 repetitions of `.children[0]` in one expression and through locals | Compare inferred type and result. With the layout held fixed, vary identity calls through 63, 64, 65 and 129. Require the same value and out-of-range faults on both paths |
| [Branch and signature checks](../../Experiments/LanguageBreadth/Limits.md) | 16 and 17 conditional expressions, 32 and 33 parameters of a private helper | Preserve the selected arm and binding. Test a mismatched argument separately. External ABI restrictions belong to the exporter |
| Plan partitioning (`Experiments/ExpressionChecks/FunctionPartitionChecks.cs`) | 255, 256 and 257 emitted activities and several full bodies | Compare the checked result, order, fault, dormant inputs and original locations. Require a generated boundary to work without a source edit |
| [Record adapter](../../Experiments/ExpressionChecks/RecordTransformThresholdChecks.cs) | 254 and 255 input fields, then vary validators with width fixed | Separate the cost of generated projections and checks from the validity of the user's record |

Run well-formed and malformed cases through the editor and compiler. On an
interrupted build, discard incomplete output and recheck the next edit.
On a constrained host, lower only its resource allowance and require an
explicit exhaustion result. Restore the allowance and compile the identical
source. Verify that a corrupt or oversized legacy body still fails its reader.
Do not remove negative tests for malformed input when changing old tests that
expected valid source to fail solely for its size.
