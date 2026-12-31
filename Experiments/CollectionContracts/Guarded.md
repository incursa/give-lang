# Selecting tickets with guarded foreach

Both examples import the unchanged [Series library](../ArrayExamples/Series.gv).
They keep the arrays inside Give and expose text results to callers.

[Dispatch](RouteFilter.gv) checks each ticket's own route. Exact matching
preserves arrival order, zero and duplicates. The [route caller](RouteQuery.gv)
returns `[17][0][17]` for `dock`, `[8]` for the empty key and an empty
string for `Dock` or an empty source.

[Picking](Picking.gv) receives three batches for bays 4, 7 and 4. The
[generic helpers](SelectBatch.gv) work with both labels and quantities.

* `AppendMatchingBatch<T>` extends an existing series only when the supplied
  batch key equals the requested key. All items in that batch share a key.
  No predicate or field access on `T` is required.
* `FirstItems<T>` keeps appending until the result reaches the requested
  capacity. The public callers reject a negative capacity with `Contract`.
  Reaching capacity stops appends. The loop still visits the remaining items.

The [scanner](PickQuery.gv) asks for a list or its quantity total. At bay 4,
capacity 3, the first two matches come from the first batch and the third
comes from the last batch. The list is `[oak][🎸][oak]`. Quantities 0, 3 and
7 sum to 10. The two generic helpers are private to the Picking namespace
and shared across files. A mixed-key source still needs a per-row check
such as the concrete ticket filter.

Run from the repository root with .NET 10 and Python 3.

```sh
dotnet build Experiments/Library -c Release -m:2 -nr:false
dotnet build Experiments/RequestHost -c Release -m:2 -nr:false
python3 -B Experiments/CollectionContracts/guarded.py
```

The script creates temporary project manifests, verifies the Series pin and
compares each source package byte for byte with its fully pinned counterpart.
It executes the retained package and standalone scalar link in both checked
and ordinary modes. Dispatch visits each input and each match. Picking
visits all five inputs, then all matches, then the selected prefix. Each
positive budget also runs one visit short and must yield `IterationLimit`
without any partial result. Visit counts describe loop demand only.

On the original .36 compiler, add `--baseline`. The script confirms
`GV2082` for the generic guarded statement. In a temporary copy it changes
only the two assignments to conditional expressions with an unchanged
accumulator on the false branch, then runs the same oracle.
