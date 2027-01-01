# Look up a scoped value by ID

Import [Give.SlotMaps](../../examples/collections/SlotMap.gv) when keys
already have consecutive IDs. A parser can [intern each name](Builders.md#remember-the-first-occurrence)
once and retain that ID across many scopes. Register one slot for every
new spelling. A lookup then reads the row for that ID directly.

```give
var ids = RegisterSlot(RegisterSlot(NewSlotMap<int>()));
var root = BindSlot(BindSlot(ids, 0, 11), 1, 22);
var inner = BindSlot(EnterSlots(root), 0, 33);
var changed = AssignSlot(inner, 1, 44);
var restored = LeaveSlots(changed);
```

| Snapshot | ID 0 | ID 1 |
| --- | ---: | ---: |
| `root` | 11 | 22 |
| `inner` | 33 | 22 |
| `changed` | 33 | 44 |
| `restored` | 11 | 44 |

Binding ID 0 in the inner scope hides the outer value until that scope
ends. Assigning ID 1 changes its existing row. That row still belongs to
the outer scope. The original snapshot remains readable.

## Keep IDs and row positions separate

- `SlotCount` gives the next ID. `RegisterSlot` adds that ID without a
  binding. Registrations persist through scope exit. Pass an ID in the
  range from zero through `SlotCount(table) - 1`. Others give `Bounds`.
- `SlotPosition` and `SlotLevel` return the current row and scope level.
  Both return `-1` for an unbound ID. `SlotValue` requires a binding.
  `SlotOr` evaluates its fallback only for an unbound ID.
- `BindSlot` rejects a second binding of the same ID at the current
  level. `AssignSlot` requires an existing visible binding. Both mistakes
  and a missing required value give `Contract`.
- `SlotDepth` starts at zero. `EnterSlots` opens an empty level.
  `LeaveSlots` closes the innermost level. `RewindSlots` keeps the
  requested level and its ancestors. Leaving the root or requesting a
  depth outside the current chain gives `Contract`.
- `BindingCount` includes hidden outer bindings. `BindingIdAt` and
  `BindingValueAt` read these rows in declaration order. A position
  outside this live prefix gives `Bounds`. A later sibling can reuse a
  vacated row, so keep row positions with the snapshot that supplied them.
- `TrimSlots` copies the live prefixes when older scopes have left
  unused storage. It preserves IDs, binding positions and shadow links.

Rewinding walks the departing declarations backwards, restoring the
previous row for each ID. It skips empty levels and does no search over
surviving declarations. These are loop-visit properties. They don't
measure the cost of storing immutable arrays on a specific target.

## Share inventory across stations

[StockRooms.gv](StockRooms.gv) binds a stock record for each product in
a common pool. Each station can supply its own stock for some products.
Picking one of those items records a ticket against the station's supply.
Other picks update the pool. Closing the station discards its overrides
and preserves the pooled changes. The report includes the initial pool,
each station's leftovers and the final pool, with tickets in pick order.

Run the [slot checks](SlotChecks.cs) and [stockroom checks](StockRoomChecks.cs)
from the repository root with restored Release dependencies.

```sh
dotnet build Experiments/DictionaryExamples -c Release -m:1 -nr:false --no-restore
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter slots
```

The integer cases compare exact visit limits and one visit less in
checked, prepared and generated CIL execution. The stockroom example
uses both source and pinned imports and compares nested outputs with
a shared array and separate per-station dictionaries.

## Trace local bindings through the parser

[LocalSlots.gv](LocalSlots.gv) reads the fixed Give parser's postorder
reductions. It uses a forest to find the first row of each function or
block. Opening the scope there lets it visit a local's initializer before
introducing the local. A counted loop binds its read-only index after the
bound expression and removes it when the loop ends.

The caller uses the indexed dictionary for spellings and the slot map for
active declarations. The library permits nested overrides. This caller
rejects a second live declaration of the same name, as the language
requires. A sibling can reuse a slot after the first block ends.

Each triple in [BrowserLocals.json](BrowserLocals.json) records the live
row, the declaration's ordinal and the number of assignments to it so far.
The walk visits the source once, including both arms of a branch. A loop
body contributes its writes once, regardless of its runtime trip count.
These rows describe lexical bindings. The emitter assigns its own storage.
The example covers simple local names, parameters, blocks, branches,
counted loops and direct assignments. It doesn't check operand types or
generate code.

The [local checks](LocalSlotChecks.cs) compare the expected trace and
the first rejected name with both the source and pinned libraries. They
also compile each original input with the reference compiler, checking
diagnostic codes on refusals and running accepted programs through the
checked, prepared and generated CIL paths.

```sh
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter locals
```

The [browser checks](BrowserLocals.mjs) pass the same original inputs to
the [trusted browser compiler](IdSets.md#compile-with-an-offline-browser-compiler).
They check results, runtime failures and diagnostic offsets. A rejected
input must produce no program bytes. Use the command for the corresponding
compiler build.

```sh
node Experiments/DictionaryExamples/BrowserLocals.mjs ./compiler-output
node Experiments/DictionaryExamples/BrowserLocals.mjs ./compiler-output --standalone
```
