# Inspect a parallel run

Use desktop VS Code with the .NET 10 SDK. For a focused tour on macOS open [debug.command](debug.command). It builds the extension, composes the brightness example and opens three integer apps, a text transformation and three mixed programs in a development window. For all examples, from the repository root run `sh Experiments/Editor/build.sh`, then open [the development launcher](try.command). With the installed extension, open this repository as a trusted folder. Integer app commands use the Apps project and an adjacent manifest. Mixed programs use the Data project with a saved source file and the input you select.

## Debug an incoming HTTP request

Use the [private folder kit](LocalHttp.md) on macOS. It opens a single local folder in its own VS Code profile. The [length service](../../examples/learn/Units.md#stop-inside-a-real-post) uses a nominal `Inches` record in the library and a pure `int main(int)` caller. Save both, choose **Give: Bind Library Consumer**, select the two files and use **Give: Debug Local HTTP** on the caller. An explicit command starts the loopback server. No workspace task or `launch.json` is needed.

Click **Give HTTP** in the status bar to copy a request for the current port. Paste into a terminal to send it. The response stays pending at each breakpoint. A stop shows a **completed** operation in one frame. The editor may select the starting caret. The frame supplies the expression range. **Operation** shows the POST number and value or original failure. **Evaluated operands** shows only the inputs already demanded. **Saved sources** includes lexical call sites, the entry, and the plan and source digests.

**Step Over** advances one evaluated operation, so the next stop may be on the same line or back at a constant. **Continue** resumes this POST until another breakpoint or the real response. Enable **Give fault at its source** to see first faults, including ones that `Recover` handles. Continuing a recovered fault can still return HTTP 200. **Stop** ends the session and closes the server. Disconnecting the waiting HTTP client abandons just that request. Save, bind again and restart after an edit.

The live host uses the checked evaluator. [Publishing compiled CIL](../Web/README.md) and [recording a separate scalar input](#replay-a-price-from-two-editable-files) are independent actions. Reverse stepping is available only on a recording. The installed 0.14.40 extension and the checkout task do not expose live HTTP debugging.

## Find a pending table lookup

In a trusted checkout with the matching development extension, [bind the supplier desk](../../examples/collections/inventory/bins/supply/README.md#inspect-both-zeroes-in-vs-code). After delivery choose **Give: Debug Local Request** for bin 2, confirm the reviewed lookup and observe an immediate zero. Stop it. Try bin 8 with the same table and pins. The request now waits at `Supplier(number)` in `Desk.gv`. Its frame carries the whole call range and **Providers** shows the start at line 9, column 42.

Choose **Give: Resolve Local Request…** to see another zero, this time from the table. Alternatively, cancel and finish cleanup. No breakpoint or HTTP listener is needed.

For [two pending calls](../../examples/collections/inventory/bins/supply/order/README.md#switch-between-the-two-pending-calls), choose **Give: Switch Pending Lookup…**. Select a lookup by occurrence and line. The editor moves to the outer call. **Providers** shows the shared supplier expression inside the helper. Switching leaves the request on hold and sends no additional lookup. Resolving answers the whole group.

The command appears for two or more verified pending locations in the initial batch. Each must be a distinct direct call or a call through one helper in the same editable file. If any path is ambiguous, deeper or inside a [pin](../LibraryDesk/README.md), the group stays unmapped. Edits, cancellation and resolution withdraw the locations. Replay never restores them.

## Follow a constant into the running program

Open [Squares.gv](examples/Squares.gv) with its [adjacent project](examples/Squares.gv.json) in a trusted local checkout. Save changes before recording. Set a breakpoint at the multiplication on line 5. Each replay command creates a fresh recording and opens the same VS Code debugger controls.

1. Choose **Give: Replay Compiler Evaluation**. Continue to `n * n`. The variables show the initializer `Baseline`, the evaluator and the operands `5, 5`. Continue to the frozen result 25 on line 8.
2. Choose **Give: Replay Scalar Trace** and enter `4`. The plan already contains 25. Continue to the same multiplication, now with operands `4, 4`. The runtime result is 41. Use Reverse Continue to revisit the breakpoint.
3. In a copy, change the initializer to `Square(50000)` and save. Compiler replay stops on the multiplication with Overflow, then shows GV2015 at line 8, column 30. The ordinary plan command rejects the failed program. A runtime trace cannot show work from that failed build.
4. Try `Require(true, Square(5))` as the initializer. The retained evaluator reports `BuildConstant`. The simpler initializer uses `FoldConstant`. Both use the same source location for the multiplication.

At the command line, the two traces can be inspected independently.

```sh
project=Experiments/Editor/examples/Squares.gv
./give build-trace "$project"
printf 4 | ./give trace "$project" -
./give test "$project"
```

**Reading the compiler trace.** A completed capture has `stage` set to `compiler`. Its command can exit successfully with `success: false`. Inspect the first diagnostic even when the recording has reached its limit. `Freeze` and `Diagnostic` are slot-zero markers. The origin distinguishes evaluation, a literal cache hit, a previously frozen value and its final publication. Text, line and byte values are summarized by length. The source digest must match the open file. Editing invalidates the session.

When a generated step has only an `initializer anchor`, Variables shows **Unmapped compiler operation** and keeps the **Initializer site** for context. You can step through that value in either direction. The step has no source frame and cannot verify a breakpoint. A separate operation recorded at that initializer can still hit the breakpoint.

The command binds one Give v3 source with the ordinary checked constant budgets. It keeps a prefix of at most 4,096 events and sets `truncated` if more work occurred. No main invocation, provider call or executable publication takes place. A failing parse can have a diagnostic with no events to step through. Scalar replay remains a separate observation of the runtime computation.

## Inspect a constant from an imported library

The development extension can follow a constant from one saved Give v3 caller into one pure library. The caller can be a scalar program or a Console program. The library must fit in one source file and have no imports. Use the source or a verified module. With the installed 0.14.40 extension, use the terminal instructions below for this two-file recording.

### In VS Code

1. Open the unedited [Ask caller](../../examples/learn/ConsoleLibrary/Ask.gv) and [Steps library](../../examples/learn/ConsoleLibrary/Steps.gv) in a trusted local checkout. Save both files. Choose **Give: Bind Library Consumer** → **Use sources only**, leave record entries blank and select just these two files.
2. Set breakpoints on lines 8 and 12 of `Steps.gv` and line 5 of `Ask.gv`. With `Ask.gv` active, choose **Give: Replay Compiler Evaluation**. There is no input prompt. Continue to the library freezing `Increment` at 10. Then find the addition on line 12 with operands −5 and 10.
3. Choose **Give: Show Recorded Call or Operation**. The selection moves to `Advance(-5)` on the caller. Choose it again to return to the addition. **Event** in Variables stays the same. Continue through the call to **Freeze** for `Seed` at 5. Use **Step Back** to revisit the calculation.
4. Stop and choose **Give: Detach Open Package**. Repeat with **Add pinned modules** and the [original module and digest](../../examples/learn/ConsoleLibrary/README.md#keep-a-specific-version). Choose only `Ask.gv` as editable source. Use Go to Definition on `Advance` to reach the read-only library. Set the library breakpoints there.
5. In a disposable caller copy, replace `Advance(-5)` with `Advance(2147483647)`. Save, bind and record again. The addition fails with `Overflow` in the library. `GV2015` identifies the initializer in the caller. If the exception widget collapses the selection to its start, use **Show Recorded Call or Operation** to switch between the exact ranges. Restore the argument, save and record a fresh successful build.

Read **Build outcome** and **Build diagnostic** independently of the current event. The debugger keeps up to 4,096 events. A later failure can leave a prefix with only successful operations. If the compiler produced no events, check **Output → Give** for the outcome. Generated operations without a recorded range show their value and **Initializer site** in Variables. They have no operation breakpoint or jump target.

Editing, replacing or closing a selected source, changing a project or pin, or rebinding retires the recording. A library without an adjacent project is allowed. Creating that project also invalidates the old selection. After a change, save, check the selection and record again. A failed binding never switches to a single-file recording.

### From the terminal

From the checkout root run

```sh
d=examples/learn/ConsoleLibrary
./give build-trace --source "$d/Steps.gv" "$d/Ask.gv" | python3 -m json.tool
```

Find `Freeze` for `Increment` with value 10 in document 1. The `Advance` addition that computes `Seed` also runs in document 1. The final `Freeze` for `Seed` has value 5 in document 0. No prompt should appear. With a sealed library, use the [module and digest from the lesson](../../examples/learn/ConsoleLibrary/README.md#keep-a-specific-version) in place of the source selection.

Now start the application explicitly.

```sh
printf '5\n8\n' | ./give run --source "$d/Steps.gv" "$d/Ask.gv" -
```

The first answer is 15. The second is 23 because the program adds the frozen 5 to 18. See the [recording fields and limits](../DeveloperPreview/Language.md#required-constants).

## Replay a saved input across libraries

In the private folder kit, follow the [inventory walkthrough](Inventory.md#follow-an-overflow-through-three-files). **Give: Run With Input** runs a saved pure integer caller once with the explicitly bound editable libraries. Only **Give: Replay Last Run** opens its history. **Step Back** and **Continue** move along the recorded order in which operations settled. The stack shows verified caller sites from that execution. A gap in the source map ends the visible caller chain. Generic expansions with no verified source range cannot take breakpoints.

**Final result** or **Final failure** comes from the completed invocation. **Phase** distinguishes an operation raising a fault from dependency failure reaching its callers. Skips never verify breakpoints. A generated check that failed can appear without a source location. Frozen constants can be inspected at recorded loads. There is no runtime stop on their build-time arithmetic.

The folder recording is limited to 4,096 settlements, 4,096 activations, 1 MiB of serialized package and 2 MiB of recording data. A clipped, missing or invalid recording disables replay for that input. **Output → Give** retains the real outcome. Starting another input, editing or replacing a selected source or project, closing a member, or rebinding retires the history. To record a saved test input, enter its value using **Run With Input**.

## Replay a price from two editable files

Use the development extension in a trusted local checkout. Open [PrintCost.gv](../../examples/learn/LabelStudio/PrintCost.gv) and [Sheets.gv](../../examples/learn/LabelStudio/Sheets.gv), or both files from the [HTTP lesson copy](../../examples/learn/LabelStudio/README.md#try-it-in-vs-code). Save both files. The HTTP server can stay stopped.

1. Choose **Give: Bind Library Consumer** → **Use sources only**. Leave record entries blank. Select just the caller and its library.
2. In `Sheets.gv` press F9 on line 29, which computes `sheets * SheetCents`. Switch to `PrintCost.gv`. Choose **Give: Replay Linked Scalar** and enter `13`.
3. Continue to the multiplication. In **Variables** check **Operation**, **Value** and **Result**. With the original price, `2 × 80` gives `160`. Choose **Give: Show Recorded Call or Operation** to see `Quote(labels)` in the caller. The event stays the same. **Step Back** shows the price per sheet. Continue to return to the multiplication.
4. In a copy, change `AddInk(60)` to `AddInk(70)`. This retires the recording. Save and bind again. With input `322122541` the multiplication fails with `Overflow`. Stop replay, then record input `13` again. The result is now `180`.

Each recording evaluates one input against the selected saved files. It neither sends an HTTP request nor observes traffic. Compare the [CLI trace](../../examples/learn/LabelStudio/README.md#replay-the-price-calculation) with a separate request to the matching deployment.

## Inspect a template caller

Use [the generic loop example](../GenericForeachChecks/README.md) to inspect the difference between an open declaration and a concrete call. In the declaration, the item remains `T` even if the most recent caller passed an integer. On an array alias, use Go to Definition to trace the source parameter. On a known two-parameter record, select a public field to navigate to its owner. A failed import removes the checked links. [The pair tests](tests/templatePairs.cjs) cover the case where an unrelated local has the name of the missing constructor.

In the [meter example](../../examples/collections/readings/README.md), open the two Readings files with their Collections dependency. Go to Definition from `LastOr<Reading>` in Station to the private helper in History. The body shows `T` for `sample`. The caller sees the concrete record. [Editor tests](tests/peerHelpers.cjs) check navigation after moving a declaration, changing its signature or closing the source. Imported clients can reach the public operations only.

For a partial selector at the end of a statement, completion can try one temporary check using the current documents and reviewed pins. It never publishes this temporary model or runs user code. A malformed binding, an ambiguous declaration or a document over the [completion limits](server/GiveReceiverCompletion.cs) can yield no suggestions.

A package plan identifies the entry and executable definitions. A recording also needs event locations and the source revision. [The replay check](tests/templateReplay.cjs) compares source and sealed packages, executes two callers, and steps forward and backward on a separately recorded standalone application. A package plan alone cannot supply source breakpoints. After a file move or source edit, make a new recording even when the text length is unchanged.

When replaying a record transform, use the saved input and the matching source revision. [Record transform tests](tests/recordTransformReplay.cjs) compare the location of a returned field with the actual runner recording and drop stale results after an edit.

## Replay a Give application with console input

Start with a standalone program. For one library, follow [Replay a bound Console run](#replay-a-bound-console-run) in the development extension.

1. Open [Prompt.gv](../ConsoleChecks/Prompt.gv) in a trusted local checkout. Save the project and source. Choose **Give: Run Give** and answer both prompts in the terminal.
2. After the program exits, choose **Give: Replay Last Run** in the same tab. Set a breakpoint on an executed source operation or move through events with Step Over and Step Back. The terminal stays closed. Replaying again uses the same completed run and does not call a provider.
3. Edit the source or its project. The old recording is now unavailable. Run the saved program again only when repeating its effects is appropriate.

The first part describes the editor’s side of the pipes. It retains up to 256 input and output observations as byte counts. A submitted chunk may remain unread and a received chunk may contain several writes. The next part shows mapped operations in runtime order. Treat these as separate views. The operation log keeps up to 4,096 events. They indicate settlement, skipped work, faults and propagation. The debugger reports truncated or unmapped work instead of guessing at a source location. Recording limits never stop ordinary effects.

The recording excludes console text and provider payloads. Normal terminal and output views still show program output. The editor can display a scalar result or exit status. A mismatched, incomplete or stale recording cannot supply operation sites. The checks cover [the wire data](tests/applicationWire.cjs) and [session behavior](tests/applicationReplay.cjs).

## Replay a bound Console run

After **Run Give** finishes in [the two-prompt example](../../examples/learn/ConsoleLibrary/README.md#find-which-addition-failed), select the same saved caller and use **Give: Replay Last Run**. This inspects the original process, including a Give failure or a normal nonzero exit. For example, `Report.gv` with `2147483647` prints `Skipped` and exits with status 7. No call to `Advance` took place.

Choose one local v3 Console main and one directly imported, single-file pure library. Use its saved editable source or one verified, self-contained pin. Use the matching development extension and checkout on a local POSIX host. Multiple libraries and template expansion remain outside this replay path. Wider valid bindings still support **Run Give**. Installed 0.14.40 has standalone runtime replay.

- An executed operation can have several visits and a line can contain several operations. At a library stop, inspect **Activation**, **Caller activation**, **Caller slot** and the Call Stack. Use **Give: Show Recorded Call or Operation** for a recorded operation range. Runtime constant loads point to their uses. Use **Replay Compiler Evaluation** for the initializer.
- **Phase** distinguishes `fault` from `propagated`. An empty line reaches `ParseInt`. End of input while waiting for a line fails at `ReadLine`. Ctrl+D after some text submits that final text. A Ctrl+C cancellation has no completed replay.
- The editor keeps pipe byte counts separately from operation order. **Stdin submitted** includes any unread tail. A settled `ReadLine` establishes a read. Neither view contains the line text. Program output is still visible in the terminal and Output panel.
- This path requires complete observations within 256 pipe chunks, 4,096 operation events and 4,096 activations. A clipped or mismatched recording leaves the program's output intact and offers no partial source stops. Starting another run retires the previous history even if the next recording fails.
- Keep the saved caller and editable library open. Editing either file, changing a project, adding a previously absent library project, replacing a pin, losing the language server or rebinding retires the recording. Undo cannot restore a retired session.

The [command checks](tests/consoleRunReplay.cjs) compare execution with and without recording, including unread input, and the [desktop checks](tests/consoleLibraryHost.cjs) exercise the original terminal and both fault sites.

## Understand a branch before running it

Open [quote.msf](../Data/examples/quote.msf). Place the cursor inside `ReadText` and choose **MonadSharp: Explain Data Dependencies**. The rate is a possible input. Repeat on [serial.msf](../Data/examples/serial.msf) to see the additional ordering requirement. This command uses the current document version, including unsaved edits. The [language-server response](ExplainData.md) contains machine-readable dependencies and source locations.

## Follow two suppliers

1. Open [postage.msf](../Data/examples/postage.msf). In a second plain text document enter Oslo, Lima and Oslo on three lines. Switch back to the program. Choose **MonadSharp: Inspect Data Program** and select the plain text document. Choose **Prefetch** to observe a cancellation. In Deferred the unused supplier never starts.
2. Open **Mixed data trace** in Explorer. Inspect the cancellation of bulkRate and the still active baseFee supplier. The event arrows move through the recording. Selecting an operation or its enclosing caller selects the corresponding source text.
3. Add Tokyo on its own line and rerun. The price changes from 43 to 52 and both suppliers finish. **MonadSharp: Run Text Program** opens the full output in a new document.
4. Compare [quote.msf](../Data/examples/quote.msf) and [serial.msf](../Data/examples/serial.msf) with input 4 in Deferred. Only the serial version waits for the rate. Use [Data Lab](../DataLab/README.md) for live updates, delay controls and failure injection.

The inspector records one run through drain. It displays bounded previews. Editing or closing the file invalidates navigation. The live debug adapter described below handles integer apps.

## Three calls in flight

1. Open [trip.msf](../../examples/apps/trip.msf). Set a breakpoint on line 4, the CarPrice call. Choose **MonadSharp: Debug App**.
2. At the first stop, look at **Call Stack**. FlightPrice is the current operation's owner. The next frame points to its call inside main. A start event marks admission immediately before the host attempts that operation.
3. Use **Step Into** twice. At the car read, **Active reads** lists flight, hotel and car. One scheduler cursor can describe three outstanding operations. A timer might already have expired while the scheduler was paused. The scopes show what the scheduler has observed.
4. In **Parallel execution**, select the first flight event. Only the first read has been admitted there. Choose **Return to live pause** to recover the later view. The host stays at the most recent pause while you inspect history.
5. Set a breakpoint on the sum on line 5. Continue. Expand **Dependencies**. Pick an input to inspect the recorded operation that produced it. The same expression may yield several operations. Their occurrence IDs distinguish them. Continue to see publication and drain in the Debug Console.

Repeat with [trip-serial.msf](../../examples/apps/trip-serial.msf). A serial call must wait for earlier siblings to succeed. Compare this with setting `maxReads` to 1 on the original program. To make the distinction visible, fail the flight read. In the default program the independent calls can still run.

## Step from the app into the original library

1. Use the focused launcher above. Open [Core.msf](../Bcl/Core.msf) and set a breakpoint on line 5.
2. Switch to the **generated** `tmp/bcl/brightness.msf`, choose **MonadSharp: Debug App** and continue from entry.
3. Inspect the first stop in Core. The outermost caller points to line 8, column 16 of the [original app](../Bcl/sample/brightness.msf). Try selecting a caller frame and then the current operation. The compiler records each call separately, including two calls to the same function on one line.

The [origin file](../Bcl/origins.md) contains full source snapshots and a local path. Keep it local. Missing or stale originals disable the original mapping for the session. If the generated text changes, inspect the compiled snapshot and relaunch after rebuilding. Step Back never reissues an external operation.

## Two ways to debug

**Debug App** pauses the actual .NET graph scheduler at transitions. Once a provider has started its timer keeps advancing. A pause can change which event wins a race. Pause takes effect at a scheduler observation boundary. Stopping the session allows the host to clean up started work.

**Record and Inspect App** runs the program once without interactive stops. Only then does the debugger present the first event. This can take as long as the program itself. Inspecting either mode never repeats the operations in the visited prefix.

Try [slow-quote.msf](../../examples/apps/slow-quote.msf). With four units the result is 48. Inspect the cancellation request and its acknowledgment as separate events. Change the quantity to ten and the supplier read is required. For a late failure, try this launch configuration in the repository workspace.

```json
{
  "version": "0.2.0",
  "configurations": [{
    "type": "monadsharp",
    "name": "Inspect a late supplier failure",
    "request": "launch",
    "program": "${workspaceFolder}/examples/apps/slow-quote.msf",
    "record": true,
    "stopOnEntry": true,
    "inputs": { "number": 4 },
    "ignoreCancel": "remote",
    "fail": "remote",
    "maxReads": 2
  }]
}
```

The price can publish even though a late failure makes the overall run fail. A zero exit code from the debugger transport says the session ended normally. Check the graph events for program failures.

## Controls and limits

| Control | Meaning |
| --- | --- |
| Step Into | One scheduler transition, including starts, settlements, cancellation, publication and drain |
| Step Over | Next changed mapped line or call path, possibly in an independent helper |
| Step Out | Next observed ancestor call site or drain |
| Step Back | Previous recorded transition, with only that prefix visible |
| Continue | Next matching start breakpoint or exit |
| Parallel execution | Jump to a visited event, active operation or dependency |

Breakpoints require a mapped operation or caller. A skipped operation has no start. Multiple operations can share one line. Compiler origins give call sites exact UTF-16 positions. Older traces can fall back to line-based frames. The tree and variable scopes describe the whole invocation. They cannot reconstruct arbitrary source locals or a native thread stack. Edit and relaunch to use new code. Decorations are suppressed if the editor no longer matches the compiled text. The interactive debugger targets the .NET integer Apps scheduler. For [sort.msf](../Text/examples/sort.msf), choose **MonadSharp: Run Text Program** instead. The browser has its own execution map and replay.

## Protocol

`dotnet Experiments/Apps/bin/Release/net10.0/Apps.dll debug examples/apps/trip.msf` emits newline-delimited JSON. The first line captures the source, graph, sites, manifest and settings. Each subsequent transition waits for a line containing `next`, including drain. Send `stop` or close stdin to finish early. Add `--record` to capture a normal run first. Never use elapsed time as an event identifier. The event index identifies one transition in one run.

See [debugger contract tests](../DebugChecks/README.md) and the [VS Code debugger extension guide](https://code.visualstudio.com/api/extension-guides/debugger-extension).
