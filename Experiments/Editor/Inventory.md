# Try Give with one input

Bin 7 holds a 13-inch offcut. The shop wants its length in tenths of a millimetre. What happens when someone replaces it with a 14-inch cut? A saved test will tell you exactly which customer sees the change.

## Open a practice folder

Use the **Give Workbench** kit on a Mac with VS Code in Applications, Python 3.10 or later and the .NET 10 SDK. Copy the **Inventory** example folder somewhere you can edit, such as your Documents folder. Keep the launcher and its tools outside that copy. Double-click **Open Give.command**, select your copy and allow Workspace Trust if you trust the files. Leave Terminal open while you work. Your normal extensions and settings stay in their own profile.

If you are using the checkout, copy `examples/collections/FrozenDictionary.gv`, `inventory/Length.gv`, `inventory/bins/typed/frozen/{Stock,Locations}.gv`, `inventory/bins/Desk.gv` and `inventory/bins/typed/Counter.gv` from the collections directory into one new folder. Include each adjacent project and both `.tests.json` files. Launch the folder kit built from this version.

## Try a bin

1. Open `Desk.gv`, `Stock.gv`, `Locations.gv`, `Length.gv` and `FrozenDictionary.gv`. Double-click each tab to keep it open. You may see missing imports until the next step.
2. Press **⌘⇧P** and run **Give: Bind Library Consumer**. Select those five files and confirm. Leave `Counter.gv` out for now.
3. Click `Desk.gv` and choose **Give: Run With Input**. Enter `7`. You should see **Desk.main(7) · 3302**. Look at `Length.gv` to see why. One inch is 254 tenths of a millimetre.
4. Try `1` for zero, `2` for the spare length 508 and `12` for Overflow. Input 0 violates the positive-bin rule and produces Contract. Use **View → Output** and choose **Give** for details.

The command needs no test file. It runs the selected program once for each confirmed input. To run the saved predictions in both execution modes, select `Desk.gv` and choose **Give: Test Bound Cases**. Expect **PASS Desk.main · 11 cases, checked and prepared**. Open `Desk.gv.tests.json` to see the predictions.

In `Locations.gv`, use **Go to Definition** on `number` in `equality(number)`. It points to the field of `BinId`. **Find All References** includes a precondition in `Stock.gv`. Hover over `ordinal` to inspect the field used for indexing. Change `ordinal(number)` to `ordinal(missing)`, see the diagnostic, then undo.

## Test a function that returns whole queues

Use a Workbench build with **Give: Test Component**. Copy **Queues**
outside the kit and open the copy with **Open Give.command**. The input
is a list of print tickets. Each ticket has a station, a 64-bit ID and its
own list of notes. The result has one queue per station.

1. Open `Buckets.gv` and `Sorter.gv`. Choose **Give: Bind Library Consumer**
   and select both files.
2. In `Sorter.gv` select the word `Route` on its declaration. Choose
   **Give: Test Component**. Review `Sorter.Route` in the input box and
   press Return. Seven cases should pass in checked and prepared modes.
3. Open `Sorter.gv.tests.json`. In the second case change the ticket ID
   under `value` from `"9007199254740993"` to `"9007199254740992"`.
   Leave `input` alone. Save and select `Route` in `Sorter.gv` again.
4. Run the same command. The report points to
   `value[0].fields.jobs[0].fields.id` and shows both numbers. They differ
   by one. Keep the quotes around each number to preserve every digit.
5. Undo the prediction change, save and test again.

The command checks the complete saved result or the expected Give failure.
It stops at the first mismatch. It accepts one pure input and one result,
including nested records, alternatives and arrays. Keep all files saved
and the same binding selected while it runs. A typed component test does
not start an HTTP server or a debug session.

## Follow an overflow through three files

Use the Workbench build that includes input replay. Save All and bind the five Desk files again after any edits.

1. Open `Desk.gv`. Choose **Give: Run With Input** and enter `12`. The result is **Overflow**.
2. In `Length.gv`, set a breakpoint beside `return distance.amount * TenthsPerInch;` on line 11. Switch back to `Desk.gv` and choose **Give: Replay Last Run**. Choose **Continue** until you reach `Mul`. The constant load shares that line.
3. The multiplication failed. In **Call Stack**, follow the calls back to `Stock.Lookup`, `Stock.Cut` and `Desk.main`. Select the top frame and choose **Give: Show Recorded Call or Operation** to select the multiplication.
4. Choose **Step Back** and step forward again. The next caller sees the failure propagate. **Variables → Recorded event** keeps the final outcome separate from each operation. The recording does not contain intermediate argument values.

Try `0` and `1000` from Desk. Both return **Contract** before the multiplication executes. Replay each input and choose **Continue**. Zero fails a generated check in `Stock.Cut`. You see **Unmapped runtime operation** because that check has no source range. Later events marked **propagated** show where the failure traveled. For 1000, the failed check points directly to the written condition in `Stock.Lookup` on line 21. Clear the breakpoint when done.

Replay reads the completed run in memory. It never invokes the program again. It needs an intact recording, the same binding and unchanged saved files. Another input attempt replaces the previous history. If the log reaches its limit, **Output → Give** still shows the outcome. **Test Bound Cases** checks predictions separately and does not make a replay.

## Catch a changed input

In `Stock.gv`, replace `Inches(13)` with `Inches(14)`. Save All, bind the same five files again, and test from `Desk.gv`. Case 2 expected 3302 and now gets 3556. Restore 13, save, bind and rerun. The original results return.

## Find a bin without converting its contents

Open `Counter.gv`. Bind the same four libraries with **Counter** in place of **Desk**. Run with input `12` and expect position 2. The lookup never needs the conversion. Replay this run and try the same multiplication breakpoint. It stays unverified. Test from `Counter.gv` for five passing cases.

## Count distinct stops

Quit the private window with **⌘Q**. Copy the kit’s separate **Picking** folder and reopen **Open Give.command** with that copy. Choose **Give: Bind Library Consumer** with `Picking.gv`, `Locations.gv` and `Set.gv` open. Picking has its own `Locations.gv` and only uses equality to identify repeated stops. Keep the two owners separate.

From `Picking.gv`, run `7` for 3 stops, then `8` for 4. The morning picks are 7, 12, 7 and 1. Adding a new bin changes the count. Adding 7 again leaves it alone. Try the seven saved predictions.

Only explicitly selected pure files run here. Save your edits before running or testing. To stop at a breakpoint during a real HTTP request, follow **Start.md** in a fresh folder with the two-file units example.
