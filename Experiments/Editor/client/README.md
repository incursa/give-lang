# MonadSharp Research

The extension contains Give code under Apache 2.0. See `LICENSE.txt` and
`NOTICE.txt` in the extension directory, the Unicode notices in `server` and
`server/tools`, and the licenses and notices in each bundled npm package.
The Incursa Rio icon identifies the publisher. The license does not grant
general permission to use Incursa’s marks.

If you launched the private folder kit, follow its `Inventory.md` or `Start.md`. Open your saved caller and all its editable libraries. Choose **Give: Bind Library Consumer**, select those documents, then choose **Give: Run With Input** on the caller. Type an integer and press Enter. **Give: Test Bound Cases** checks a saved suite against the same package. Both commands accept 1–15 library files. Debugging a POST or replaying a scalar input needs one compatible library. **Output → Give** distinguishes the package from the optional scalar plan.

For a checkout, open the repository root as a trusted local folder. Open `examples/learn/Hello.gv` and choose **Give: Run Give**. Look for the greeting and exit status in **Output → Give**.

### Write a new program

1. Create a new text file and choose **Give** as the language. With **Give draft · Auto** showing, type `console` and select the starter. You can also choose **Give: Show Suggestions**.
2. Choose **Give: Create or Save as Give Project** from the editor title or the Command Palette. Pick a new name such as `Greeting.gv` inside the checkout. The command creates the source and `Greeting.gv.json` and keeps the original draft open.
3. In the new tab, look for **Give project · Auto** and choose **Give: Run Give**. Save any later edits before running again. Scalar replay supports pure scalar projects. Compiler replay can also show a failed constant initializer.

For a saved loose `.gv` or `.give` file the same command creates just the adjacent project. If the buffer has unsaved edits it saves a new copy instead. The command never replaces a file. If a conflict occurs after the new source is created, keep that source and check the neighboring project before retrying.

If you wrote `int main(){ Console.WriteLine("Hello!"); }`, put the cursor on `WriteLine` and choose **Quick Fix → Complete Give console program**. The edit adds the namespace, console import, public entry and successful return where needed. Review the edit before saving. The action is offered only when the revised program passes the Give binder.

### Work with a local value

Try `Experiments/Editor/examples/Numbers.gv`. Run Give prints 5 and 15 on the two labeled lines. Place the cursor on `x` to find reads and writes. F2 renames that binding throughout its scope, including captures. Change a write to `Console.WriteLine("Value of x: " + x);`. Hover over `+` to see the checked text and integer operation. Try `Console.WriteLine(x + " items");` to see MS5108. Choose **Quick Fix → Format this integer with FormatInt** to format just the left operand.

**Format Document** adjusts leading indentation following braces, parentheses and brackets. Checked standalone drafts and projects up to 8,192 tokens support this formatting, richer semantic coloring and local rename. F2 accepts a fresh identifier up to 64 characters at up to 512 sites. This covers ordinary locals, loop indices, local functions and lambda parameters. A broken edit withdraws these operations until the program checks again. Packages, generics, theorems and explicit frozen builds retain their existing tools.

In an array `foreach`, hover over the keyword to check the source type and over the item to see its element type. Use Go to Definition on a record annotation or a field. When an incorrect annotation is the only error, the editor can offer `var` after it rechecks the whole change. A stale or independently broken document cannot apply that repair.

### Answer a prompt

Open `Experiments/ConsoleChecks/Prompt.gv` and run it. Enter a name, then a count such as `23`. Run opens a temporary **Give · Prompt.gv** terminal for programs that read from the console. Enter sends a line, Ctrl+D sends any remaining text and ends input, and Ctrl+C cancels. These pipes use plain output, including styled writes. **Output → Give** keeps the result and exit status. A main with a parameter still asks for the whole input in a single box.

In the private folder build, choose **Give: Replay Last Run** after **Give: Run With Input** on the saved caller. Inspect the recorded operations and call stack for the same input. The final result or failure remains visible. Any source, project or binding change retires the history. Tests and the command-line runner do not create this recording.

After **Run Give** in the checkout, use **Give: Replay Last Run** with the same saved tab active. Step forward or backward without starting another process or repeating input or output. The editor shows byte counts for pipe traffic, followed by mapped runtime operations. A chunk of pipe data may contain several writes. Editing the file or its project invalidates the recording.

With the development extension and matching checkout, the same command works after a Console run with one directly imported pure library. Bind `Ask.gv` to `Steps.gv` or its verified pin. Run once with `5` and `8`. **Replay Last Run** shows both visits to `Advance` with their respective caller frames. A recording contains no input or printed text. Editing, rebinding or exceeding the recording limits makes this history unavailable. Installed 0.14.40 supports standalone runtime replay.

### Step through a constant

Open `Experiments/Editor/examples/Squares.gv`. Set a breakpoint at line 5. Choose **Give: Replay Compiler Evaluation**, then Continue. Inspect `5 × 5 → 25` and step back. Choose **Give: Replay Scalar Trace** with input `4` to see the frozen 25 and the live multiplication `4 × 4 → 16`. The sum is 41. To investigate a failed build, change `Square(5)` in a copy to `Square(50000)`, save and use compiler replay again. Look for Overflow at the multiplication and GV2015 at the initializer.

Compiler replay records a fresh check. It never runs `main` or opens a Console prompt. A recording can explain a failed build. Scalar replay requires a runnable pure scalar program.

To follow a constant across files in the development extension, save a v3 scalar or Console caller and use **Give: Bind Library Consumer**. Select one pure library from source or a verified pin. The library must have one source and no imports. Leave record entries blank. From the caller choose **Give: Replay Compiler Evaluation**. On a library operation use **Give: Show Recorded Call or Operation** to switch between it and the initializer. Read **Build outcome** even on a truncated recording. After an edit or rebind, record again.

### When Run takes a while

Run and Replay open **Output → Give** immediately. Check the latest filename and stage there, or cancel from the progress notification. A second click for the same file leaves the first attempt running. A console program can return a nonzero status deliberately. A launch or compiler failure includes a diagnostic and offers **Show Problems** and **Retry Run** or **Retry Replay**. Save the source and project before retrying.

The language server has 30 seconds to describe the entry. If it stops responding, use **Developer: Reload Window** after saving your work. The launcher has two minutes after any initial input box closes. This includes time waiting for a console prompt response. For a build or permission error, check the .NET 10 SDK and the checkout’s executable `give` file. Try `./give run examples/learn/Hello.gv` in a terminal at the repository root to see the normal checkout build.

This local VS Code extension requires the .NET 10 runtime on PATH. Open a `.gv` file to start. Existing `.give` and `.msf` sources also work. If another extension associates `.gv` with Graphviz, use the language mode picker to select Give for this document. Use the [checkout launcher](../../RecordRunner/) for the records profile. Language tools and reference runs use the current document, including unsaved changes. App commands use saved files. Files are independent by default. Choose [Give: Bind Open Package](../README.md#bind-several-open-give-files) to edit several namespace units together.

## Give projects

In a trusted local checkout, open `examples/unified/Bill.gv` with its sibling `Bill.gv.json`. Keep the status bar on **Give project · Auto**. Type diagnostics come from the Give v3 binder. Hover over Cost, then choose **Give: Run Give** and enter 12. The JSON result is `"3000"`. Save both files before running. The command uses the checkout’s POSIX `give` launcher and .NET 10 SDK. Planning or execution limits can still reject a well-typed program. Untitled Give and loose `.gv` and `.give` buffers use Give diagnostics in Auto. Use **MonadSharp: Select Profile → Integer** for an intentional legacy **Run Reference** session. `.msf` files keep legacy Auto detection.

### Replay a scalar computation

With `Bill.gv` saved, set a breakpoint on line 7 and choose **Give: Replay Scalar Trace** beside Play. Enter 12. The command runs the checkout’s `give trace` once, then starts an offline debugger at the first recorded event. Continue to line 7 and step to the multiply. Inspect **Recorded event** for the value 3000. A **Proven safe** entry appears when analysis established the check was redundant.

The debugger follows recorded operations in demand order. Step Into, Over and Out each advance one event. Step Back rewinds one event. Continue and Reverse Continue seek the next recorded breakpoint, unhandled fault or end in that direction. Advancing past the final event closes replay. A single line can have several events. Set an unconditional breakpoint on a recorded line or at an exact operation column. Skipped events remain visible when stepping and do not trigger breakpoints. Step through a handled fault or set a breakpoint there to see **Handled by** (`Attempt` or `Recover`). **Caught** gives the failure category at the handler. A fallback can itself fail, so the same event can show both a caught failure and an escaping one. The original `phase` stays `value`, `fault` or `skipped`. A truncated recording may end before the handler, leaving a fault unclassified.

Expand **Value** on a recorded fold state to see up to eight fields in declaration order. Index 0 is the first field. Wire layouts preserve positions and types. Numeric fields show their value, and text, bytes and line arrays show lengths. Extra fields are counted. Byte buffers and borrowed views are never attached to the recording. Individual scalar text events can contain up to 120 UTF-16 units of input or program text.

Try `examples/text/HexDigit.gv` with input 42 and a breakpoint at the `Digits` initializer. Continue twice to see the two recorded uses at the same location. Reverse Continue returns to the earlier slot. **Plan constant** identifies literal slots, including folded constants. Byte constants show their length and up to 16 bytes in hex. Long text constants and short text containing controls show the full UTF-16 length and a JSON-escaped prefix of up to 15 UTF-16 units, ending at a scalar boundary. An ellipsis indicates omitted content. Long runtime text and older byte recordings may show only a length. The client hides raw controls in older values and shortens long labels. A preview cap applies per event. A program that reads or converts a constant can expose its contents through other recorded results. The debugger never evaluates an initializer to fill in missing values.

**Recent observations** shows up to 64 entries ending at the current event. Operation labels include the slot and, inside a fold, the zero-based iteration. The capture keeps at most 4,096 events and the client accepts up to 16 MiB of JSON. A truncated capture identifies the visible prefix. A run failure, if present, appears at the final recorded event even when that event precedes the failure. The debugger has one event frame, with no live execution, mutation, expression evaluation or time travel outside the capture. Editing or closing the source ends the session. Launch a new replay from the command to record again. Only scalar Give projects support this command.

## Inspect a local request

Use **Give: Bind Library Consumer** in Auto mode with a saved project and its pinned libraries. The matching checkout contains three walkthroughs.

* `Experiments/LibraryDesk/README.md` shows how to bind your own read-only library. Review the table with `give inspect --package` and save its output as `Desk.gv.binding.json` beside `Desk.gv.reads.json`. Bind the pins, enter a signed integer, then check the qualified read and full digest before approving one request. Resolving uses the reviewed rows. The debugger distinguishes a missing table row from a Give contract failure.
* `Experiments/ShippingQuote/README.md` compares two tariffs. Open `Counter.gv`, run **Give: Debug Local Request**, enter a positive decimal ticket and choose a scenario. **Give: Resolve Local Request…** returns the held rate. This host can only read.
* `Experiments/Fulfillment/README.md` waits for two suppliers. With `Api.gv` active, choose **Give: Debug Local Request** and confirm order 17. **Give: Resolve Local Request…** requires a separate confirmation before the host can record an in-memory receipt.

The launch picker defaults to Cancel. Choose the active session in Call Stack when inspecting several requests. **Give: Cancel Local Request** leaves the request visible as it drains. **Give: Finish Local Cleanup** lets the late response arrive. Stop and detach request cancellation and cleanup. A changed source or pin withdraws navigation and blocks resolution for the rest of the session. Replay cannot invoke a provider.

Use a trusted local checkout. Binding a library grants no access to a provider. The extension runs its own in-memory host. A table can supply data for one declared integer lookup. It cannot select an executable, write or contact a network. The two bundled applications use their own fixed registrations. Expanded lookup sites stay unmapped. A truncated history cannot be replayed, even when the host has reported the final result.

## Legacy program commands

* Hover a function to inspect ordering and possible effects. Use Go to Definition to jump to a declaration.
* Choose **MonadSharp: Run Reference** to evaluate the file and compare one simulated schedule. All effects are in memory.
* Choose **MonadSharp: Run with Fault** to fail a selected read, write or opaque call if it is attempted.
* **MonadSharp: Inspect Flow** shows the static graph. Inputs, guards, success and resource order have different meanings.
* **MonadSharp: Trace Value** follows explicit operand uses from the selected operation. It includes possible uses on branches, and omits dependencies mediated by storage or external code.

Completions, parameter hints, references, document symbols, hover and definitions work on the current document. With incomplete source the editor can recover unambiguous names. Correct all diagnostics before running.

## Choose a profile

Click **MonadSharp · Auto** in the status bar or use **MonadSharp: Select Profile**. Integer enables reference runs and manifest-backed app debugging. Text chooses the straight-line text compiler. Data enables mixed operations, deferred runs and data inspection. Play runs the selected text or data runtime on saved local files. Explicit choices keep the selected analyzer while editing, even without a complete main function. Return to Auto for sibling CLR project discovery. Selections last until the document closes or the server stops.

## Run a text program

With the trusted repository open and the .NET 10 SDK installed, open `Experiments/Text/examples/sort.msf`. Choose **MonadSharp: Run Text Program**. Enter a line or select another open text document as input. Results appear beside your saved source in a new untitled document. The editor provides completions and signature help for text, bytes and lines. The text compiler runs locally without a manifest. Graph debugging and reference commands apply to integer programs.

## Inspect a mixed program

Open `Experiments/Data/examples/quote.msf`. Place the cursor on ReadText and choose **MonadSharp: Explain Data Dependencies** for a static view of the current document. Choose **MonadSharp: Inspect Data Program**, enter 4, select Deferred, and use the arrows in **Mixed data trace** to examine earlier events. Select a caller or an operation to locate its expression. The inspector records through completion before showing history. Try 10 to require the supplier. Try 4 with Prefetch to see a cancellation or Eager to observe the unused supplier finish. **Run Text Program** chooses the compiler for your document and opens the full result. Both commands use the trusted checkout's .NET 10 SDK projects. The mixed inspector skips unused work, so discarded transformations may behave differently from a straight-line text run.

## Debug a parallel app

To debug library code, build the brightness example as described in `Experiments/Bcl/README.md`. Set a breakpoint in `Experiments/Bcl/Core.msf` on line 5 and start debugging from `tmp/bcl/brightness.msf`. The call stack follows the original files when their content matches the build.

With the repository root open as a trusted local folder and the .NET 10 SDK on PATH, open `examples/apps/trip.msf`. Set a breakpoint on line 4. Choose **MonadSharp: Debug App** and use Step Into twice. Inspect **Active reads**, then select an earlier event in **Parallel execution**. The call stack shows logical source callers and the scopes describe the whole graph.

Live stops hold scheduler transitions while provider timers can still progress. Use **MonadSharp: Record and Inspect App** to run once first and avoid changing races. Step Back inspects recorded events without executing writes again. See `Experiments/Editor/DEBUGGING.md` in the checkout for launch settings and limits.

## Run the calculator

Use desktop VS Code with the **.NET 10 SDK** on PATH. Open the MonadSharp repository root as a local folder. Only trust a checkout whose code you intend to run. The app commands compile and run its `Experiments/Apps` project.

1. Choose **MonadSharp: Open Calculator Sample** or open `examples/apps/calculator.msf`. Keep `calculator.app.json` beside it and save edits to both files. The commands never save for you.
2. Click **Run Console App** (play icon) in the editor title. Press Enter three times in the integrated terminal for 6 × 7 = 42. Enter Q to quit. Click **Debug App** beside Play to pause on the first read. Both commands also appear in the Command Palette.
3. Choose **MonadSharp: Open Browser App** to build a fresh copy and open its local `index.html` in your default browser. The extension keeps each temporary site until the session ends. Run the command again after editing.

Each app needs a matching `<name>.msf` and `<name>.app.json` inside the checkout. The installed extension requires the repository folder to be open. The development launcher also accepts loose files from its own checkout. Remote workspaces and redirected files are unsupported. If the build fails, check the SDK, source and manifest. **Run Reference** remains available for the current buffer without a manifest.

## Follow a computation

In **input-flow.msf**, right-click inside **read(textBox)** and choose **MonadSharp: Follow Computation**. You can also run it from the Command Palette. If the cursor matches several expanded operations or none, choose a starting operation by its line and call path. Choose **Run without a fault**, **Fail** on an effect, or **Hold** on a read. A fault applies only if the effect is attempted. Press Escape to cancel.

Read **MonadSharp Reference** in the Output panel. The example illustrates three different questions.

* **Where is the input used?** The addition on line 21 derives a value. The database write on line 12 forwards its immediate input when successful. The audit write uses a separate constant, so it appears under **Other operations**. Line numbers start at one. An operation can appear several times when different calls expand the same helper.
* **What happened?** Each operation shows its outcome in one simulated schedule. Try failing the input read. The addition and database write are blocked, and the result is unavailable. A skipped or blocked operation never attempts its effect.
* **What must wait?** The static requirements list value inputs, branch guards, required successes and resource order separately. In this serial helper, the audit write requires the database write to succeed. Skipped predecessors are neutral. Resource order alone allows an attempt once a predecessor settles, even if it failed.

The report follows possible explicit operand uses. It cannot establish whether changing the input changes the result or reconstruct value provenance through storage, control flow or external code. An opaque operation passes its input through only in the model. Calls and aliases can disappear during expansion. The report uses a single document version, including unsaved edits. Run it again after editing.

## Can a result publish while a read is pending?

Open **branch-return.msf** and put the cursor on `var second`. Choose **MonadSharp: Follow Computation**, then **Hold read remote**. The model leaves that read pending and runs the work that can still proceed.

* **Published outputs** shows `result = 1`. **Drain** is incomplete because the read is still pending. A held snapshot has no reference comparison.
* **Chosen dependency** shows the then operand. The else operand, `main/answer/validated`, is unneeded for this selection. The corresponding check is skipped. The remote read lives outside the branch, so it remains separate work.
* Follow `var number` with the same hold. The comparison produces the condition. Nonzero selects then and zero selects else. The alternatives are possible operands and only the chosen one supplies the result. Guards and success requirements still apply.

Change `number` from 1 to 10 without saving and repeat. The else arm now needs the read. The check and result stay pending. Run normally to see the modeled read return zero and the check fail. Each command starts a fresh simulation.

For automated use, `vscode.commands.executeCommand('monadsharp.follow', { hold: 'main/second' })` follows the operation under the cursor. Supply at most one of `hold` and `fault`. Pass `{ fault: null }` to run normally without opening the effect picker.

## .NET library projects

In a trusted local folder, open an .msf file with exactly one matching sibling .msproj.json. The extension checks the current buffers, including unsaved changes, and presents library diagnostics. Hover a callback to see its C# delegate type, effect and caller path. Choose **MonadSharp: Inspect CLR Calls** to navigate from an export to a call site. No callback runs during inspection. For ordered calls the hover shows the resource, previous slot and how the call contributes to completion. In Dialogue/Rules/Conversation.msf, compare the two ReadLine calls in Meet with the discarded read in Pause. An ordered call on a skipped branch can settle without invoking the provider.

Use Go to Definition and Find All References across sibling files. Edits in an open helper update the caller’s diagnostics before saving. Keep up to 256 source files in the manifest directory with at most 1 MiB of combined UTF-8 text. Project imports and nested directories require the CLI. Folders with more than sixteen candidate manifests and ambiguous matches fall back to ordinary program diagnostics. Use the library CLI for larger projects.

In **ResourcePilot/Rules/Cursors.msf**, hover Snapshot and choose **MonadSharp: Inspect CLR Calls**. The call takes labels from slots 3 and 4 but waits for moves 5 and 6 through the left and right groups. The editor can report that a single receiver is required. The host verifies the actual instance bindings when the export is invoked.
