# Offline Data Lab

From the repository root with the .NET 10 SDK and Node.js, run

~~~sh
sh Experiments/DataLab/build.sh
~~~

Open `tmp/data-lab/index.html` directly. The file embeds the five [shared examples](../Data/examples) and [a quote with an unguarded rate conversion](examples/outside.msf), each program’s source, graph and Wasm, and the [text](../Text/browser.js) and [data](../Data/browser.js) hosts. The page runs locally with no server. Source is the input text supplied to the compiled program. The left panel displays the corresponding read-only program. To change the program itself, edit its source file and rebuild.

## Compare demand policies

Select **Quote · Parse outside**. Both the read and the potentially failing conversion precede the branch. Only the bulk calculation uses the parsed rate. Enter Source `4`, Rate `bad` and Delay `900` with **Fail read** off. Press **Run**. Changing the policy reruns the same program and inputs.

| Demand | Supplier and conversion | Result and scope |
| --- | --- | --- |
| Deferred (default) | Neither starts. Their only use is in the other branch. | Publishes 48 and succeeds. |
| Prefetch | The read starts early. The unneeded read receives a stop request. The fallible parse stays deferred. | Publishes 48 and succeeds after cancellation is acknowledged. |
| Eager | Both are enabled outside the branch. The supplier returns bad, then the parse fails. | Publishes 48 before the conversion fails. The value survives the failed run. |

Try Source 10. The result now needs the parsed rate, so every policy fails with bad and returns 140 with Rate 13. All three policies honor guards and serial prerequisites. Eager does not force operations in an unselected branch.

**Waiting for result** means nothing has been published. **Observing remaining work** means the value is available but a failure can still change the scope outcome. **Drained** means provider cleanup and execution have settled. A live count is a count of retained values, not a count of running operations.

## Other runs

| Example | What to try | What to look for |
| --- | --- | --- |
| Quote · Parallel | Start with Source 4, Rate 13 and Delay 900 ms. | Deferred skips the supplier. Prefetch publishes 48 before requesting cancellation. Eager observes the supplier while the guarded parse stays skipped. |
| Quote · Serial | Use the same settings with Fail read on. | ParseInt needs the supplier to succeed first. Its failure blocks the result even under Deferred. |
| Postage · Two suppliers | With Prefetch, Rate 13, Delay 900 ms and Fail read off, select Show cancellation. Then add Tokyo on its own line and press Run. | Oslo and Lima cost 43 after trimming and deduplication. Both suppliers start. Only bulkRate cancels. With three distinct destinations both reads finish and the result is 52. |
| Inventory | Enter lines with duplicates, spaces and blanks. | Inspect each line count and the final number of distinct cleaned entries. |
| UTF-8 · Hex | Enter 🚀é. | The result has 6 on the first line and f09f9a80c3a9 on the second. The bytes node shows just its size. |

Every supplier uses the same rate, delay and failure setting. Changing examples runs the selected program. Editing other settings clears stale history until you press Run. If a previous run is still active its local timers finish independently. Its events, errors and report cannot update the new view.

## Inspect one execution

- Drag the slider, choose an event, or step with the arrow buttons. History shows state at that event. Latest follows the running program again. Play advances through recorded events at a fixed pace without reissuing reads. History navigation leaves the live execution running.
- Click an operation or one of its linked inputs. The inspector shows its type, source location, helper calls, prerequisites, recorded events and preview. Click a mapped expression repeatedly to cycle through overlapping nodes. Line and column positions are one-based and count UTF-16 units. Hover over a location for the zero-based half-open offset range.
- Inputs carry values. Select needs its predicate and the chosen alternative. A guard names the required branch. After success requires a predecessor to have succeeded or been skipped. A skipped node never started. A read marked stopping has received a cancellation request. A canceled read has acknowledged it. A blocked node lacked a required value or successful prerequisite.
- Live counts retained successful slots at each event. Peak is the maximum so far. History stores bounded previews even after slots are released. Publication exposes the result while outstanding work may still finish or fail. Drain ends the scope.

## Inspect as data

**Run JSON** opens after drain and always contains the whole completed run, including when browsing an earlier position. **Copy JSON** attempts clipboard access and otherwise selects the text for manual copying. The trace includes the program, previews and published value. Review it before sharing.

The JSON follows the CLI `inspect` shape with `source`, `graph`, `demand`, `report` and `explanations`. Each explanation has an event index, node ID, English reason and direct dependency IDs. Indices are zero-based in the file and one-based in the slider. Guard polarity and success edges remain in the graph. Select lists its predicate and chosen operand when known. The browser derives the reasons from event prefixes and typed edges, using the exact integer predicate previews. The CLI records its reasons during execution. A predicate can still explain a skipped branch after its value has been released, even at Live 0. Compare them on a concrete run with

~~~sh
printf 4 | dotnet Experiments/Data/bin/Release/net10.0/Monad.Data.dll inspect \
    Experiments/DataLab/examples/outside.msf --rate bad --delay 900 --demand eager
~~~

The command above deliberately exits 2 after emitting a trace with result 48 and a failed scope.

## Verify

After building, run with Playwright and Chromium available

~~~sh
node Experiments/DataLab/browser-test.cjs
~~~

Set NODE_PATH to the containing node_modules directory if needed. CHROMIUM can point to an existing Chromium executable. Set SCREENSHOTS to an existing directory for desktop, mobile and Postage screenshots.

The test opens the standalone file offline, counts real Wasm calls, compares history positions and complete JSON with CLI inspect across all policies, and checks source mappings, errors, publication, cancellation, stepping during a live read and responsive layouts. For the three-destination case it compares both read outcomes and the result without requiring equal-delay suppliers to settle in the same order. No real network provider is involved.
