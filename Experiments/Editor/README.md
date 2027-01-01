# Try MonadSharp in VS Code

**To begin outside the repository**, use the private Mac folder kit. Open `Start.md` and double-click `Open Give.command`. The [two-file units lesson](../../examples/learn/Units.md) takes you from an empty folder to a breakpoint during an incoming POST. Choose **Give: Test Bound Cases** from the caller to [check your predictions](LocalHttp.md#test-the-saved-pair) before restarting. See [how to prepare the kit](LocalHttp.md#build-the-folder-kit) and [the live controls](DEBUGGING.md#debug-an-incoming-http-request).

**To test several editable libraries**, use a kit built with [source package tests](LocalHttp.md#test-several-libraries). Try the [inventory lesson](Inventory.md) to follow a record field from its declared equality into a shop lookup, [replay an overflow](Inventory.md#follow-an-overflow-through-three-files) and catch a changed length in a saved test.

**For the checkout**, open the repository root as a trusted local folder. Open `examples/learn/Hello.gv` and choose **Give: Run Give**. Look for the greeting and exit status in **Output → Give**.

To play with a local HTTP service, open [PrintCost.gv](../../examples/learn/LabelStudio/PrintCost.gv), save all files, then use **Tasks: Run Task** → **Give: Run Local HTTP**. [Try a price, a failure and a saved change](../../examples/learn/LabelStudio/README.md#run-the-vs-code-task). The task belongs to the checkout and works without the extension.

### Start in a private folder

In a new Give draft choose **Give: Show Suggestions**. Select `length` and use **Give: Create or Save as Give Project** to save `Length.gv`. Repeat with `bench` and `Bench.gv`. With both saved files open, choose **Give: Bind Library Consumer** and select both. In `Bench.gv`, choose **Give: Run With Input** and enter `12`. Expect `3048`. Continue with the [breakpoint and saved cases](../../examples/learn/Units.md#stop-inside-a-real-post).

### Write a new program

1. In the checkout window, create a new text file and choose **Give** as the language. With **Give draft · Auto** showing, type `console` and select the starter. You can also choose **Give: Show Suggestions**.
2. Choose **Give: Create or Save as Give Project** from the editor title or the Command Palette. Pick a new name such as `Greeting.gv` inside the checkout. The command creates the source and `Greeting.gv.json` and keeps the original draft open.
3. In the new tab, look for **Give project · Auto** and choose **Give: Run Give**. Save any later edits before running again. Scalar replay supports pure scalar projects. Compiler replay can also show a failed constant initializer.

For a saved loose `.gv` or `.give` file the same command creates just the adjacent project. If the buffer has unsaved edits it saves a new copy instead. The command never replaces a file. If a conflict occurs after the new source is created, keep that source and check the neighboring project before retrying.

If you wrote `int main(){ Console.WriteLine("Hello!"); }`, put the cursor on `WriteLine` and choose **Quick Fix → Complete Give console program**. The edit adds the namespace, console import, public entry and successful return where needed. Review the edit before saving. The action is offered only when the revised program passes the Give binder.

### Work with a local value

Try `Experiments/Editor/examples/Numbers.gv`. Run Give prints 5 and 15 on the two labeled lines. Place the cursor on `x` to find reads and writes. F2 renames that binding throughout its scope, including captures. Change a write to `Console.WriteLine("Value of x: " + x);`. Hover over `+` to see the checked text and integer operation. Try `Console.WriteLine(x + " items");` to see MS5108. Choose **Quick Fix → Format this integer with FormatInt** to format just the left operand.

To share the calculation with another file, [run the Console library lesson](../../examples/learn/ConsoleLibrary/README.md#run-in-vs-code). Select the saved main and its pure dependencies with **Give: Bind Library Consumer**, leave the record list empty, then choose **Give: Run Give** on the caller. Save the whole selection before launch. The editor uses the checked plan for the entire session. A new run checks the selection again.

**Format Document** adjusts leading indentation following braces, parentheses and brackets. Checked standalone drafts and projects up to 8,192 tokens support this formatting, richer semantic coloring and local rename. F2 accepts a fresh identifier up to 64 characters at up to 512 sites. This covers ordinary locals, loop indices, local functions and lambda parameters. A broken edit withdraws these operations until the program checks again. Package binding does not enable local rename or formatting across files.

In an array `foreach`, hover over the keyword to check the source type and over the item to see its element type. Use Go to Definition on a record annotation or a field. When an incorrect annotation is the only error, the editor can offer `var` after it rechecks the whole change. A stale or independently broken document cannot apply that repair.

### See what a binding skips or reuses

[Inspect three trips with one tariff](../../examples/fares/README.md#inspect-the-trips-in-vs-code)
in the development extension. Bind the two saved files, select the caller and
choose **Give: Inspect Bound Work** for predictions without running requests.
**Give: Run Bound Work** runs a validated batch once. In Explorer expand a call
to see which operations ran, their inputs, outcomes and verified source sites.
Select [batches.json](../../examples/fares/batches.json) to
[compare one and two workers](../../examples/fares/README.md#compare-worker-limits-in-vs-code).
Both commands ask for a limit on a multi-batch file. Inspection executes zero
calls. Expand each batch to compare the same slot across different fixed inputs.
Use **Give: Clear Bound Work** to dismiss the view.

### Answer a prompt

Open `Experiments/ConsoleChecks/Prompt.gv` and run it. Enter a name, then a count such as `23`. Run opens a temporary **Give · Prompt.gv** terminal for programs that read from the console. Enter sends a line, Ctrl+D sends any remaining text and ends input, and Ctrl+C cancels. These pipes use plain output, including styled writes. **Output → Give** keeps the result and exit status. A main with a parameter still asks for the whole input in a single box.

With the same saved tab active, choose **Give: Replay Last Run**. Step forward or backward through the recorded run without starting another process or repeating input or output. The editor shows byte counts for pipe traffic, followed by mapped runtime operations. A chunk of pipe data may contain several writes. Editing the file or its project invalidates the recording.

With the development extension and matching checkout, the same command works after a Console run with one directly imported pure library. Bind `Ask.gv` to `Steps.gv` or its verified pin. Run once with `5` and `8`. **Replay Last Run** shows both visits to `Advance` with their respective caller frames. A recording contains no input or printed text. Editing, rebinding or exceeding the recording limits makes this history unavailable. Installed 0.14.40 supports standalone runtime replay.

### Step through a constant

Open `Experiments/Editor/examples/Squares.gv`. Set a breakpoint at line 5. Choose **Give: Replay Compiler Evaluation**, then Continue. Inspect `5 × 5 → 25` and step back. Choose **Give: Replay Scalar Trace** with input `4` to see the frozen 25 and the live multiplication `4 × 4 → 16`. The sum is 41. To investigate a failed build, change `Square(5)` in a copy to `Square(50000)`, save and use compiler replay again. Look for Overflow at the multiplication and GV2015 at the initializer.

Compiler replay records a fresh check. It never runs `main` or opens a Console prompt. A recording can explain a failed build. Scalar replay requires a runnable pure scalar program.

To follow a constant across files in the development extension, save a v3 scalar or Console caller and use **Give: Bind Library Consumer**. Select one pure library from source or a verified pin. The library must have one source and no imports. Leave record entries blank. From the caller choose **Give: Replay Compiler Evaluation**. On a library operation use **Give: Show Recorded Call or Operation** to switch between it and the initializer. Read **Build outcome** even on a truncated recording. After an edit or rebind, record again. [Follow the Ask example](DEBUGGING.md#inspect-a-constant-from-an-imported-library) for breakpoints, failure and repair.

### When Run takes a while

Run and Replay open **Output → Give** immediately. Check the latest filename and stage there, or cancel from the progress notification. A second click for the same file leaves the first attempt running. A console program can return a nonzero status deliberately. A launch or compiler failure includes a diagnostic and offers **Show Problems** and **Retry Run** or **Retry Replay**. Save the source and project before retrying.

The language server has 30 seconds to describe the entry. If it stops responding, use **Developer: Reload Window** after saving your work. The launcher has two minutes after any initial input box closes. This includes time waiting for a console prompt response. For a build or permission error, check the .NET 10 SDK and the checkout’s executable `give` file. Try `./give run examples/learn/Hello.gv` in a terminal at the repository root to see the normal checkout build.

### Build the development extension

Use the .NET 10 SDK, Python 3, Node.js with npm and desktop VS Code. Run from the repository root.

```sh
sh Experiments/Editor/build.sh
sh Experiments/Editor/try.command
```

The second command opens a development window with eight language examples and eight apps. On macOS you can also double-click the script if the build tools are on PATH. Set CODE to your VS Code launcher if needed. The script builds missing or stale compiler and runtime tools. Rerun the build after changing the language server. No global extension install is required.

[Make your own project and debug its first order](../DeveloperPreview/). After building this extension, run `sh Experiments/Editor/tests/preview.sh` to repeat the workflow in a separate VS Code profile.

## Replay repeated calls and loop visits

With a saved scalar project, start a run and choose **Give: Replay Last Run**. A repeated source location can represent several calls or loop visits. The replay identifies the recorded visit and moves backward through the saved events. It follows a caller only when the recording contains an explicit link. Skipped expressions do not create breakpoint hits. Replaying a run never repeats Console output.

On POSIX the editor and the checkout launcher can request activation identities through a separate pipe. Older launchers continue to use the original event format. A partial acknowledgement, an invalid caller link or a recording that no longer matches the source cannot supply an activation stack. The [launch check](tests/activationLaunch.cjs) exercises both formats through the checkout launcher.

For a retained application, the Call Stack follows the recorded caller links through nested helpers and loop visits. Select a caller to navigate to its source location. Only the current event has recorded values. A missing source location ends the chain. A truncated recording keeps the recorded events and omits caller identities. The [retained replay check](tests/retainedActivations.cjs) covers reverse stepping, failures and paging through a deep stack.

## Inspect a generic collection

Open [Page](../../examples/collections/Page.gv) and [Shipping](../SharedExamples/Shipping.gv). Choose **Give: Bind Open Package** and select both files. Follow `With` in the consumer back to its public declaration. An edit in the library invalidates consumer facts until the current files check again. Binding the [sealed module](../../examples/collections/README.md) instead takes you to an immutable copy of its pinned source. Inspecting a module never grants it permission to run.

Open [Slots.gv](../../examples/generics/Slots.gv) in a trusted checkout with its adjacent v3 project file. In `At<int>(today, zone, -1)`, use Go to Definition on `At` to see the open helper. Compare the same call on `Zones` with a string result. The type parameter refers to its declaration. Members resolve through the concrete element type when the document checks.

Temporarily change `items.first` to `items.missing` in the open body. `GV2082` points to the selector, even when the bad arm would have been skipped. Repair it and check that the current typed suggestions return. The [Postage example](../../examples/generics/Postage.gv) nests two record applications around a validated `Rate`.

Bind [Series](../ArrayExamples/Series.gv) and [Growth](../ArrayExamples/Growth.gv) as an open package. Follow `Push<int>` from the loop to the open declaration. Inside the library the field type is `T[]`. In the client it is `int[]`. Check a direct array constant in [Samples](../ArrayExamples/Samples.gv) to see the number of elements. An invalid update removes the verified information until the buffer checks again. Reverse stepping through a read shows the demanded access. The build-only loop is absent from the running program.

## Inspect a byte table

With 0.14.19, open [HexDigit](../../examples/text/HexDigit.gv). Use Go to Definition on the indexed `Digits` in `main`. Substitute `Unhex("0")` for the initializer, review the diagnostic, and undo the edit. Run with 42 to see `0x2a`.

## Inspect a text index

Open [Search.gv](../../examples/text/Search.gv). Hover over the bracket in `input[i]` to see `char` and the Unicode scalar rule. For a test of the unit, `"🎸A"[^1]` gives `'A'` and `"🎸A"[0]` gives `'🎸'`. The same brackets on bytes give `int` and on an integer give `bit`. [The editor tests](tests/give.cjs) exercise all three receiver types and repair a bad index.

## Inspect a numeric update

In 0.14.18, open [HexInput](../../examples/text/HexInput.gv) and complete `decoded.` to see `ok`, `error` and `value`. Hover over `value` for its `bytes` type. The compiler supplies these fields for `BytesResult`, so they have no source declaration. Completion also works on `Attempt(Unhex(input)).` and the `hasValue` and `value` fields of `Optional`. Run with `00Ab` for `00ab` and status 0, or `0g` for a message and status 1.

With extension 0.14.17, open [Letters](../../examples/text/Letters.gv) and hover over `letter`. Its bound type is `char`. Go to Definition returns to the loop declaration. Hovering over `foreach` describes scalar traversal. The same positions over a byte sequence show `int` and the byte range. Both loop variables go out of scope after their closing brace.

Open [Signals](../../examples/learn/Signals.gv). Hover over `'✓'` for U+2713. Hover over `^` for the high bit rule. Type a dot after `flags` for `WithBit` and examine its index and bit parameters. In the assignment, change `1` to `2` to get `GV2074` at the value. Undo, save and run with `170`. Expect `"✓ 170 → 43"`. The [desktop test](tests/preview.cjs) uses a disposable profile. [Replay](client/giveReplay.js) shows record fields with their exact widths, a character as its code point and a bit as a digit.

## Check a JSON argument

In 0.14.15 open [Freight](../../examples/learn/Freight.gv) and run it with `5`. Expect `23`. Complete `order.rates.` inside the loop and go to the declaration of `extra`. Replace `extra` with `unknown`, check the field diagnostic and undo the edit. Hover over a local initialized with a [type test](../LanguageBreadth/CompilerOrder.md) to see `bool` and follow the test target to its declaration. These types come from the current source or package binding.

With 0.14.14, open [Cards](../../examples/learn/Cards.gv), put a comma just after `{{points >= 10}}` and save. Run with `10`. The string contains the extra comma. Put the cursor on it, choose **Quick Fix** and run again. The [local checker](../EmbeddedLanguages/) follows `// give.syntax details json` on the resolved declaration. Its warnings never change project validity. Disable it with `monadsharp.embeddedLanguages.enabled`.

## Follow a checked operator

In 0.14.13 open [Penny](../../examples/learn/Penny.gv). Hover over the `+` in `(price + price)`, then go to its declaration. The hover shows the exact types. Try `price + 1` for an operand error. Repair it and run with `1`. The [rounding lesson](../ExpressionChecks/Arithmetic.md) explains why the difference is one cent.

## Follow a local function

With 0.14.12 open [Tickets](../../examples/learn/Tickets.gv) and run with `3`. Expect `39`. Hover over `early(guests)` for the inferred `int early(int count)`. Follow `price` in that function to its declaration. Try `early(true)` to see the parameter error. Change it back, then try to assign `price` inside `early`. The diagnostic identifies the read-only capture. See the [lesson](../../examples/learn/Language%20101.md#keep-the-early-price) for an edit that changes the total.

## Bind several open Give files

In 0.14.11 try [Orders](../../examples/learn/Orders.gv) with input `3`. Go to Definition on the nested write to `subtotal`, check that `price` disappears from completion after its block, and run for `25`. The [disposable desktop test](tests/preview.cjs) also edits the final return to reference the expired name, checks the diagnostic span and repairs it.

In 0.14.10 the [checkout example](../../examples/access/README.md#edit-the-package) shows a private method inside its record, a package-internal operation and a public quote. Completion, signature help, hover and navigation use the receiver and the accessible declarations of the selected package. A hidden method with the same name as a free function has no navigation target at the inaccessible call site.

Open [service Math](../../examples/service/Math.gv) and [service Api](../../examples/service/Api.gv) as two editor tabs in a trusted local workspace. Choose the Give language mode and Auto. Run **Give: Bind Open Package** from the Command Palette and select both sources. Diagnostics now come from the same package compiler as `give check --package`. Try completion on `Quote` inside `Total` and Go to Definition. The private `Scale` in the other namespace stays hidden. Misspell the call to `Scale` in Math. The diagnostic points at that file. Undo to restore the binding.

**Bind Open Package** takes 1–64 selected local `.gv` buffers without adjacent projects. Only one open group is active. The language server accepts unsaved changes and reads no files. Direct public and internal imports and declarations in the same namespace supply completion, function hover and definition locations. A failure removes the current imported declarations until a successful recheck. The first reported error can block further checks. Cross-file references, renaming and package debugging remain unavailable. The Store example requires host bindings. Use the CLI for it.

For an example with four documents, [move a meeting](../../examples/periods/Reschedule.md#try-a-two-step-change) in copies of the sources without their CLI manifests. A selection expression such as `if (accept) { Move(original, newStart) } else { original }` offers values and helpers in each arm. A function body and a conditional return block offer statements. Follow `selected.end.ticks` across both imported records.

**Give: Detach Open Package**, closing a member, attaching a project or switching its profile restores individual document analysis. A server restart requires binding the set again. For LSP clients, send `monadsharp/givePackage` with `{"textDocuments":[{"uri":"file:///path/Math.gv","version":1}, ...]}` after opening all buffers. A stale version gives −32801. Duplicates and unknown documents give −32602. An empty array detaches. Edits use full synchronization. See the [live 100-entry test](../../Benchmarks/Preview/Project/editor.py).

### Run a library consumer

In the trusted checkout, open [Codec.gv](../../examples/fastid/library/Codec.gv), [Parse.gv](../../examples/fastid/library/Parse.gv), [Integers.gv](../TypesBcl/Parsing/Integers.gv) and [Characters.gv](../TypesBcl/Characters/Characters.gv). Choose **Give: Bind Library Consumer**, then **Use sources only**. Enter `Incursa.Ids.TryParse,Incursa.Ids.TryDecode` as the record entries and select those four buffers. An adjacent project, if present, must be a valid `give.project.v3` naming its source.

Click **Give: Run Open Package** on a selected tab, choose an entry and enter `["80"]`. The result beside the source contains 80 for TryParse and 2 for TryDecode. Follow `TryParseInt64` into Integers, change its spelling at the call site, then undo. Problems and navigation update before saving. Run uses the selected versions, including unsaved edits. Leaving the record list blank selects the public scalar entries, as does **Bind Open Package**.

For a prebuilt dependency, choose **Add pinned modules** in **Bind Library Consumer**. Select each scoped `give pack` artifact, supply its independently expected lowercase SHA-256, and omit its source namespace from the open selection. Go to Definition opens its verified source read-only. The binding retains those exact bytes until replaced. Run rechecks each file before execution and before showing results. Editing an open artifact detaches the group. The extension also watches the selected files on disk, including files outside the workspace. A notification that reveals a missing or changed file detaches the group. Run checks the bytes even if a file event has yet to arrive. Rebind after changing a dependency.

Try the [temperature library](../../examples/learn/Temperature/README.md) with two editor groups. Keep the caller visible beside the library. In a theme with semantic highlighting enabled, Give can distinguish a parameter, an imported type and a function in the caller. Replace `reading.amount` in the library with `reading.missing`. The broken package loses its verified classifications, including those in the untouched caller. Undo the edit to restore them. Go to Definition distinguishes an editable source from the verified read-only module. A theme can give several roles the same color.

The server offers these classifications for checked package members with up to 8,192 tokens and no theorems. Clients advertising semantic token refresh receive a new request after a binding or member changes. While one refresh is pending, further changes combine into a single follow-up. [Protocol checks](tests/packageRefresh.cjs) cover a stalled client and refresh errors. The [packaged editor test](tests/temperatureHost.cjs) observes VS Code's own requests during edits and pin replacement.

### Follow a typed key into a lookup

Open the [desk](../../examples/collections/inventory/bins/Desk.gv), [typed stock](../../examples/collections/inventory/bins/typed/Stock.gv), [identifiers](../../examples/collections/inventory/bins/typed/Locations.gv), [lengths](../../examples/collections/inventory/Length.gv) and [dictionary](../../examples/collections/Dictionary.gv). Use **Give: Bind Library Consumer** with those five editable sources and leave the record entry list empty.

In `Locations.gv`, place the cursor on `number` inside `equality(number)`. Go to Definition selects the field on `BinId`. Find All References includes `bin.number` in the lookup precondition. The `ShelfId` field and the parameter of `Valid` have separate declarations. Change `number` in the equality clause to `num` and request completion. Give offers a repair when substituting the field makes the whole selected package valid. Until then, the old definition and semantic colors are withdrawn.

The [indexed identifiers](../../examples/collections/inventory/bins/typed/frozen/Locations.gv) also declare `ordinal(number)`. Both clauses refer to the same field. Hover over either keyword to see what it permits. An ordinary function named `equality` or `ordinal` remains a function. In a pinned dependency, navigation opens the verified declaration read-only. The editor searches references in selected editable sources.

Run invokes the trusted checkout’s `give serve --checked` on a temporary compiler snapshot, with no external host bindings. Limits include 63 modules, 4 MiB per artifact, 8 MiB of artifacts, 8 MiB of plan, a 1 MiB single-line request and 4 MiB of output. Compiler source limits also apply. The editor discards results if the selection or source versions change during execution.

### Replay a pinned scalar

For two editable files with the development extension, try [replaying a price](DEBUGGING.md#replay-a-price-from-two-editable-files). Select only the saved caller and its library with **Use sources only**. Check the two source digests in **Variables**. A change to either source or adjacent project, including the appearance of a previously absent library project, invalidates the recording.

For a pinned library, follow [two calls into the temperature library](../../examples/learn/Temperature/README.md#replay-two-calls-into-a-pinned-library). In a trusted local checkout choose **Give: Bind Library Consumer** with one verified, self-contained pure module. Leave the record entries blank. Select the saved v3 `.gv` caller with `int main(int)`. Start **Give: Replay Linked Scalar** on that caller and enter a signed decimal integer. The command records one scalar execution. It requires a single compiled body and a complete history. It cannot call host providers, use a dependent or template library, or attach to a running process.

Go to Definition opens the pinned module in a read-only tab. Press F9 on an operation there or in the caller. Breakpoints apply independently to each source. Continue and Reverse Continue move between recorded operations. A line can include several operations. Hover and editing features remain on the project files. In **Variables**, inspect the entry, input, module digest, plan digest, operation and value. **Give: Show Recorded Call or Operation** switches between an inlined operation and its caller. For several nested calls choose a site from the list. The Call Stack shows the one frame that ran.

The command rechecks saved text, project, pin and binding. A different file with identical content cannot replace this caller. An observed edit retires that session even after undo. Use consistent LF or CRLF within each library source so the editor displays exactly the recorded text. After changes, save, repack the library if needed, check its hash, bind again and make a new recording. The [CLI recording format](../LanguageChecks/Modules.md#record-a-linked-scalar) explains why the same scalar plan can have different source locations.

### Follow a helper across files

Use the [Readings example](../../examples/collections/readings/README.md) to try both source editing and a pinned build. Open [Station](../../examples/collections/readings/Station.gv), [History](../../examples/collections/readings/History.gv), [Display](../../examples/collections/readings/Display.gv) and [Series](../ArrayExamples/Series.gv). Choose **Give: Bind Library Consumer**, select **Use sources only**, leave the list of record entries blank and select those four files.

1. In Station, follow `LastOr<Reading>` to History. Follow `values` in `samples.values` into Series. From Display, choose **Give: Run Open Package**, select `Display.main` and enter `["-1"]`. The saved reading is `42`.
2. Change `samples.values` to `samples.absent` in History. Problems shows the invalid field. Run cannot execute the previous version. Undo the edit. In Station change `Reading(15, 42)` to `Reading(15, 43)`. Run with the same input before saving. The value is now `43`. Undo this change too.
3. Use **Give: Detach Open Package**. Build both modules with [the display commands](../../examples/collections/readings/README.md#build-a-display). In **Bind Library Consumer** select **Add pinned modules**, supply `series.json` and `readings.json` with their matching hashes, leave the record list blank and select only Display. The order of the two libraries is immaterial. Follow `Latest` to the read-only copy of Station. Run `Display.main` with `["0"]` to see that zero is preserved.

The [extension-host test](tests/readingsHost.cjs) also checks that a missing dependency prevents replacing the last valid selection.

## Inspect a generic dictionary

Bind [Dictionary.gv](../../examples/collections/Dictionary.gv) and [Tariffs.gv](../DictionaryExamples/Tariffs.gv) as source members of one package. Hover over `GetOr<string, Rate>` or follow either type argument and the helper declaration. The library sees its private arrays. Clients see the public helpers. For a negative control, change the body of `Position` to return `Routes.keys[0]`. This reports `GV2090` and withdraws the stale package. Undo the edit and rebind. The same checks apply when the library is read from a pinned v15 module. Suggestions include owned types. The compiler checks equality requirements at the actual call.

For a direct lookup bind [FrozenDictionary.gv](../../examples/collections/FrozenDictionary.gv) and [FrozenTariffs.gv](../DictionaryExamples/FrozenTariffs.gv). Follow the type arguments and private field accesses inside the library. Change a key argument to `long` throughout a call to `FrozenFind` to see `GV2091`. A lossless `int` conversion must cover every possible key. Return to the previous type to restore the binding.

## Inspect a writable call

In 0.14.31 open [Adjustments.gv](../../examples/learn/Adjustments.gv) and its project in a trusted local workspace. Run with input `50`. Expect `Before 700, after 650, standard 625`. Use Go to Definition on `Charge` and on the target in `Discount(discount, mut order);`. The first goes to the operation, the second to the local in `main`. References include the reads and writes to this specific local. The build helper has a different local also named `order`.

Change the second call to `Discount(discount, mut Standard);`. The diagnostic `GV2043` points at the frozen target. The editor withdraws the old write target. Undo the edit to restore navigation. [The desktop test](tests/updateHost.cjs) also checks a read-only receiver edit. The semantic tokens distinguish contextual markers and update sites in verified source. The spellings `mut` and `void` remain available as identifiers elsewhere.

## Follow a theorem

In 0.14.30 open [Colocated.gv](../../examples/collections/predicates/Colocated.gv) with its adjacent project. Hover over `OrdinalRead` to see that its derivation was inferred. Follow `ForAll<int>` to the generic function and the use of `j` in the predicate to its own parameter. A file containing only templates and theorems has no entry to run.

To see an imported helper, copy [Predicates.gv](../../examples/collections/predicates/Predicates.gv) and [RateLaws.gv](../../examples/collections/predicates/RateLaws.gv) into an empty directory without projects. Open both and select their sources in **Give: Bind Library Consumer**. Follow `InBounds<int>` to the other file. Replace its return expression with `true` in the editor. The changed body can run as ordinary Give, but it fails to establish the bounds premise. The editor reports `GV2115` and withdraws the previous theorem facts. Restore the comparison and check the new definition location after inserting a blank line. The [desktop check](tests/theoremHost.cjs) also follows a lemma reference through a third open document.

## Bind open application sources

The [reminder walkthrough](../../examples/reminders/README.md#edit-the-entire-application) uses **Give: Bind Open Application** in a trusted local workspace. Open the `give.application.v1` JSON manifest, each source part, any flat source library, and optionally the service sources. Select the manifest and then the sources in Auto. The application takes the place of the current open group. The client reads adjacent `give.project.v3` files for the parts and their source libraries. Each selected source can be up to 1 MiB, with 64 sources and 8 MiB in total. The manifest is limited to 1 MiB.

The server resolves each relative path against the chosen open buffers. It uses the compiler's parser for the manifest, links the named entries and checks the service against their current signatures. Follow a call to the first part's `main` and a field to the record that contributed the result. An imported record exposes the fields it transports. Private helpers, methods and constructors stay on their own side of the boundary. A fold offers compatible state steps, including flat record helpers. Nested returns offer `else`, the next `if` and only locals in scope.

Edits invalidate navigation until the group checks again. Changing or closing the application manifest detaches it. Use **Give: Detach Open Package** for either kind of group. CLI execution, service debugging and binding prebuilt plans or sealed modules are separate from this command.

The [protocol test](tests/application.cjs) sends `monadsharp/givePackage` with the versioned `textDocuments` array and an additional `application` object containing the absolute file `uri` and the JSON source string `manifest`. It checks two chained parts, unsaved changes and exact CLI agreement. A valid response includes SHA-256 digests of the canonical composition and the optional service package. Failed compilations return no digest. The [VS Code test](tests/applicationHost.cjs) exercises a wrong selection, open edits, diagnostics, repair and detach.

## Explain a package entry

Open [Division.gv](../TotalityCases/Division.gv) in Auto, choose **Give: Bind Open Package** and select the file. With a bound tab active, choose **Give: Explain Entry Safety**, then select `Division.Demand`. The **Give Entry Safety** output lists the selected function, its dependencies, positional inputs and reached functions. For a checked failure, pick a call or producer to select its expression in the current buffer. Slots start at one inside each method. A lazy helper that requests a failing argument can be absent from that argument's owning path.

The [retained-call analysis](../SafetyChecks/README.md#retained-calls) considers all signed 32-bit integers and both Boolean values, including inputs that fail requirements. It supports pure calls with up to 16 entry inputs, demand depth 128 and a shared 50,000-unit budget. **Proved** covers successful execution in this model with normal resources and no cancellation. **Witness** shows up to 16 checked escaping examples. Other predicted faults get counts only. **Unknown** explains limits such as a host dependency, unsupported arithmetic or unavailable source evidence.

Only the explicit command requests advice. It uses the bound package and current open buffers, invokes no providers and leaves contracts, diagnostics and Run permissions unchanged. Editing a member, rebinding or closing a member clears the report. The [protocol test](tests/entrySafety.cjs) covers unsaved edits, repair, stale selection and source positions.

Each checked path ends at the introducing operation. For `Division.Demand`, compare division by zero with the signed overflow at −2147483648 divided by −1. Each mathematical condition concerns one hazard when the operation is reached. For a rejected call, select the call site or the callee’s `requires` separately. A failure of the entry’s own `requires` has no rejected caller site. **Decision context** shows up to eight predicate outcomes and their owning call slots. They explain demand, including lazy consumers. They imply neither a schedule nor additional requirements.

When some inputs succeed and others fail, choose **Show successful input partitions** in the evidence picker to request the successful rows. In `Division.Demand`, a false first input lets the divisor be zero. Keep each row’s ranges together. Combining ranges from different rows can admit failing inputs. This evidence leaves the full-domain verdict and source unchanged.

## Explain a division

With extension 0.14.22 or later, open a local standalone `.gv` or `.give` file in Auto, detached from packages and applications. Try the [ratio example](../SafetyChecks/README.md#try-both-queries) or paste the program into a new local file. A sibling project is optional and must name this source in Give v3.

Choose **Give: Explain Division Safety**. The **Give Division Safety** output shows the input domain and whether each division is reached. Hover over a division to see the operand origins, separate zero and overflow checks, and inputs that reproduced a failure. Earlier failures appear separately. A report of unknown leaves all runtime checks in place. You decide whether to add a guard or a contract.

The command uses the current document version. It never edits a program or adds diagnostics. Edits, profile changes, closing the file and server restarts invalidate the advice. Run the command again after a change. The [stdio tests](tests/divisionSafety.cjs) exercise `monadsharp/explainDivisionSafety`, and the [host test](tests/divisionHost.cjs) checks the command and hover in VS Code.

## Check experimental frozen tables

With 0.14.21 or later in a trusted workspace, open [Lookup.gv](../../examples/tables/Lookup.gv)
in Give language mode and Auto. **Give: Check Frozen Tables** checks the
current buffer, including unsaved edits. It needs one standalone namespaced
source. A sibling project is optional and must be a valid Give v3 manifest
for that file when present. Detach an open package first.

The editor parses while you type. It waits for the command before building
pages because that work can occupy the language server. The check uses the
compiler's default quotas and discards the output. It creates no artifact
or pin and never calls the reader. Hover over `Codes` to see the verified
byte length. Go to Definition on `Codes[offset]` or the `Page` argument.
Change the page count to 2. The size disappears on edit and returns as
131072 frozen bytes after another check. Problems shows failed checks.

In 0.14.29 the same command also checks [Inventory](../../examples/tables/Inventory.gv) and [Catalog](../../examples/tables/Catalog.gv). Hover over `Pages` after the check for 1,024 rows and 4,198,444 encoded bytes. The byte count includes a window header and the length of every page. In Catalog, follow `Offer` from the map declaration and `cents` from the lookup. Changing `Valid` to require 725 cents fails row 3 at the next check. Editing or changing the attached project clears the previous facts.

Run Give and Replay cannot use this reader. Use `./give freeze SOURCE.gv NEW_DIRECTORY`
to create a separate build. Use `./give frozen NEW_DIRECTORY APPROVED_PIN --checked`
with an independently approved reader pin and JSONL input.

For stdio, send `monadsharp/checkFrozen` with
`{textDocument:{uri,version,selection:"auto"},expectedManifest:null}`.
Supply the synchronized manifest string instead of null for an attached
project. The response includes `uri`, `version`, `valid` and `tables`.
The server publishes diagnostics for that version. After building the
editor, run `node Experiments/Editor/tests/give.cjs --frozen` for the
focused protocol checks.

## Check and run a Give v3 project

In 0.14.9, open [Savings.gv](../../examples/learn/Savings.gv). Hover over `week` at `week++`, then go to its declaration. Change `weeks` after `<` to `true` for `GV2034` on the changed word. Undo, save and run with `65537` to get `327685`. The [protocol checks](tests/give.cjs) also cover completion inside an exit guard and the scope of `foreach` items and locals.

In 0.14.8, open [Unwrap.gv](../../examples/learn/Unwrap.gv). Hover over `..` for the borrowing rule and `^` for what the distance means. Replace `^1` with `^true` to get `GV2032` on `true`. Undo, save and run with `[café 📦]`. Expect `"café 📦"`. [Range checks](tests/give.cjs) include navigation and signature help for an endpoint expression inside another call.

In 0.14.7, open [Packing.gv](../../examples/learn/Packing.gv). Go to Definition from `pencils` in `{{pencils}}`, then try `{{Byte(pencils)}}` to see `GV2029`. Restore the integer and Run with 7. The result contains 42 pencils. [The protocol suite](tests/give.cjs) checks CRLF, nested calls, active parameter, empty holes and recovery. Hover over a literal segment for its decoded sizes. The lexer supports any dollar count. The TextMate grammar colors code inside raw holes for one to three dollars and treats wider raw delimiters as strings. Navigation and diagnostics always use the compiler token stream.

In 0.14.6, open [Words.gv](../../examples/learn/Words.gv) and hover over `"Hi, 💡!"`. The language server shows 9 UTF-8 bytes, 6 Unicode scalars and 7 UTF-16 units. An escape spelling with the same decoded value gives the same counts. Quoted strings in v3 use [typed constants](../ModelLanguage/Text.md), including in unsaved buffers. Named constants support completion and navigation in a file and across bound documents. Invalid escapes or an unpaired surrogate produce a source diagnostic. Fix the token and check the hover again. To reproduce a legacy plan, use the [CLI switch](../ModelLanguage/Text.md#keep-or-migrate-an-existing-build).

Open [Bill.gv](../../examples/unified/Bill.gv) in the trusted checkout with [Bill.gv.json](../../examples/unified/Bill.gv.json) beside it. If VS Code picks Graphviz, change the language mode to Give. In **Auto** the status bar shows **Give project · Auto**. Hover over `Cost` or request completions at the start of its call. Choose **Give: Run Give** in the editor title, enter `12`, and expect the JSON string `"3000"` in a second editor.

A project contains exactly two properties.

```json
{"schema":"give.project.v3","source":"Bill.gv"}
```

The extension sends the literal sibling manifest and open source snapshot to the server. [BindGive](../../Compiler/DataCompiler.Give.cs) checks every function as in `./give check`. This is independent of lowering. A main function with two scalar arguments can pass these checks and still exceed the runner’s one-input limit. Try the [unified examples](../../examples/unified/README.md) for borrowed byte views, typed records and collections.

* Local trusted `.gv` and `.give` documents use their exact `<filename>.json` sibling. Unsaved source and manifest edits refresh diagnostics. An invalid manifest produces `GVEDITOR`. Use the CLI for v1 and v2 manifests. Untitled Give buffers and loose `.gv` or `.give` files in Auto use Give diagnostics, including before a manifest is attached. They have the `give-draft` profile and no standalone Run entry. The dedicated frozen-table and open-package paths still take precedence. A `.msf` file keeps its legacy detection. Choosing Integer, Text or Data explicitly bypasses the manifest until you return to Auto.
* Give mode offers type names, operation signatures, helper names, decoder choices and unary stage suggestions. These are completion hints for incomplete source. They do not infer all expression types or prove that a particular candidate will bind. The binder supplies authoritative diagnostics.
* The Run action requires a saved project and source in a trusted local checkout with its POSIX `give` launcher. The matching VSIX can reuse its tools with Python 3 and the .NET 10 runtime. Install the .NET 10 SDK for the standalone CLI, development builds and the fallback when reuse is unavailable. A parameter takes one UTF-8 input line without an extra newline. A parameterless console program that reads input owns one shared input stream. Its transient terminal accepts up to 1 MiB of UTF-8 across the session. Source and input limits are 1 MiB each, the manifest limit is 16 KiB, output is capped at 4 MiB and the timeout is two minutes. Use `./give run` for input files or arbitrary binary data. The old reference simulator, app debugger and data inspector cannot represent this target. They are unavailable while Give is selected.

### Saved project tool reuse

The VSIX includes the compiler and runner alongside the language server. The checkout check also covers the shared Unicode data and its license. Saved Run and Replay still call the checkout’s POSIX `give` launcher. The client supplies its own extension directory only after checking trust, a local checkout and the saved source and project. Each call [checks the tool pair](run_tools.py) against the checkout version, compiler and runner source closure, build inputs, launcher and packaged bytes. Even a same-size edit that preserves timestamps invalidates reuse. The check assumes a trusted checkout and extension with stable directories. It detects stale files and does not authenticate a publisher.

A match skips both `dotnet build` calls. The launcher still compiles the current program or records its trace on each request. Missing Python 3, an older checkout or an invalid pair uses the normal SDK build path. Run in a terminal also follows that path by default. Rebuild the extension to refresh the bundled tools after changing compiler or runner sources.

For direct stdio clients, send `monadsharp/giveProject` after didOpen with `{textDocument:{uri,version},manifest}`. Supply the exact JSON string or null to detach. The server opens no files. It republishes diagnostics and returns `{uri,version,profile,valid}`. An attached project survives edits and explicit overrides until detached or closed. Stale versions fail with -32801. The preflight query `monadsharp/profile` also accepts `expectedManifest` and rejects stale project content and invalid bindings. Run `node Experiments/Editor/tests/give.cjs` after building, then `sh Experiments/Editor/tests/host.sh` to exercise VS Code and the actual CLI.

## Legacy examples

**Try a compiled app first.** For a focused window, use `sh Experiments/Editor/try.command --calculator`. Open [calculator.msf](../../examples/apps/calculator.msf) in the trusted development window. In the editor title, click **Run Console App** (play icon). Press Enter at the three prompts to calculate 6 × 7. Expect **Answer 42**. Enter Q to quit. Click **Debug App** beside Play to pause on the first input at line 3. Step Into advances one scheduler event.

These buttons appear on local app sources with an adjacent `.app.json` in the trusted checkout. Save both files before launching. The app host validates their contents at launch. For other integer examples, Play keeps its **Run Reference** behavior. Use the Command Palette to run that in-memory simulation on an app too.

1. In order-summary.msf press Play. Expect result 21. Pass parcels instead of count to GetOrderSummary, check the diagnostic, undo and jump to its definition. Hover a function to see its own ordering and possible resource effects.
2. In process-order.msf use **MonadSharp: Run with Fault** from the command palette. Pick the payment write. Shipping and confirmation must be blocked. Delete the serial modifier on ProcessOrder without saving, repeat the fault and compare the requirements and modeled world. Each run starts fresh.
3. In input-flow.msf put the cursor on read(textBox) and use **MonadSharp: Trace Value**. Inspect the JSON next to the source. The input feeds the addition and database write. The audit write uses a constant. **MonadSharp: Inspect Flow** shows why the audit still waits. Try removing serial here too.

4. In contacts.msf hover Send, SendVerified and SendCustomer. Replace the customer argument to the latter two with employee. Check the distinct reasons for rejection and use Go to Definition on Email in the Send body.
5. In independent-fields.msf right-click the email literal and choose **MonadSharp: Follow Computation**. Fail the customerNumber read, then repeat with serial added before int main. Look at the mail write and the successful completion requirements. The same command on input-flow.msf shows the transformation at add.

6. In branch-return.msf follow `var second` and choose **Hold** on `main/second`. Compare the published value and the pending read. Change 1 to 10 and repeat. Follow `var number` to see the condition link.
7. In branch-local.msf hold the read inside the alternate branch. The unselected read settles as skipped.
8. In branch-consumer.msf hold the remote read. The local read supplies zero and the addition can already return 42.

### Choose a profile for this document

Outside Give v3 projects, the command line and server share [SourceProfile](../../Compiler/SourceProfile.cs).
From the repository root, run `dotnet run -c Release --project Monad.csproj -- profile auto examples/apps/calculator.msf`.
The JSON includes selection, execution profile and diagnostics. An explicit
`integer`, `text` or `data` argument overrides detection. This checks the
source profile. App manifests and library exports have additional validation.

Click **MonadSharp · Auto** in the status bar or run **MonadSharp: Select Profile**. The choice applies immediately to this buffer, including incomplete source. It survives edits and clears when the document closes or the language server stops. No project files or settings are written.

| Profile | IntelliSense and execution |
| --- | --- |
| Auto | Existing source detection and trusted sibling library resolution. Compatible text programs can run with deferred data semantics. |
| Integer | Integer analyzer, Run Reference and, for a saved local app with a manifest, Run Console App and Debug App. |
| Text | Straight-line text analyzer and text runtime. Play runs the text program. |
| Data | Mixed operations, deferred execution, Explain Data Dependencies and Inspect Data Program. Play runs the data program. |

Explicit choices bypass entry-point detection and sibling library diagnostics. A mismatch produces diagnostics from the selected compiler. Return to Auto for CLR project inspection. App debugging remains exclusive to integer apps. Trusted local execution still requires saved files and the SDK. Switching profiles clears the previous data inspection for that document.

For a visible difference, save this file inside the checkout and run it with input `ZZ`.

```text
text main(text source) { var ignored = Unhex(source); return source; }
```

Text evaluates the conversion and reports invalid hex. Data skips the unused conversion and returns `ZZ`.

### Write before the file is complete

Start an unsaved MonadSharp document with `int main(){var seed=1;var n=add(seed, ` and request suggestions. Look for seed, the second parameter of add and a working definition on the first argument. Complete the file with `seed);return n;}`. You can now run the reference model. Partial symbols describe lexical visibility. Only the strict compiler can approve execution.

### Transform text

Open [sort.msf](../Text/examples/sort.msf) from this checkout. Try removing the argument of `Sort` and requesting completions. The editor filters variables by the required kind. Restore the expression and save. With another document containing several lines open, choose **MonadSharp: Run Text Program**, select the document and compare the new output beside the source. You can also type a single line. Only the selected input goes to the local process.

In Auto, a `text main` signature enables [text](../Text/README.md) or mixed data analysis unless the file declares its own type named `text`. Graph inspection, stepping and the integer reference commands apply only to graph programs.

### Inspect a mixed program

Open [postage.msf](../Data/examples/postage.msf) in the focused [development launcher](debug.command). Choose **MonadSharp: Inspect Data Program** to record a mixed graph. The [walkthrough](DEBUGGING.md) follows a canceled read while a second remains active. **MonadSharp: Run Text Program** uses the language server's versioned `monadsharp/profile` response to select the existing text compiler or the mixed compiler. The inspector always uses mixed semantics. Ordinary text programs with unused failing conversions can behave differently under demand-driven inspection.

### Debug the app

Follow the [parallel debugger walkthrough](DEBUGGING.md). **MonadSharp: Debug App** stops the scheduler. **MonadSharp: Record and Inspect App** captures an uninterrupted run first. The Parallel execution view links active operations and dependency edges to recorded events.

### Launch compiled apps

In a trusted local checkout try completing `read(input.` or `write(output.` in a saved app. The editor reads the adjacent manifest, including unsaved manifest edits. In trip.msf hover over `input.flight` to see the host input. In trip.msf or calculator.msf choose **MonadSharp: Run Console App** or **MonadSharp: Open Browser App**. Both commands use a saved source file and its adjacent .app.json manifest in the trusted local checkout. **Run Reference** still operates on unsaved source with modeled resources. See the [application instructions](../Apps/README.md).

### Scope

One .msf buffer is a complete program. The server syncs full text and bounds diagnostic output. Incomplete end-of-file constructs can be informational while typing. Recovered declarations support navigation while strict checks still gate effects and execution. Expansion errors are reported on command. Run and inspection use at most 256 graph nodes. The stdio transport accepts messages up to 16 MiB. Keep files small. The server handles requests sequentially and does not interrupt analysis in flight.

The server supports LSP initialize, open/change/close, hover, definition, completion, signature help, references, document symbols, shutdown and exit. monadsharp/hostArgument checks whether the cursor is in a host resource argument. Only the client reads the manifest. Request extensions use textDocument with uri and version. Returned ranges use zero-based UTF-16 coordinates. The JSON describes one snapshot. Reissue after edits.

- `monadsharp/selectProfile` accepts `{textDocument:{uri,version,selection?},profile}` with `auto`, `integer`, `text` or `data`. It republishes diagnostics for the same version and returns `{uri,version,selection,profile}`. Here `selection` is the requested mode and `profile` is the effective runtime. Supply the previous selection in `textDocument.selection` to reject stale requests even when the text version is unchanged. Unknown profiles return -32602. Stale versions and selections return -32801. The existing `monadsharp/profile` query returns the effective runtime string.
- monadsharp/flow returns graphVersion, nodes with source ranges and outputs. Ids identify expanded occurrences. Calls and forwarded bindings can disappear in lowering.
- monadsharp/trace also accepts id, an occurrence from flow. Each via entry identifies an incoming producer and zero-based operand. This static slice follows explicit operands across helpers. Guards, success prerequisites and settlement order are separately labeled. The result can include disabled branches and omits implicit propagation through storage or external code.
- monadsharp/run optionally accepts fault, one modeled effect occurrence. A complete run returns the reference observation, static requirements for effects, one simulated schedule and an observation comparison. All resources are simulated. The order of one schedule does not imply required ordering. Alternatively supply hold with a read ID to withhold its attempt. The response includes hold and partial. With a hold, reference and matchesSource are null. Compare schedule IDs with the graph to find remaining work.

### Try a method on a returned value

[Welcome.gv](../../examples/learn/Welcome.gv) uses `string` in a standalone Give v3 project. The server offers a later record's fields and methods after `Make("Give").`, including during an incomplete edit. Signature help hides the implicit receiver. This uses a bounded syntax walk for hints. The compiler remains the authority for validity and accessibility. [Language 101](../../examples/learn/Language%20101.md) includes the exercise.

### Verify and package

For a focused delivery check, use a checkout with restored .NET projects, a POSIX shell, Python 3 and Node.js with `node:test` and WebAssembly support. The tests create temporary projects outside the checkout. They exercise the public launcher, the managed kit driver, CIL and Wasm output, starter prompts and replay locations.

```sh
dotnet build Experiments/OfflineKit/Tool -c Release --no-restore -m:1
dotnet build Experiments/RecordRunner -c Release --no-restore -m:1
node Experiments/Editor/tests/delivery.cjs
node Experiments/Editor/tests/folderStarters.cjs
node Experiments/Editor/tests/generatedLocations.cjs
```

To compare against a packaged copy, set `GIVE_EDITOR_ROOT` to the absolute extension directory that contains `package.json`. Use a trusted build from this checkout. Run `python3 -IB Experiments/Editor/run_tools.py check`, then repeat the three Node commands with `--published` after each filename. These checks compare plans, run the saved pair before and after a library edit, and compare compiler recordings. The desktop host tests below cover VS Code itself.

```sh
# build.sh also runs the protocol suite
sh Experiments/Editor/build.sh
dotnet build Experiments/Apps -c Release
host=Experiments/Apps/bin/Release/net10.0/Apps.dll
dotnet build Experiments/Bcl -c Release
node Experiments/Editor/tests/origins.cjs "$host" Experiments/Bcl/bin/Release/net10.0/Bcl.dll
dotnet build Experiments/Data -c Release
node Experiments/Editor/tests/dataTrace.cjs Experiments/Data/bin/Release/net10.0/Monad.Data.dll
node Experiments/Editor/tests/live.cjs
node Experiments/Editor/tests/debugState.cjs "$host"
node Experiments/Editor/tests/debugAdapter.cjs "$host"
python3 -B Experiments/DebugChecks/verify.py "$host"
sh Experiments/Editor/tests/host.sh
cd Experiments/Editor/client
npx --yes @vscode/vsce@4.1.1 package --no-rewrite-relative-links --out ../monadsharp-research.vsix
python3 -IB ../vsix_notices.py ../monadsharp-research.vsix
```

Packaging copies the project license and notice from the repository root.
The [archive check](vsix_notices.py) verifies the manifest license, project
and Unicode notices, the publisher icon and the license files of the locked
npm dependencies. Run it before sharing a VSIX or building a folder kit.
Review the upstream files and update the expected notices when changing a
dependency. See [third-party sources](../../docs/third-party.md).

The [Give 101 inventory](../LanguageBreadth/Give101.md#editor-coverage) lists the editing boundaries. After building, run `sh Experiments/Editor/tests/host.sh --give101` for the focused editor, console and [two-stage debugger](DEBUGGING.md#follow-a-constant-into-the-running-program) walkthrough in a disposable profile. The full host suite includes those checks. The optional macOS command below uses the TextMate and Oniguruma engines shipped with VS Code. It tokenizes the lesson files without opening the editor.

```sh
code_app="/Applications/Visual Studio Code.app/Contents"
ELECTRON_RUN_AS_NODE=1 "$code_app/MacOS/Code" Experiments/Editor/tests/grammar.cjs --textmate "$code_app/Resources/app/node_modules.asar"
```

From the repository root, run `sh Experiments/Editor/tests/host.sh --project` for the draft and saved-project desktop checks. After packaging, run `python3 -IB Experiments/Editor/tests/packaged.py Experiments/Editor/monadsharp-research.vsix --timeout` to load the unpacked VSIX outside the test workspace. This exercises default Restricted Mode. It then loads the packaged files through normal extension discovery in a second disposable profile, with workspace trust prompts disabled only for that controlled fixture. The optional `--timeout` also exercises the full two-minute launcher deadline. The file picker’s destination is supplied by the host test.

The host test runs in a disposable profile. Set CODE to the desktop executable for this test if the CLI returns before the host exits. The private VSIX includes the server and needs the .NET 10 runtime. It is not published.

## Inspect generated library calls

In [Conversation.msf](../Dialogue/Rules/Conversation.msf), hover ReadLine. Each prompt and read uses the terminal resource. **MonadSharp: Inspect CLR Calls** navigates to the source occurrence. For the same static dependencies in a tool, use [monadsharp/explainLibrary](server/ExplainLibrary.md) and inspect resource, previous and roots. A guard can still exclude an ordered operation.

Open [Orders.msf](../BatchPilot/Rules/Orders.msf) with its adjacent manifest. In a trusted local workspace, hover FetchQuote or use **MonadSharp: Inspect CLR Calls**. The client resolves a single matching sibling project and passes the manifest and current source buffers to [the server](server/ExplainLibrary.md). Use Go to Definition on CasePrice to open Discounts.msf. An unsaved rename in that file changes the diagnostic in Orders.msf. The local client accepts sibling files only, up to 256 sources and 1 MiB of UTF-8 text combined. Use the CLI for project imports. It does not load assemblies or run providers. For observed runtime transitions use [ClrTrace](../ClrTrace/README.md) or the batch host's `--trace` flag. The static call list includes paths which may never execute.
