# Route print jobs to three stations

[Sorter](Sorter.gv) receives an array of tickets. Each ticket owns a list
of notes. It returns one queue per station, keeping the input order within
each queue. Empty queues stay visible so the station numbers don't change.

The [bucket library](../Buckets.gv) keeps a separate array for each group.
Use an index when you already know the station number. For new names that
arrive in any order, see [grouping by dock](../receiving/README.md).

```csharp
var groups = AddBucket(AddBucket(AddBucket(EmptyBuckets<Ticket>())));
foreach (var job in jobs) {
    groups = AddItem(groups, job.station, job);
}
```

## Check the queues in VS Code

[Try Test Component](../../../Experiments/Editor/Inventory.md#test-a-function-that-returns-whole-queues)
with `Sorter.Route`. A Workbench copy includes **Queues**. From a checkout
copy `Buckets.gv`, `Sorter.gv`, both adjacent projects and
`Sorter.gv.tests.json` into one new folder. **Give: Test Component** uses
the selected saved functions in the trusted folder window.

## Try it

Use the checkout root and the .NET 10 SDK. Keep the same terminal for
the three blocks below. First pin the library and run the
[seven saved cases](Sorter.gv.tests.json) in both execution modes.

```sh
rows=examples/collections/buckets
work=$(mktemp -d)
./give pack Give.Buckets examples/collections/Buckets.gv > "$work/buckets.json"
buckets=$(shasum -a 256 "$work/buckets.json" | cut -d' ' -f1)
./give test --component Sorter.Route --module "$work/buckets.json" "$buckets" "$rows/Sorter.gv"
```

Now route three tickets. The terminal uses quoted decimal numbers to keep
all 64 bits of each ID. The Give code passes typed records and arrays
directly between functions.

```sh
cat > "$work/jobs.json" <<'JSON'
[
  {"type":"Sorter.Ticket","fields":{"station":"2","id":"17","notes":["blue","fold"]}},
  {"type":"Sorter.Ticket","fields":{"station":"0","id":"18","notes":[]}},
  {"type":"Sorter.Ticket","fields":{"station":"2","id":"19","notes":["tray"]}}
]
JSON
./give run --component Sorter.Route --module "$work/buckets.json" "$buckets" "$rows/Sorter.gv" "$work/jobs.json"
```

Station 0 gets ticket 18. Station 1 has an empty list. Station 2 gets
tickets 17 and 19, with two notes on the first ticket and one on the
second. Changing a station to 3 gives `Bounds`.

The [second caller](Dispatch.gv) imports only Sorter. It builds those jobs
in Give and counts one station's tickets. Pin the sorter against the same
bucket library and run the five saved cases. The last command gives 2.

```sh
./give pack --module "$work/buckets.json" "$buckets" Sorter "$rows/Sorter.gv" > "$work/sorter.json"
sorter=$(shasum -a 256 "$work/sorter.json" | cut -d' ' -f1)
set -- --module "$work/buckets.json" "$buckets" --module "$work/sorter.json" "$sorter"
./give test --package --entry Dispatch.main "$@" "$rows/Dispatch.gv"
printf '2\n' | ./give run --package --entry Dispatch.main "$@" "$rows/Dispatch.gv" -
```

## Give.Buckets reference

Each update returns a new value. Keep the original to inspect it later.
Bucket numbers and item positions start at zero. An invalid bucket or
position raises `Bounds` when the operation is demanded.

| Operation | Result |
| --- | --- |
| `EmptyBuckets<T>()` | A `Buckets<T>` value with no buckets. |
| `AddBucket(groups)` | The previous buckets followed by one empty bucket. |
| `BucketCount(groups)` | The number of buckets, including empty ones. |
| `ItemCount(groups, b)` | The number of items in bucket `b`. |
| `BucketItems(groups, b)` | A `T[]` snapshot of that bucket. |
| `ItemAt(groups, b, i)` | The item at position `i` in bucket `b`. |
| `AddItem(groups, b, item)` | The groups with one item appended to bucket `b`. |
| `SetItem(groups, b, i, item)` | The groups with one existing item replaced. |

Close the generic type inside the consumer. For an interface to another
module, use an ordinary record such as `Sorter.Queue` with a field of
type `Ticket[]`. The field keeps its element type, including the nested
`string[]` on each ticket. The [typed .NET checks](../../../Experiments/ArrayChecks/TypedBuckets.cs)
also exercise this boundary across two pinned modules, visit limits and
independent mutable copies of a repeated ticket.

Each array and each enclosed column is subject to the
[array limits](../../../Experiments/ArrayChecks/README.md). Replacing
a variable-length row can require copying later bytes. This API makes
no constant-time update guarantee.
