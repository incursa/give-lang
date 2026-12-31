# Group records by a runtime key

[Orders.gv](Orders.gv) reads four-byte orders and updates four fields for each store in one pass over the input. The first two bytes contain a big-endian store number in the low ten bits. The third byte holds the quantity in its low five bits. The fourth holds the price per item. A store can reappear anywhere in the stream.

```give
for (var j = 0; j < ByteCount(data) / 4; j++) {
    var order = ReadOrder(data, j * 4);
    var key = order.store;
    groups = ReplaceAt(groups, key, Include(groups[key], order));
}
```

The surrounding loops initialize 1,024 stores to zero and serialize them in key order. Each store gets four little-endian integers for order count, item count, total revenue and largest order value. Absent stores retain all four zeroes.

## Try it

From the checkout root with the .NET 10 SDK, run the following commands.

```sh
work=$(mktemp -d)
./give package --entry Warehouse.main Experiments/ArrayFusionChecks/Orders.gv > "$work/orders.json"
./give publish-arrays "$work/orders.json" jit "$work/orders"
printf '\000\001\002\005\000\001\003\006\000\002\001\007' > "$work/sample"
dotnet "$work/orders/GiveArraysApp.dll" "$work/sample" "$work/result"
python3 -c 'import struct,sys; print(struct.unpack_from("<4i",open(sys.argv[1],"rb").read(),16))' "$work/result"
cat "$work/orders/api.json"
```

Store 1 sold two items at 5 and three at 6. The answer is `(2, 5, 28, 18)`. For Native AOT with the platform build tools, use `./give publish-arrays "$work/orders.json" aot "$work/native"` and run the resulting executable directly. A partial order violates the Give precondition before any worker starts.

## What the CPU compiler proves

The [analysis](../Computation/GroupedRows.cs) expands pure helpers in the verified package and follows record projections. Identical key expressions can share a computation across fields. The inlined and helper-based orders tests generate identical DLL bytes from different packages.

* This path accepts a closed bytes entry with whole records of constant stride from 1 to 64 bytes. It requires a dense, zero-initialized array of 1 to 4,096 groups with two to eight nonnegative integer fields. Group IDs come from the input. Capacity is fixed at compile time.
* Each update reads and writes the same key and combines its own prior field with a bounded expression of the current row by addition, minimum or maximum. A zero-seeded minimum stays zero. The compiler bounds the key, intermediate arithmetic and each encoded output byte. For orders, even 262,144 maximum-value orders at one store total 2,072,248,320, within a signed integer.
* The [emitter](../Library/Cil.GroupedRows.cs) shares expressions such as quantity times price. It combines groups of four fields with vector operations and handles remaining fields individually. The vector lanes represent fields of the same record. The runtime can execute the same DLL with hardware intrinsics disabled.
* Each worker gets its own table. During the first 64 records of its range it holds the last group in locals. At least eight consecutive-key hits keep this strategy. Fewer hits trigger one flush and direct indexed updates for the remaining records. This samples actual work once. Later changes in the key distribution can affect speed.
* The scheduler uses up to four whole-record ranges. The caller merges the private fields after all ranges finish. A proven little-endian layout permits a block copy on matching machines. Other layouts evaluate the output expressions. The manifest records the proof bounds and table size under `groupedReduction`.

[Telemetry.gv](Telemetry.gv) uses three-byte samples, 37 keys computed by addition and remainder, two fields and a custom two-byte encoding. [The tests](groups.sh) also exercise mixed vector and scalar fields, checked and prepared execution, concurrent invocations, empty input and 1 MiB inputs. They require refusal before emitting files for unsafe or unsupported forms including cross-field dependencies, a mismatched read key, potential overflow and explicit serial order.

These bounds belong to the experimental CPU deployment path. The saved computational model stays unchanged. Sparse or growing key sets, arbitrary record reducers and variable-width records need other implementations.
