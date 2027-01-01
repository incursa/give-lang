# Look up names and build trees

The [local reference example](LocalReferences.gv) reads the Give frontend's
postorder rows, constructs a tree and visits its children in source order.
The [packing example](Packing.gv) uses the same tree and scope operations
to price a carton and its contents.

## Remember the first occurrence

Import `Indexes` from [IndexedDictionary.gv](../../examples/collections/IndexedDictionary.gv).
Start with `EmptyIndex<string, int>()`. To keep the first token position for
each spelling, use the result of one search.

```give
var entry = EnsureEntry(OpenName<int>(spellings, tokens[at].text), at);
var id = EntryPosition(entry);
spellings = EntryTable(entry);
```

`EntryPosition` returns the zero-based insertion position or `-1` for an
unfilled miss. `EntryTable` returns the immutable table that owns the entry.
`EnsureEntry` fills a miss in a new table. A hit keeps the existing value
and skips the initializer. Use `SetEntry` to overwrite a value instead.
The same operations accept entries from `OpenIndexed` and `OpenWord`.

Positions stay stable as the table grows. Keep the corresponding table
with each identifier. Two branches of an earlier table can assign the same
position to different keys. The [interning checks](InternCases.gv) include
`Aa` and `BB`, which share a routing code and have distinct positions.

## Look up a local name

Import `Give.NameTables` from [NameTable.gv](../../examples/collections/NameTable.gv).
Both the key and the value can be user records. The key needs equality for
searches. The value needs no equality declaration.

```give
var outer = DefineName(NewNames<string, int>(), "fee", 12);
var inner = DefineName(EnterScope(outer), "fee", 0);
var local = Lookup(inner, "fee");
var restored = Lookup(LeaveScope(inner), "fee");
```

Here `local` is zero and `restored` is 12. Both snapshots remain readable.

| Operation | Behavior |
| --- | --- |
| `ScopeDepth`, `EnterScope`, `LeaveScope` | The root is level zero. Leaving it fails with `Contract`. Each new level starts empty. |
| `DefineName`, `ReplaceLocal` | Add once or update an existing local. A duplicate definition or an update of an inherited or missing key fails with `Contract`. |
| `Lookup`, `LookupOr`, `NameLevel` | Use the nearest visible declaration. A miss gives `Contract`, evaluates the fallback or returns `-1`, respectively. |
| `LocalCount`, `LocalNameAt`, `LocalValueAt` | Enumerate just this level in insertion order. Positions start at zero. Out-of-range reads give `Bounds`. |
| `TrimNames` | Copy the active prefixes when a long-lived snapshot would otherwise retain slots from a larger scope. |

The table scans the live rows backwards. Defining or replacing a local
searches only the current level. Leaving a level rewinds the live count.
A sibling reuses vacant rows. For large spelling sets, use the indexed
table above to compare names once per occurrence and use the resulting
identifiers as scope keys. [Slot maps](Slots.md) accept these IDs directly
and can assign a new value to an inherited binding.

## Build a tree from postorder rows

Import `Give.Forests` from [Forest.gv](../../examples/collections/Forest.gv).
Append each child before its parent. Each append adds one node whose
identifier is the old `NodeCount`. The last argument gives the number of
completed roots that become the new node's direct children.

```give
var left = AppendNode(NewForest<int>(), 10, 0);
var both = AppendNode(left, 20, 0);
var tree = AppendNode(both, 30, 2);
var root = SingleRoot(tree);
var right = NodeAt(tree, ChildAt(tree, root, 1));
```

The root has identifier 2 and `right` is 20. The earlier `both` still has
two roots. `RootCount` and `RootAt` enumerate unfinished groups from left to
right. A negative child count, a count greater than the available roots,
or calling `SingleRoot` with zero or multiple roots gives `Contract`.

`ChildCount` and `ChildAt` use each node's own range of children. Invalid
node, root and child positions give `Bounds`. `NodeValues` returns all the
payloads in postorder. `SetNode` replaces one payload and preserves the
edges and positions.

A subtree occupies `SubtreeSize` rows from `SubtreeStart` through its node,
inclusive. `AppendSubtree(target, source, node)` replays those rows into
the target and assigns fresh positions in that result. Copying a subtree
visits its nodes and edges and needs no recursive calls.

`ReplaceSubtree(target, node, source, replacement)` substitutes one whole
subtree for another. It rebuilds the result in postorder. The prefix
keeps its positions, and later rows shift by the difference in subtree
sizes. Read their positions from the new snapshot. The source and target
can be the same snapshot, even when one occurrence contains the other.
The builder copies payloads as supplied. The caller owns any positions
stored inside a payload.

## Exercise the callers

Run the following from the checkout root with a .NET SDK targeting .NET 10.

```sh
dotnet build Experiments/DictionaryExamples -c Release -m:1
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter passes
```

Use `intern`, `scopes`, `forest`, `types`, `frontend` or `packing` in place
of `passes` to run one group.

The [frontend check](LocalReferenceChecks.cs) calls the fixed
[Give parser](../SelfHosting/Parser.gv) through [Frontend.main](../SelfHosting/Frontend.gv).
The host decodes the parser's JSON rows into typed reductions. Give reads
the original source through [Tokens](../SelfHosting/Assemble.gv), builds
the tree and walks it using an explicit stack. The example covers function
parameters, block locals and simple name uses. It records the first token
of each spelling before visiting the initializer and publishes the local
after visiting it. For `var x=x;` the right-hand name has a spelling number
but cannot yet see the new declaration. Missing names get declaration and
level `-1`. Crossing a function boundary retains spelling numbers and
discards the old parameters. The example leaves language binding and
diagnostics to the compiler.

The edit example swaps `(1)` and `1+2` in a return statement. Both
expressions cover three tokens, so enclosing token ranges still apply.
The check compares the entire edited sequence of reductions with a fresh
parse in both directions. The example refuses an edit with a different
token interval.

The [packing check](PackingChecks.cs) prices two cartons. Each carton
contains three tins and a bottle inside a sleeve. An offer makes sleeves
free and lowers the bottle price. The total changes from 96 to 74 cents.
The original catalog remains available after leaving the offer scope.
