# Static data explanations

Send `monadsharp/explainData` after full document synchronization. Unsaved buffers work.
For `text main(text source){var ignored=Unhex(source);return source;}` at version 7, a request on the conversion looks like this.

```json
{
  "jsonrpc": "2.0", "id": 4, "method": "monadsharp/explainData",
  "params": {
    "textDocument": {"uri": "untitled:example.msf", "version": 7},
    "position": {"line": 0, "character": 35}
  }
}
```

This fragment of `result` shows why deferred execution can return even malformed hexadecimal input unchanged.

```json
{
  "uri": "untitled:example.msf", "version": 7, "profile": "data",
  "complete": true, "diagnostics": [], "matches": [1],
  "graph": {
    "result": 0,
    "nodes": [{
      "id": 1, "op": "Unhex", "kind": "bytes", "inputs": [0],
      "guards": [], "after": [], "callSites": [],
      "span": {"start": 35, "length": 13, "end": 48},
      "demand": "unused", "settlementRequired": false,
      "dependencies": [{"id": 0, "role": "input", "required": false}],
      "reason": "No dependency path from the result."
    }]
  }
}
```

## Snapshot and locations

- Use the exact open URI and integer version. A stale version returns `-32801`. A closed document or invalid position returns `-32602`. Discard replies after further edits.
- `position` is optional. Positions and half-open spans use zero-based UTF-16 units. `matches` lists slot IDs for the most specific site, including repeated helper expansions. It is empty without a match. `context` is null without a position. Otherwise it carries the offset, enclosing function and binding, symbol and lexical references when available.
- `complete` means a verified data graph exists. Straight-line text programs accepted by Data also use `profile: "data"`. Legacy helper-name collisions can retain `"text"`. Integer programs use `"integer"`. On incomplete or unsupported snapshots, `graph` and `input` are null and `matches` is empty. Use the current LSP `diagnostics` and lexical context.
- `input` describes source slot 0. Other slots use `graph.nodes[id - 1]`. Each includes a source `span`, LSP `range`, outermost-first `callSites` spans, nullable `literal` and `resource`, and kind `text`, `int`, `bytes` or `lines`.

## Demand and bounds

`basis` describes initial result demand before predicate evaluation. `required` means unconditional demand, `possible` depends on a pending choice or guard, and `unused` has no path from the result. Even a shared operand of both alternatives can remain possible until selection. Prefetch can start eligible candidates and eager execution roots every enabled operation. Use runtime events for actual execution.

Each dependency has a producer `id`, a `role` and a boolean `required` for that edge. Repeated operands retain their positions. Roles are `input`, `condition`, `then` (nonzero), `else` (zero), `guardTrue`, `guardFalse` and `after`. Signed guards use positive IDs for true and negative IDs for false. An `after` edge accepts success or a skip. Guarded work can have `settlementRequired: true` while its value remains conditional.

Limits are 256 operations plus slot 0, 128 caller levels and 1,024 expanded bindings. Diagnostics stop at 100 plus a count notice. Context references stop at 100 with `referencesTruncated`. No providers run during this request.
