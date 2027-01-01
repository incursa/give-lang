# Publishing and recovering owned records

A Give v3 entry may return a concrete, nonempty record of owned fields. The
leaf types are `bool`, `int`, `long`, `bytes`, `text` and `lines`. [Nested concrete products](../RecordInputChecks/)
use scalar v8 through 16 levels and 64 leaves when no later operations are
required. The wide profile accepts layouts up to 32 levels with host-sized leaf vectors. Returning a borrowed
view requires an explicit `Retain` before constructing the record. The
process takes at most one built-in or concrete record input. Abstract views
cannot cross this boundary.

```gv
record Pair { int first; long second; }

PairResult main(int divisor) {
    return Attempt(Pair(7, 8 / divisor));
}
```

For input 2 the buffered CLI returns

```json
{"ok":true,"error":0,"value":{"type":"Pair","fields":{"first":"7","second":"4"}}}
```

For zero the second field fails. The first field never escapes.

```json
{"ok":false,"error":2,"value":null}
```

Returning `Pair` directly emits the inner object only. A demanded failure
then exits without printing a result. Numbers in the CLI payload are decimal
strings, bytes use base64 and lines are JSON arrays. The JS API returns
bigints, Uint8Arrays, strings and ordinary arrays. The .NET API returns a
`PublishedRecord` with the declared type label and a field dictionary.
Each published array is detached from its source and sibling fields.

## Demand and type identity

* A plain helper returning a record remains lazy by field. Publication and
  record `Attempt` demand the entire record in declaration order. A successful
  prefix cannot establish success. Checks include inherited requirements.
* `Recover(Pair(7, 8 / divisor), Pair(0, 0))` chooses the **whole** fallback
  on any recoverable failure. Even if a caller uses just the first field,
  it observes zero when the divisor is zero. Both operands must have the
  same concrete type. The fallback stays dormant on success.
* For record `R`, Give provides an opaque `RResult` constructor through
  `Attempt`. An existing type or function named `RResult` takes precedence
  in the declaring source and disables that spelling for record capture.
  Consumers cannot redeclare a module's implicit result type.
* Inspect `r.ok` or `r.error`, or use `Resolve(r, OnValue, OnError)`. The first
  handler accepts exactly `R`, the second takes an integer failure code, and
  both must return the same type. A demanded `r.value` on failure raises a
  contract fault. An unchecked default could violate the record's invariants.
  Existing scalar outcomes keep their own semantics.

## Recovery in a retained package

The [invoice example](../DeveloperPreview/Language.md#recover-a-record) keeps its outcome inside one unit. An exported function can use this pattern in a source import or a separately pinned library. The package can retain a private helper taking or returning `RResult`. A public signature needs a declared record or an owned scalar. A scalar program can still publish an implicit result directly as shown above.

The package compiler uses checked field projections and success prerequisites. It visits nested fields in declaration order. A failure in the first field can leave a later loop at zero visits. Work that is independently required, including an earlier ordered write, still runs. Ordinary operand joins inside one field keep their existing rules. The [demand checks](../ExpressionChecks/RecordDemandChecks.cs) compare both evaluators before and after specialization, including observer cancellation and iteration limits.

If the only consumers read `ok`, `error` or `value`, they can share one failure code and the original record. Access to `value` requires success. A result passed to another helper carries a private payload with unavailable fields masked on failure. The same success check prevents those fields from escaping. A user-declared record with fields named `ok`, `error` and `value` has ordinary field access.

The [import tests](../ExpressionChecks/RecordImportChecks.cs) cover private name collisions and old module bytes. The [serial cases](../ExpressionChecks/SerialRecoveryChecks.cs) distinguish a caught failure inside a helper from a failed argument or another serial statement. See [the module version rule](Modules.md#serial-call-compatibility) before rebuilding older sources.

## Scalar wire contract

A plan with Boolean values uses `give.scalar.v7`. Otherwise a record argument selects v6 and `give.scalar.v5` is required for `RecordError`, `RecoverRecord`,
`PublishRecord` or `PublishRecordResult`. Earlier operations retain their
previous schema. The internal `Pack` takes a snapshot for demand. The
error code and guarded payload refer to those same memoized producers.
`RecoverRecord` accepts two matching state layouts. It establishes no extra
range facts about the selected record.

A terminal publication carries a descriptor such as
`record.Pair.first.int.second.long`. An attempted result prefixes it with
`result.` and adds an integer error code before the ordered fields. The
reader verifies a unique label per field, identifier syntax (ASCII, 1–200
characters), arity and exact input type. Labels are data. They do not load
host types or certify the source of an untrusted plan. A forged but
well-typed graph can choose labels. The binder checks nominal identity
before projection. The graph must still fit 256 slots including publication. The older
scalar documents have a 1 MiB limit. The wide profile permits up to 16 MiB.

After building Library, RecordRunner and LanguageChecks in Release, run
`dotnet Experiments/LanguageChecks/bin/Release/net10.0/LanguageChecks.dll`
and `python3 -B Experiments/LanguageChecks/unified.py`. These cover checked and
proof-guided execution, detached arrays, module name conflicts, unused
fallbacks, overflow, replay, forged layouts and CLI parity with JavaScript.
