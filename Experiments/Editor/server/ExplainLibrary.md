# Library preview over stdio

Send `monadsharp/explainLibrary` after `textDocument/didOpen`. For a single
`.msf` source the active buffer suffices. With multiple sources, supply all
snapshots in the same request. The server validates manifest paths without
opening files, following project imports, loading assemblies or running
providers. The client pairs each source with its path and URI.

For a buffer containing `lines Quote(text key, int n){var rows=Fetch(key,n);return rows;}`,
send these request parameters. `manifest` is the raw JSON string.

```json
{
  "textDocument": { "uri": "untitled:Quote.msf", "version": 3 },
  "manifest": "{\"assembly\":\"Shipping\",\"type\":\"Acme.Shipping\",\"sources\":[\"Quote.msf\"],\"exports\":[\"Quote\"],\"clrImports\":[{\"name\":\"Fetch\",\"input\":\"text\",\"secondInput\":\"int\",\"output\":\"lines\",\"effect\":\"read\"}]}"
}
```

## Supplying multiple sources

This example calls `Rate` in a second buffer. The array order can differ
from the manifest's source order.

```json
{
  "textDocument": { "uri": "untitled:Quote.msf", "version": 3 },
  "manifest": "{\"assembly\":\"Shipping\",\"type\":\"Acme.Shipping\",\"sources\":[\"Quote.msf\",\"lib/Rate.msf\"],\"exports\":[\"Quote\"]}",
  "sources": [
    { "path": "lib/Rate.msf", "uri": "file:///lib/Rate.msf", "version": null, "text": "int Rate(int n){return n;}" },
    { "path": "Quote.msf", "uri": "untitled:Quote.msf", "version": 3, "text": "int Quote(int n){var x=Rate(n);return x;}" }
  ]
}
```

Each manifest path must appear exactly once, with identical spelling, a
distinct URI, an integer version or `null` for unversioned content, and the
full text. The active URI, version and text must match the open document.
Other snapshots are authoritative for this request only. They do not update
open documents. The client must discard results when any dependency changes,
including an unversioned file whose path stays the same.

With explicit `sources`, the response echoes `{path,uri,version}` entries in
manifest order after manifest validation. Exports, calls, helper sites,
arguments and source diagnostics carry `uri`, `span` and `range` relative to
the indicated file. Each file parses independently before binding, so an
unfinished declaration stays in its file even at EOF.

On success, `definitions` lists all source functions in declaration order.
Each entry contains `name`, `uri`, `span`, `range` and `uses`. Each use has its
own `uri`, `span` and `range`. These locations cover only the identifier.
Calling a helper twice does not duplicate the lexical uses inside its body.
Builtins and CLR imports have no source definitions. On failure `definitions`
is empty. Omitting `sources` preserves the original single-buffer response.

## Reading the result

The result echoes `uri` and `version`. Discard it if either the buffer or the
supplied manifest has changed. Reusing the document version with a different
manifest performs a fresh analysis.

* `imports` lists every declared callback in manifest order. Each carries
  `name`, `input`, optional `secondInput`, `output`, `effect` and the C# parameter
  `signature`. The example produces `Func<string, int, CancellationToken, Task<string[]>>`.
  Unary signatures omit `secondInput`. Both `read` and `ordered` callbacks receive
  a cancellation token and return a task. `pure` callbacks are synchronous.
  An `ordered` import requires a `resource` identifier. The other effects omit it.
* `exports` follows manifest order. Each entry has `name`, declaration name
  `span` and `range`, `parameters` with `name` and `kind`, `returnKind`, `isAsync`,
  `imports` (used callback names in manifest order) and `calls`. Static calls
  include guarded or potentially unused work. No entry promises execution.
* Each call gives its export-local node `id`, callback `name`, `effect`, invocation
  `span` and `range`, `after` prerequisite IDs, signed `guards` (positive requires
  nonzero, negative requires zero), `callSites` and `arguments`. Successful
  settlement or a guard skip satisfies a prior prerequisite. Helper sites give
  `name`, `span` and `range` from outermost to innermost. A direct call has `[]`.
  The same helper body can yield distinct call IDs and paths.
* Arguments carry zero-based `index`, one-based producer `slot`, `kind`, `span`
  and `range` in source order. The host token has no source argument. Spans use
  `{start,length,end}` with an exclusive end. LSP ranges have `start` and `end`
  positions with zero-based `line` and `character`. All offsets use UTF-16.

## Ordered callbacks

Each exported function that uses an ordered callback has `isAsync: true` and
a `roots` array of positive, export-local slot IDs. The first ID is the result.
The remaining IDs are the final calls for each ungrouped resource and each
`(resource, group)` pair, sorted by slot with duplicates and the result removed.
Roots are demanded together. Their array order does not schedule them. A root
can refer to a non-callback operation such as a constant. Exports without
ordered calls omit `roots`.

For an ungrouped ordered call, `previous` identifies the preceding slot on the
same `resource`, or `null` for its first use. This chain includes calls inside
helpers and mutually exclusive branches. All resource predecessors must
succeed or skip before the current call tests its signed guards. A failure
blocks the chain even if a later guard would have skipped the call. An enabled
call then checks `after` prerequisites.

In [Dialogue](../../Dialogue/Rules/Conversation.msf), `Pause` returns a
constant in slot 7. The terminal still writes the prompt, waits for a line
and writes the confirmation. The response includes this fragment with
unrelated fields omitted.

```json
{
  "name": "Pause",
  "isAsync": true,
  "roots": [7, 6],
  "calls": [
    { "id": 4, "name": "WriteLine", "effect": "ordered", "resource": "terminal", "previous": null },
    { "id": 5, "name": "ReadLine", "effect": "ordered", "resource": "terminal", "previous": 4 },
    { "id": 6, "name": "WriteLine", "effect": "ordered", "resource": "terminal", "previous": 5 }
  ]
}
```

## Grouped callbacks

An ordered import can declare `groups`, an array of 1–16 distinct ASCII
identifiers of up to 200 characters each. All imports on a given resource
must agree on whether they use groups. Both the import and each call retain
the declared group order. An example import and its preview signature follow.

```json
{
  "name": "AdvanceLeft", "input": "int", "output": "int", "effect": "ordered",
  "resource": "pair", "groups": ["left"],
  "signature": "ResourceMethod<Func<int, CancellationToken, Task<int>>>"
}
```

When `groups` is present, use `predecessors` for ordering. The field is always
an array, including `[]` when there are no earlier conflicts. `previous` is
always `null` in this case. Each group contributes its most recent slot on
that resource. The planner removes duplicates and sorts IDs numerically.
Ungrouped calls omit both `groups` and `predecessors`.

In [Cursors](../../ResourcePilot/Rules/Cursors.msf), `AdvanceBoth` has four
parameters. The two movements may overlap. The snapshot waits for both even
though neither movement supplies an argument. Here is the response fragment.

```json
{
  "name": "AdvanceBoth",
  "roots": [7],
  "calls": [
    { "id": 5, "resource": "pair", "groups": ["left"], "previous": null, "predecessors": [] },
    { "id": 6, "resource": "pair", "groups": ["right"], "previous": null, "predecessors": [] },
    { "id": 7, "resource": "pair", "groups": ["left", "right"], "previous": null, "predecessors": [5, 6] }
  ]
}
```

The provider binds its delegate through a `ResourceScope` owned by the shared
state. Within one invocation, all grouped methods on the same named receiver
must share a scope. Different receiver names require distinct scopes. The host
compares the provider and manifest groups as sets, and acquires all groups
together until the task settles. The preview reports declared requirements.
Only the host can check the actual provider's identity and group membership.

The separate CLI plan uses `monad.computation.v2` for the entire document if
any activity uses groups. Otherwise it retains `monad.computation.v1`. The LSP
preview exposes the grouped fields directly without a schema property.

## Failure and limits

On failure `complete` is false and `exports` is empty. A rejected manifest
also clears `imports` and yields `target: "manifest"`, `code: "InvalidManifest"`,
a `message` and `range: null`. Compiler diagnostics have `target: "source"`,
`code`, `message` and the compiler's range, including the start of the file
for a missing export. `diagnostics` contains the first 100 errors and
`diagnosticCount` gives the total. Preview diagnostics stay in the response.

The root manifest accepts up to 64 KiB of UTF-8 including an optional BOM,
1–256 distinct sources, no project imports, 1–64 exports and up to 16 callbacks.
Explicit source snapshots share a 1 MiB UTF-8 budget. Repeated location URIs
have a 16 MiB budget measured after JSON escaping.
The compiler allows 256 nodes per export and 128 levels of calls. Across the
response, repeated helper paths may contain up to 65,536 sites and 2,097,152
UTF-16 units of helper names. Request fewer exports if expansion exceeds
either bound. A stale active version or text returns JSON-RPC `-32801`.
The server rejects closed documents, missing, extra or duplicate snapshots,
malformed request parameters and excessive path expansion with `-32602`.

After installing the editor client's dependencies, run the stdio tests
from the checkout root.

```sh
dotnet build -c Release Experiments/Editor/server
node Experiments/Editor/tests/library.cjs Experiments/Editor/server/bin/Release/net10.0/Monad.LanguageServer.dll
node Experiments/Editor/tests/libraryMulti.cjs Experiments/Editor/server/bin/Release/net10.0/Monad.LanguageServer.dll
node Experiments/Editor/tests/libraryOrder.cjs Experiments/Editor/server/bin/Release/net10.0/Monad.LanguageServer.dll
node Experiments/Editor/tests/libraryGroups.cjs Experiments/Editor/server/bin/Release/net10.0/Monad.LanguageServer.dll
```
