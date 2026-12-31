# Index a table by a small ID

Use [IdSets](../../examples/collections/IdSets.gv) for up to 32 known IDs.
For example, a parser can keep one bit per token kind and store actions
only for the kinds accepted in a state. A warehouse can use the same
operations to track occupied bays. The order is always ascending by ID.

```give
var accepted = AddId(AddId(SingleId(31), 2), 7);
var slot = FindId(accepted, 7);
var token = IdAtOr(accepted, slot, -1);
```

This set contains 2, 7 and 31. The slot for 7 is 1. Adding 4 to a new
version moves 7 to slot 2. Keep the set and any parallel values together
when changing membership, as in the [action row example](ArrayEdits.md).

* An `int` holds the bits. Zero is empty, `-1` contains every ID and the
  sign bit represents 31. All 32-bit patterns are valid sets.
* `SingleId`, `AddId`, `RemoveId` and `HasId` operate on a single ID.
  Adding a present ID or removing an absent one leaves the set unchanged.
* `UnionIds`, `CommonIds` and `ExceptIds` return union, intersection and
  left difference. `IdCount` counts members in the two unsigned halves.
* `CountBefore` counts members smaller than the ID, giving its insertion
  slot even on a miss. `FindId` returns that slot on a hit and `-1` on a miss.
  An ID outside 0 through 31 gives `Bounds` in every operation taking an ID.
* `IdAtOr` takes a zero-based slot. It returns the caller's fallback for
  a negative slot or one at or beyond the member count. A valid slot takes
  five splits to locate its ID.

## Run the checks

The [Give caller](IdSetCases.gv) imports the set as a library.
[IdSetChecks.cs](IdSetChecks.cs) selects the same entry in the source and
pinned packages, compares the bytes and checks signed masks, slot lookup,
invalid IDs and wrong argument types.

```sh
dotnet build Experiments/DictionaryExamples -c Release -m:1 -nr:false --no-restore
dotnet Experiments/DictionaryExamples/bin/Release/net10.0/DictionaryExamples.dll --filter ids
```

## Compile with an offline browser compiler

The [WebAssembly check](BrowserIdSets.mjs) takes the artifact directory
from a trusted compiler build. Supply the matching `compiler.wasm`,
`offset.wasm`, `BrowserWasm.mjs`, `compiler.mjs` and `playground.mjs`
together. The check executes JavaScript from that directory.

```sh
node Experiments/DictionaryExamples/BrowserIdSets.mjs ./compiler-output
```

For the import-free compiler, use a trusted directory containing
`give-compiler.wasm`, `BrowserWasm.Standalone.mjs` and `playground.mjs`.
Select it explicitly for either collection check.

```sh
node Experiments/DictionaryExamples/BrowserIdSets.mjs ./compiler-output --standalone
node Experiments/DictionaryExamples/BrowserCalls.mjs ./compiler-output --standalone
```

The standalone check rejects compiler imports. Missing artifacts or an
unrecognized option stop the check without switching compiler paths.

The single-file input keeps the library intact. It appends the caller's
functions after removing its namespace and import. This checks the
integer operations in the browser compiler's source subset. Module
imports and pinning are covered by the .NET checks above. The loader
checks the emitted program's imports and exports. The test compares its
results and failures with an independent array of IDs, then requires a
diagnostic and an empty image for a Boolean passed as an ID.
