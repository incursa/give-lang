# Offline plan viewer

Generate a single HTML file with Python 3.10 or later. Open it directly in a browser. No server, package installation or external assets are needed to view a plan.

```sh
python3 Experiments/PlanViewer/build.py FILE.json -o tmp/view.html
```

A selected `Lines` constant shows item count, framed bytes and UTF-8 payload bytes. The viewer leaves the strings out of this summary. The original Base64 is still embedded in the HTML. Each item uses a four-byte unsigned little-endian length followed by exactly that many valid UTF-8 bytes. Empty strings, embedded newlines and leading U+FEFF characters are preserved. The maximum is 65,536 items per literal.

A selected string shows its first 120 Unicode scalars as a quoted string, with counts for the full value in UTF-8 bytes, scalars and UTF-16 units. The builder validates the complete payload, including unused values, up to 1 MiB per body and 8 MiB across definitions for all literal text, raw bytes and framed lines combined. Try the [standalone terminal example](../PlanRunner/).

## Generate an input

From the repository root with the .NET 10 SDK, use the library CLI. Both raw plans and source-linked inspection documents work.

```sh
mkdir -p tmp
dotnet build Experiments/Library -c Release -m:1
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
dotnet "$cli" plan Experiments/ResourcePilot/Rules/Cursors.msproj.json > tmp/cursors-plan.json
python3 Experiments/PlanViewer/build.py tmp/cursors-plan.json -o tmp/cursors.html
dotnet "$cli" inspect Experiments/StreamPlanChecks/Rules/Encode.msproj.json --stream Encode > tmp/encode.json
python3 Experiments/PlanViewer/build.py tmp/encode.json -o tmp/encode.html
```

**Sharing.** The HTML contains the complete input, including every source snapshot and any extra metadata. Use the source-free `plan` command when sharing only plan structure. Source names inside the JSON are labels. The viewer never opens these paths.

## Consume the format

[plan.schema.json](plan.schema.json) describes both inputs in JSON Schema 2020-12. The `monad.inspect.v1` envelope embeds the unchanged execution document in `document`. Extract that field for [PlanDocument.Read](../Computation/PlanDocument.cs). Join `exports` by exact name, then join each `slots[].id` to `plan.steps[].activity.id` inside that export. The same slot number in another export has a different meaning.

The CLI hashes the UTF-8 encoding of the parsed source text without a BOM. Range offsets are zero-based UTF-16 units local to `sources[].path`. `callSites` lists outermost callers first. `cpu` describes scheduling. Optional [`cil` annotations](../Library/Cil.md#inspect-the-emitted-method) describe the scalar method that the compiler emits, its reason, the expanded size of the result and any inlining hint. For an async export the viewer distinguishes a verified sequence, two independent integer reads and the general scheduler. It links to the saved value, both independent reads or the operation that prevented a specialized implementation. The builder cross-checks the graph and storage counts against the plan. New sequences identify `cil.sequenceLayout` as `guard-runs`. The viewer checks the earlier per-instruction layout on older sequences and still accepts the original async frame without counts. `stream` is null unless the requested specialization validates. An invalid specialization fails before emitting JSON. The schema checks structure. Use the builder to check relationships and the computation reader to verify a plan before execution.

## Attach a measured stream

Generate a [rolling stream capture](../../Benchmarks/StreamTrace/README.md) and build a page with its matching inspection. The example runs the generated Encode entry point on six synthetic blocks. Its callbacks execute during capture. Viewing the HTML is completely offline.

```sh
sh Benchmarks/StreamTrace/run.sh tmp/stream-trace
python3 Experiments/PlanViewer/build.py tmp/stream-trace/inspect.json \
  --trace tmp/stream-trace/trace.json -o tmp/stream-trace/view.html
```

Replace `trace.json` with `truncated.json`, `failed.json` or `canceled.json` to inspect separate runs. Supply one drained `monad.stream.trace.v1` snapshot per page. The HTML embeds both files, including source text, thread IDs, sizes and timings. Use raw plans or older inspections without `--trace`.

- **Join.** The builder checks the inspection’s `planSha256` against its embedded document, then matches the capture hash, exact export name and stage slots. Preserve the original property order from the CLI. The digest covers the entire UTF-8 `PlanDocument.Write` output with LF line breaks and no trailing newline. The digest identifies plan content. It cannot authenticate the capture, tie it to a specific binary or distinguish source revisions with the same plan.
- **Timeline.** Each row is one zero-based input ordinal. Use the arrows or type an ordinal to move between groups of eight rows. All rows share an axis from the first recorded event to the last. Gray spans cover admission through release. Stage bars measure elapsed time between recorded events, including waits. Thread IDs identify individual events. Neither indicates CPU utilization. Narrow bars have a minimum visible width. Hover over an event for exact nanoseconds and bytes.
- **Evidence.** Select an event to highlight its plan slot and source. The dependency map remains static. The slot summary counts all matching events in this capture and lists phases for the selected ordinal. Only explicit transform skips count as skips. For a truncated capture every count covers the recorded prefix alone. Missing events have no inferred outcome. A failed or canceled commit can still be followed by releases during drain.
- **Bounds.** The separate trace limit is 32 MiB and 65,536 events. The builder checks sequence, monotonic timestamps, admission, stage lifetimes and release sizes. Only truncated prefixes can leave stages or admissions open. This checks the recording structure and does not replay or verify provider behavior.

## Follow an export

The initial selection is its result. Pick another export, search by slot number, operation, type or resource, or click a completion root. **Requires** links to producers and permission checks. **Used by** follows the same edges to consumers. The arrows next to the heading step through slot IDs. IDs reflect plan order.

- Ordered resource predecessors must succeed or skip before guards. A grouped operation can depend on several prior slots. For example, Cursors’ snapshot requires both moves. Groups on one receiver share its provider scope.
- A positive guard requires a nonzero predicate. A negative guard requires zero. Guards are tested in order. After dependencies require successful settlement or skip once guards allow the slot. Select uses the condition and only the chosen arm.
- Every completion root must settle. A guarded slot can settle by skipping. Even an unused ordered operation can constrain completion.
- Source links use the snapshot’s one-based line and column, with UTF-16 offsets. Select **Operation** or a caller from the outermost call inward. The excerpt highlights the exact range.
- Scalar CIL links identify the constraining operation or the first unreachable slot. Search for `unreachable` to list all slots outside the dependencies of the completion roots. For an `integer-regions` method, search for `shared` to see the producers that have per-call cache cells. A conditionally reachable operation can still be skipped during a call.
- CPU links show compiler eligibility and operands. They cannot tell whether the runtime actually forked. Stream links identify the per-item roles, decision polarity, method names, ordering and lifetime contract. No callback, generated assembly or embedded source is executed.

## Validation and tests

The builder accepts `monad.computation.v1`, grouped `monad.computation.v2`, string-bearing `monad.computation.v3`, byte-bearing `monad.computation.v4`, line-bearing `monad.computation.v5`, [columns, text ranges and array lengths](../ColumnModelChecks/README.md) in v6 through v8, and `monad.inspect.v1` up to 16 MiB, 64 exports and 256 slots per export. It checks references, guard visibility, ordered predecessors, completion roots, source coordinates and available source hashes. It cross-checks CIL slot references, result size, unreachable slots, CPU operand links and stream role wiring. This is structural checking. It cannot authenticate a document, prove the compiler mapped the correct expression, or predict runtime results. Extra inspection fields are tolerated.

Run `node Experiments/PlanBrowser/checkLines.cjs` from the repository root for shared Python and Node validation checks. Add `--browser` to check rendering and execution in offline Chromium with Playwright.

After the Release build above, run the model and adversarial tests with Node.js 20 or later. The fixtures use repository projects and temporary outputs under `tmp/`.

```sh
node Experiments/PlanViewer/check.cjs --model-only
```

For the browser suite, make Playwright available on the Node module path and optionally set `CHROME` to a local Chromium executable. Run `node Experiments/PlanViewer/check.cjs`. It uses an offline headless context. Tests compare compiler output to independent source, plan and API metadata, reconstruct legacy envelopes from the plan and API outputs, exercise raw v1 and v2 plans, verify UTF-16 highlighting and caller navigation, and reject malformed inputs.

Synthetic event fixtures exercise pagination, timestamp ties, skipped work, failures, partial and empty traces. Rejection tests cover invalid hashes, exports, slots and event lifetimes. To also check all four measured captures above against their recorded phase lists and source links, run the browser suite with the capture directory.

```sh
node Experiments/PlanViewer/check.cjs --recordings tmp/stream-trace
```

## Traversal timelines

Run from the checkout root after building Queens using its [prerequisites](../../Benchmarks/Queens/).
Both pages run offline. Open the saved HTML files to inspect intervals by thread,
choose a row or use the parent link to follow a subtree handoff.

```sh
sh Benchmarks/LogScan/run.sh --check
dotnet tmp/queens/build/bin/Queens/release/Queens.dll direct 12 1 4 --dynamic --trace > tmp/search-trace.json
python3 -B Experiments/PlanViewer/traversal.py tmp/search-trace.json -o tmp/search.html
python3 -B Experiments/PlanViewer/traversal.py tmp/logscan-trace.json -o tmp/ranges.html
python3 -B Experiments/PlanViewer/traversal-test.py tmp/search-trace.json tmp/logscan-trace.json
```

Each `monad.traversal.v1` scope records one enumeration or traversal. The
builder accepts the raw capture or a report with a `trace` field. A completed
subtree interval includes its local recursion. Its count excludes candidates
transferred to children. Range indices use absolute byte offsets and lengths.
A lease interval covers reservation through disposal, including consumer time,
and reports pooled index capacity in bytes. It overlaps index work. Never add
these intervals to worker times. Unindexed streaming includes consumer time.
The trace omits inputs, queue wait attribution, plan identity and CPU clocks.
Truncation retains the first recorded completions, possibly without their parents.
For performance comparisons omit tracing.
