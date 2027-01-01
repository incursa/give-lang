# Give loop state for records and owned arrays

Run from the checkout root with .NET 10.

```sh
dotnet build Experiments/ArrayLoopChecks -c Release -m:2 -nr:false
dotnet Experiments/ArrayLoopChecks/bin/Release/net10.0/ArrayLoopChecks.dll
```

A writable local can carry a concrete record or a typed array. For example,
the test's private generic `Series<T>` stores `T[]` and its `Push<T>` constructs
a new wrapper. A builder can use ordinary assignments.

```give
var xs = Start<int>();
for (var i = 0; i < 32; i++) {
    xs = Push<int>(xs, i);
}
return xs;
```

The binder projects the actual checked layout into owned scalar cells in
declaration order. A single primitive column can use the strict byte
accumulator. Updated record arrays carry their length separately. Nested
record paths that can become array elements also carry construction checks.
The [width controls](../ExpressionChecks/ArrayLengthChecks.cs) verify that
an unrelated primitive edit or an ordinary helper called `Append` consumes
no extra cells. Multiple arrays can share a loop. For example, after
`a = Append(a, i);`, a second update can read `a[i]` to build `b`.
The block carries checks, flags and return payloads alongside the columns.
The ordinary operand and plan budgets apply. The step reads the old
value and publishes a replacement. Captures keep their prior producers.
Reassembly preserves each field's original validation gates. No source
operation exposes the private columns.

The checks round-trip scalar plans and retained packages and execute both
checked and guided paths. The runtime builder retains one loop body. A
required constant instead publishes the entire result at build time, so a
fault in an otherwise unread column still rejects that constant. Other cases
cover nested control, old aliases, guarded captures, validator failures,
invalid layouts and states wider than 64 cells.

[Record checks](RecordCarryChecks.cs) also exercise a single-field record,
nested records, dormant checks and assignments before early exits. Even a
single ordinary field uses lazy block state. Constructing the next record
does not force an unobserved field. A later projection still owes its
original validator. Parameters, borrowed views and recovery results cannot
serve as writable record locals.

The [receipt example](../CollectionContracts/README.md) has a caller and a
library in separate namespaces. Ordinary record updates use existing
executable operations. Source that relies on carrying records without
array storage requires module v16 or bundle v23. See the [array rules](../DeveloperPreview/Language.md#what-gets-checked)
for current lengths and historical replay.
