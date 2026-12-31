# Give Language 101

<!-- cspell:words incursa monadsharp Graphviz -->

## Five minutes in VS Code

With Give installed, open [Give 101.code-workspace](Give%20101.code-workspace) and try these in order. Select the source tab, save, then click **▶** or press **⇧⌘P** and choose **Give: Run Give**.

| Open | Try | What to look for |
| --- | --- | --- |
| [Welcome.gv](Welcome.gv) | Run without input | **View → Output → Give** shows `Hello, Give!`. Delete `Greeting()` after the dot and use **Give: Show Suggestions** to put it back. |
| [Freight.gv](Freight.gv) | Run with `5` | The result opens beside the source. Expect `"23"`. Press **F12** on `extra` inside the loop to find its declaration. |
| [Tickets.gv](Tickets.gv) | Run with `3` | Expect `"39"`. Move `price = 15;` above the first local function to get `"45"`, then undo. |
| [FastId](../fastid/README.md) | Open `tmp/Give101/FastId.gv` with **⌘O** and run with `2` | See why two parsers read `80` differently. The lesson shows how to create a fresh copy. |

**Need suggestions?** Press **Control+Space** in a Give source file or choose **Give: Show Suggestions** from the Command Palette. For a blank file, type `console` and pick the starter. For a [debugging exercise](#5-stop-at-a-breakpoint-and-go-backward), try the print shop.

Open **Give 101.code-workspace** in VS Code, or double-click **Open Give 101.command** on this Mac. The workspace opens the full research checkout so Run can find its launcher. It assigns `.gv` to Give only in this workspace. To read this guide as a formatted page, press **⌘K V** with this tab selected.

## First run from a clean checkout

If you already have the Give extension, continue to the greeting. To try it without installing an extension, use the .NET 10 SDK, Python 3, Node.js with npm and VS Code desktop. From the repository root run the following in a POSIX terminal. The `code` command should be on your path.

```sh
sh Experiments/Editor/build.sh
code --new-window --extensionDevelopmentPath="$PWD/Experiments/Editor/client" \
    "$PWD/examples/learn/Give 101.code-workspace" \
    "$PWD/examples/learn/Language 101.md" "$PWD/examples/learn/Hello.gv"
```

Use the Extension Development Host window for the lesson. The [editor guide](../../Experiments/Editor/) explains what each command supports. To start in a terminal with just the .NET 10 SDK, run `./give run examples/learn/Hello.gv` from the repository root.

## Start with a greeting

Open [Hello.gv](Hello.gv) and click **▶** or choose **Give: Run Give** from the Command Palette (**⇧⌘P**). Look in **View → Output → Give** for `Hello, Give!`. There is no input prompt for this program.

```gv
namespace Learn;
import Give.Console;

public int main() {
    Console.WriteLine("Hello, Give!");
    return 0;
}
```

The namespace names your code. The import brings in the console. The host calls `main()` and displays each write in order. The integer you return is the exit status. Zero means success. Returning text from a pure calculation is also legal, but that hands a value to the caller.

Try changing the write to `Console.WriteLine("Hello, Give!" + " Me");`. Run again to see `Hello, Give! Me`. The `+` operator joins two text values, including variables and function results. For an integer, try `"Pencils: " + FormatInt(42)` or write `"Pencils: " + 42` in the current preview. The saved greeting test expects the original line, so it will catch this edit.

Try [Words.gv](Words.gv) with Give 0.14.6. It prints `Hi, 💡!`. Hover over the quoted message to see how Give counts it. The bulb is one Unicode scalar, two UTF-16 units and four UTF-8 bytes. [Names, letters and bytes](Text.md) shows which count to use. You can also [edit this exact program as a computation](../../Experiments/ModelLanguage/Text.md).

**Start from a blank file**

1. With Give 0.14.32 or later, open a new text file and choose **Give** in the language picker. Look for **Give draft · Auto** in the status bar.
2. Type `console` and pick the starter from **Show Give suggestions** or **Control+Space**. Edit the highlighted greeting. Inside `main`, typing `Console.` offers `WriteLine`.
3. Choose **Give: Create or Save as Give Project** in the editor title or Command Palette. Pick a new name such as `MyHello.gv` inside this workspace. The command creates `MyHello.gv` and `MyHello.gv.json`, then opens the saved copy. Your draft stays open. If the source is already saved and unchanged, the command creates only the missing project.
4. In the new tab look for **Give project · Auto**, then click **▶**. **Output → Give** shows progress, your greeting and the exit status. Save your edits before the next run.

**Already typed your own greeting?** If you wrote `int main(){ Console.WriteLine("Hello!"); }`, place the cursor on `WriteLine` and choose **Quick Fix → Complete Give console program**. Check the added namespace, import, public entry and `return 0;`, then continue with step 3. Nothing runs when you apply the edit.

If you see **Run Reference** on a new Give draft, check the installed extension version and choose **MonadSharp: Select Profile → Auto**. For a failed Give run, open **Show Problems**, correct the source and save. Use **Retry Run** or click **▶** again. The [editor guide](../../Experiments/Editor/README.md#when-run-takes-a-while) covers launch errors and timeouts.

## Add a number to a message

Open [Numbers.gv](../../Experiments/Editor/examples/Numbers.gv). In a scratch copy of the greeting, try these three lines inside `main` before `return 0;`.

```gv
int pencils = 4;
pencils += 2;
Console.WriteLine("Pencils: " + pencils);
```

You should see `Pencils: 6`. With `"Pencils: " + (4 + 2)`, the parentheses tell Give to add the numbers first. Without them, `"Pencils: " + 4 + 2` gives `Pencils: 42`. For a number on the left, write `FormatInt(pencils) + " pencils"`. See the [Give 101 checks](../../Experiments/LanguageBreadth/Give101.md) for a complete project and the older editor’s spelling.

## Write a label with values inside

Try `Console.WriteLine($"Pencils: {6 * 7}");`. You should see `Pencils: 42`. Use `{{` and `}}` to print braces in this form.

Open [Packing.gv](Packing.gv) and Run with 7. Its raw string uses three quotes so the JSON quotes and line breaks appear as written. Two dollar signs make a single brace ordinary text. Look for `{{pencils}}`. Go to Definition from the name inside, then change it to `{{pencils + 1}}`. Run again and expect 43. Undo the change and run `./give test examples/learn/Packing.gv` to check all five cases.

The [reference](../../Experiments/DeveloperPreview/Language.md#raw-strings-and-interpolation) shows how to include quotes and choose the indentation. Interpolation prints values directly. Use a JSON encoder before including arbitrary user text.

## Remove the brackets on a label

Open [Unwrap.gv](Unwrap.gv) and run it with `[café 📦]`. The program checks the first and last bytes, then gives back `"café 📦"`. Both brackets are one byte. Characters inside can take more than one.

`data[1..^1]` starts after the first byte. The end is one byte back from the end of `data`, so the last bracket stays out. The range is a temporary view. `Retain(payload)` copies those bytes so they can become a string.

Try `[1..^0]` in place of `[1..^1]` and run again. Why does the closing bracket appear? Undo and run `./give test examples/learn/Unwrap.gv` to check all seven inputs, including `[]` and missing brackets.

## Save five dollars each week

Open [Savings.gv](Savings.gv). Run it with `100` to get `500`. The loop starts with index zero and stops just before the number of weeks. Its update adds five to `dollars` on each visit. With zero weeks you keep your starting amount.

Try a million weeks. The result is `5000000`. Now replace the initial `0` in `var dollars = 0;` with `2147155967`. At 65,536 weeks you reach `2147483647`. The next deposit would exceed the signed `int` range, so 65,537 weeks now reports overflow. Undo and run `./give test examples/learn/Savings.gv`.

For an example that reads a sequence, try [the order scanner](../../Experiments/ExpressionChecks/Scan.gv). It uses `continue` to skip a zero and `break` to stop at 255. See [the sample orders](../../Experiments/ExpressionChecks/Batch.md) for the exact inputs.

## Add up seats in rows

Open [Orders.gv](Orders.gv). Each row has one more seat than the last. A seat costs five and the first row is free. Run with `3`. You get `25` because the second and third rows cost 10 and 15.

Inside the small block, follow `subtotal` to its declaration outside the inner loop. The assignment changes what the next visit sees. The name `price` belongs to the small block. Change the final `return total;` to `return price;` to see where it goes out of scope. Undo the change.

Try `break;` in place of `continue;`. Now the first free row ends the outer loop and the answer is zero. Restore `continue;` and run `./give test examples/learn/Orders.gv` for six cases. See [blocks and assignment](../../Experiments/DeveloperPreview/Language.md#blocks-and-assignment) for an example with an early return.

## Read a field inside a loop

Open [Freight.gv](Freight.gv). Run with `5`. The first parcel costs seven and each extra parcel costs four, for a total of `23`. Follow `order.rates.extra` to the field declared in `Rates`.

Try replacing `Rates(7, 4)` with `Rates(7, 1 / 0)`. Run with `1` and you still get seven. Run with `2` and the second parcel needs the extra rate, so the division fails. Undo that edit and run `./give test examples/learn/Freight.gv`.

## Read the latest batch

[Readings.gv](Readings.gv) divides 120 by the number of samples. It stores the average and sample count together. `batches[^1]` picks the final batch. Try three inputs from the repository root.

```sh
printf 7 | ./give run examples/learn/Readings.gv -
printf 0 | ./give run examples/learn/Readings.gv -
printf '%s' -1 | ./give run examples/learn/Readings.gv -
```

Seven samples give an integer average of 17. For zero samples the program reads just the count and returns `-1`. It never asks for the average, so the division stays idle. A negative count breaks the rule in `Valid`. The terminal prints `Give requirement failed.` and the test file calls this failure `Contract`. Run `./give test examples/learn/Readings.gv` for all five cases. The [array guide](../../Experiments/DeveloperPreview/Language.md#what-gets-checked) explains when Give needs each field.

## Keep the early price

Open [Tickets.gv](Tickets.gv) and run it with `3`. Two early tickets cost 12 each. One regular ticket costs 15. The total is 39.

Read `(int count) => count * price` as “take an integer named count and return count times price.” The local function `early` has a block because it also checks for an empty order. It keeps the price that was in scope at its declaration. The later assignment sets the price for `regular`.

Move `price = 15;` to just before `var early`. Run again with `3`. Now all three cost 15 and you get 45. Undo the edit and run `./give test examples/learn/Tickets.gv` to check all eight orders. [Local functions](../../Experiments/ExpressionChecks/Lambdas.md) explains how to share a calculation across calls.

## Adjust one receipt

Open [Adjustments.gv](Adjustments.gv). Run `printf 50 | ./give run examples/learn/Adjustments.gv -`. The result is `"Before 700, after 650, standard 625"`. The build starts with 500 cents and adds 125 to make the standard receipt.

In `main`, `mut order.Charge(75);` changes the local order to 700. The next line remembers that price. Then `Discount(discount, mut order);` changes just the order. Try 701 to see the receipt's nonnegative check fail. Try replacing the last argument with `mut Standard`. Give refuses to write to a constant. Undo the change and run `./give test examples/learn/Adjustments.gv` for all five cases. See [writable calls](../../Experiments/UpdateChecks/README.md) for the full rules.

## Split a penny

Try [Signals.gv](Signals.gv) with `170`. In binary, the request is `10101010`. The high bit is on, so you see a check mark. The reply clears the high bit and sets the low bit. The new value is `00101011`, or `43`. The original stays `170`. Change `reply[0] = 1;` to `reply[0] = 0;` and predict the answer before you run it. Then try `2` in that position. A bit only accepts `0` or `1`. Undo your edits and run `./give test examples/learn/Signals.gv`.

Open [Penny.gv](Penny.gv) for the checked arithmetic trial. Run with `1`. Splitting a cent in half gives half a cent. The price library rounds that tie to the even cent, zero. Two separately rounded halves add to zero. Adding first makes two cents, and dividing by two gives one. The program reports the difference, `1`.

Try `3`. Each half now rounds to two, so you get `-1`. Follow `+` or `/` in `main` to the implementation that supplied its rule. The [arithmetic guide](../../Experiments/ExpressionChecks/Arithmetic.md) shows what happens on overflow and how to inspect the compiled rules.

## Check the string inside a card

Open [Cards.gv](Cards.gv). Run it with `10`. The card has earned a reward and its next score is 11. Give returns one string. A program reading that string as JSON cares about the commas and quotes inside it.

Add a comma after `{{points >= 10}}`, the last value in the object. The [editor](../../Experiments/EmbeddedLanguages/) underlines that comma. Give can still return the string, but a JSON reader would reject it. Choose **Quick Fix** on the comma and remove it. Save, then run `./give test examples/learn/Cards.gv`.

The comment above `Card` asks for help with JSON in its `details` argument. Removing that comment removes the hint. It never changes what `Card` returns. Keep user text out of hand-built JSON and use a serializer when inserting data that needs escaping.

## Complete a method on a returned value

Open [Welcome.gv](Welcome.gv) with Give 0.14.2 or later. If an earlier version was running during installation, save your work and choose **Developer: Reload Window**. Run the file to print `Hello, Give!`. The program starts at `main`. Both the helper and the record it returns are declared later.

1. In `Make("Give").Greeting()`, delete `Greeting()` and leave the dot. Press **Control+Space** or choose **Give: Show Suggestions**. Look for `name` and `Greeting`.
2. Choose `Greeting` and include the parentheses. Use **F12** on its name to jump to the record method. Hover shows `string Greeting()`. The caller already provided the receiver.
3. Change the expression to `Make("Give").name`. The exclamation point disappears because the method added it. Undo, save and run again.

`string` and `text` mean the same thing. Use `string` in new code. The program explicitly writes a string to the console and returns a numeric exit status. Run `./give test examples/learn/Welcome.gv` to check the original output.

For a larger example, open [Invoice.gv](../invoice/Invoice.gv), run it and enter `3`. It prints `Invoice 375 cents`. Try `0` and `-1`. The first takes the free branch. The second fails the record requirement before printing anything. [Compare the proposed syntax](../../LANGUAGE_DESIGN.md) for the same problem.

## Clean a guest list

Open [GuestList.gv](GuestList.gv). It takes a string, trims the names, drops duplicates and returns a sorted list. Try the [text lesson](Text.md) to see why two apparently interchangeable calls can give a different answer. The lesson also shows how to find the last Unicode scalar and inspect an out-of-range read.

## Put helpers next to their data

Run [Classes.gv](Classes.gv) with `7`. It prints `Pencils: 42`. The header comes first. After that, you can put the record and static class above or below the function that uses them.

```gv
namespace Learn;
import Give.Console;

public int main(int n) {
    var box = Box(n);
    Console.WriteLine(Concat("Pencils: ", FormatInt(box.Total())));
    return 0;
}
static class Math {
    int TimesSix(int n) { return n * 6; }
}
record Box {
    int count;
    operation int Total() { return Math.TimesSix(self.count); }
}
```

`Math.TimesSix` needs no instance. A static class in this preview groups functions and has no shared mutable fields. `Total` belongs to each box, so inside that operation you can type `self.` to see the box fields. There is no receiver in `main` or a static function.

From a terminal at the repository root, try the same programs and their saved output tests.

```sh
./give run examples/learn/Hello.gv
printf 7 | ./give run examples/learn/Classes.gv -
./give test examples/learn/Hello.gv
./give test examples/learn/Classes.gv
```

Try `./give inspect examples/learn/Receipt.gv` to see why two messages appear in order. The [receipt walkthrough](../../Experiments/DeveloperPreview/README.md#inspect-ordered-output) explains what happens when a later calculation fails. Use the pure example below for replay debugging.

## 1. Run a pure calculation

1. Press **⌘P**, type `examples/learn/First.gv` and open the [starter](First.gv).
2. Look for **Give project · Auto** in the status bar. The extension's installed name is **MonadSharp Research**. The language is **Give**.
3. Save with **⌘S**. Click the **▶** in the editor title or press **⇧⌘P** and choose **Give: Run Give**. Type `7` and press Return.
4. The result opens in a second editor as `"42"`. The command uses JSON strings for integers so other tools can read them without losing precision. The program did integer arithmetic.

Here is the entire program.

```gv
// Each box holds six pencils. How many pencils are in the order?
int Pencils(int boxes) {
    return boxes * 6;
}

int main(int boxes) {
    return Pencils(boxes);
}
```

Think of `main` as a function the host calls with your input. The first `int` is its return type. `int boxes` declares the parameter. `Pencils` is a second function, and its result can go straight into a return expression. No class or print statement is needed.

## 2. Try IntelliSense

In `First.gv`, try these at the **call** to `Pencils` on line 7.

| Action | What to look for |
| --- | --- |
| Hover over `Pencils` | Its function signature |
| Put the cursor just before `Pencils` and use **Trigger Suggest** from the Command Palette | A completion for `Pencils` |
| ⌘-click `Pencils` or use **Go to Definition** | The declaration on line 2 |
| Replace `Pencils(boxes)` with `Pencils(true)` | The type checker flags `MS5108`. Open Problems with **⇧⌘M**. |
| Undo with **⌘Z**, then save | The diagnostic clears |

Suggestions help while you type. They are not exhaustive and a suggested name can still be invalid for the surrounding expression. Give checks both branches of a choice even when only one will run.

### Try a decision inside a decision

Open [Boxes.gv](Boxes.gv). Use **Give: Run Give** with `0`, `1`, then `7`. The program prints `No boxes.`, `One box holds 6 pencils.`, then `7 boxes hold 42 pencils.` on separate runs.

The first `if` rejects negative input. The `else if` handles zero. Only the final `else` calculates the pencil count. Inside that block, both branches of the second decision can use `count`. Try **Go to Definition** on either use. Move your cursor to the zero branch and trigger suggestions. There, `count` is out of scope.

Run `./give test examples/learn/Boxes.gv` to check five cases. The smallest signed integer is negative, so the program rejects it before multiplication. The largest reaches the multiplication, overflows, and prints nothing. Every path through a terminal `if` needs a return, including the final `else`.

Try [Fares.gv](Fares.gv) next. The `if` expression chooses a ticket price. You can call `Total` directly on that result. [Compare four and five people](../../Experiments/LanguageBreadth/README.md#choose-a-fare-before-calling-a-method) and see which branch ran.

## 3. Create a file from scratch

The small project has two required files and an optional test file. In the VS Code Explorer, create both files in `examples/learn`. Save each before running.

### Double.gv

```gv
int main(int n) {
    var doubled = n * 2;
    return doubled;
}
```

### Double.gv.json

```json
{"schema":"give.project.v3","source":"Double.gv"}
```

The adjacent project file selects the language and points to the source. Match capitalization and keep the `.gv` in the manifest filename. Run `Double.gv` with `21` to get `"42"`. A file can hold several helpers and types. The filename does not introduce a namespace.

For a larger starting point, open **Terminal → New Terminal** and run the following from the repository root. Choose a new folder name each time. The scaffold includes source, manifest and tests.

```sh
./give new examples/learn/MyShop
./give test examples/learn/MyShop/Booklet.gv
```

## 4. Understand the language through an order

Open [Shop/Booklet.gv](Shop/Booklet.gv). This is an editable copy of the starter project. Give it a page count. Each folded sheet holds four pages, and the order is for twelve copies.

- **Records** group immutable values. `Job(pages, 12)` constructs a job. `job.pages` reads a field.
- **Contracts** describe valid values. `requires Printable` checks that pages and copies are positive. Input `0` fails construction.
- **Local values** use `var`. Give infers their types. Two uses of one binding share the calculation.
- **Choices** produce values. In `if (pages % 4 == 0) { 0 } else { 1 }`, the remainder determines whether a partial sheet is needed. Only the selected arm is demanded.
- **Arithmetic** uses signed 32-bit `int` or signed 64-bit `long`. Integer division truncates toward zero. Overflow is checked by default. `bool` holds `true` or `false`. `string` and `bytes` distinguish characters from encoded data.

Try `14`, `16` and `17`. The first two give `"48"`. The last gives `"60"`. One more page requires one more sheet for each copy.

## 5. Stop at a breakpoint and go backward

1. In the saved `Shop/Booklet.gv` click the gutter next to the final return on line 19.
2. Run **Give: Replay Scalar Trace** from the Command Palette and enter `14`.
3. Replay stops at entry. Continue to the breakpoint. In **Run and Debug → Variables**, look for **Value** equal to `48`.
4. Use **Step Back** to return to line 18. Stop the session before editing.

This command records the computation once, then steps through its events. Stepping backward does not rerun an operation. A single source line can correspond to several events. In `First.gv`, line 3 first produces the constant `6`, then the product `42`.

## 6. Run and test from Terminal

In a new terminal, start at the repository root, in the folder containing the executable `give`.

```sh
app=examples/learn/First.gv
./give check "$app"
printf '7' | ./give run "$app" -
./give test "$app"
printf '7' | ./give inspect "$app" -
./give analyze "$app"
```

`check` checks types. `run` reads input from standard input when the last argument is `-`. `test` runs the five [saved cases](First.gv.tests.json), including overflow. `inspect` with input shows what actually ran, with source lines and values. `analyze` shows what the compiler can establish before running.

**Try a failing test.** Change the multiplier in `First.gv` from `6` to `8`, save and run with `7`. The answer changes to `"56"`. Run `./give test "$app"` again. The original expected result catches the change. Undo, save and rerun to get five passing cases.

## 7. Navigate a library across files

**Move a calculation out of a Console program.** In [the Console lesson](ConsoleLibrary/README.md), print 5 and 15, move the increment into a library, then change the rule. Test the exact output and compare the saved source with a pinned copy. Run the interactive caller in VS Code with **Give: Bind Library Consumer** and **Give: Run Give**. With the development extension, [find which addition failed](ConsoleLibrary/README.md#find-which-addition-failed) in a completed run.

**Write a library and use it twice.** In [the packing lesson](TileShop/README.md), a warehouse and a till use the same rule to round up boxes of tiles. Run both sets of saved cases, change the rule, see why an outdated pin fails, then compare a checked Give plan with a local CIL program. The lesson includes every file and terminal command. No provider or read approval is needed.

**Follow a constant across files.** Before running the interactive program, [trace its starting value](ConsoleLibrary/README.md#see-where-the-5-came-from). Watch the library calculate 10 and the caller save 5. Only the separate run asks for input.

**Keep similar numbers distinct.** The [temperature lesson](Temperature/README.md) shows why a reading of 0 °C converts to 32 °F while a change of 0 °C converts to a change of 0 °F. Try the wrong unit and repair it in VS Code. Use **Give: Bind Library Consumer** with project files or a pin. To follow the same operation from two different calls, [replay a pinned library](Temperature/README.md#replay-two-calls-into-a-pinned-library). If standalone `give test` reports `GV4012` on an import, follow either lesson to select the package, entry and module explicitly.

**Select a field or finish the whole calculation.** [Label Studio](LabelStudio/README.md) puts 12 labels on a sheet. Count a big order, try to price it, then add `serial` to see which failures reach the caller. Open `PrintCost.gv`, save all files and choose **Tasks: Run Task** → **Give: Run Local HTTP**. [Try the local server](LabelStudio/README.md#run-the-vs-code-task) with `13`, change the price in a copy and try it again.

**Start from an empty folder.** [Build a length service](Units.md) from two new Give files. In a private Mac folder kit, pause a real HTTP request at the multiplication and step through the calculation. Use **Give: Test Bound Cases** to check [six saved predictions](Units.md#save-the-six-predictions) before starting another server. With a checkout, [run the compiled service](Units.md#use-the-checkout-task), repair a wrong unit and explain why one request overflows while the next one succeeds.

**Reuse the units in another program.** From the checkout, [store eight cut lengths](../collections/inventory/README.md) and use a second library to look one up. Replace an overflowing cut, run the saved tests and see why a page of inches rejects millimetres. Then [turn the lookup into a library](../collections/inventory/reuse/README.md) and see how another program keeps the original answer until you update its dependencies.

**Navigate without project files.**

Open [Math.gv](../service/Math.gv) and [Api.gv](../service/Api.gv) in separate tabs. Double-click each tab to keep it open. Choose **Give: Bind Open Package** and select just these two files. In `Api.gv`, go to the definition of `Quote` inside `Total` to jump into `Math.gv`. The helper `Scale` is private to its namespace.

Use **Give: Detach Open Package** when done. This editor mode works on explicitly selected open sources without project manifests. It has no workspace-wide rename or package debugger. Return to `First.gv` or `Shop/Booklet.gv` for the Run and Replay commands.

## If something looks wrong

- **Graphviz or plain text** — Open the supplied workspace, then choose **Give** from the language mode at the bottom right. The internal language ID is `monadsharp`.
- **Missing Run button** — Select the source tab, check that its sibling manifest exists and is saved, and select **Auto** in the profile picker. The JSON result tab is not runnable.
- **Restricted Mode** — VS Code requires a trusted local checkout for project detection and execution. Review the folder before trusting it. Keep the repository root open so the extension can find its launcher.
- **No suggestions** — Confirm **MonadSharp Research** is enabled under Extensions. Run **Developer: Reload Window** and check **View → Output → MonadSharp Reference**. The language server and launcher need .NET 10 on PATH. Terminal commands for creating and testing projects also use Python 3.

[Full language reference](../../Experiments/DeveloperPreview/Language.md) · [Editor capabilities](../../Experiments/Editor/README.md) · [From project to bundle](../../Experiments/DeveloperPreview/README.md)
