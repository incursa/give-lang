# Debug your first Give HTTP request

Build a service that takes whole inches and returns **tenths of a millimetre**. Twelve inches is 304.8 mm, so the answer is the integer `3048`. You’ll stop inside the conversion while the caller waits for that answer.

## Open an empty folder on this Mac

In the Give folder kit, double-click **Open Give.command** and choose **New Folder**. Call it `Give Inches`. Alternatively, open Terminal in the kit directory and run this command.

```sh
python3 -IB open_folder.py "$HOME/Give Inches"
```

Leave that terminal open. Trust only a folder you control. This opens a private VS Code window with the kit’s compiler and debugger. Your installed extension stays as it was. You need VS Code in Applications, Python 3.10 or later and the .NET 10 SDK on your path. No Give checkout is needed.

## Write two files

Press **⌘N** in the private window. Click **Plain Text** in the status bar and choose **Give**. Paste the first program below. Press **⇧⌘P**, choose **Give: Create or Save as Give Project** and save in the new folder. Repeat with a second new Give file for the caller. The command saves a `.gv.json` project beside each file.

You can also choose **Give: Show Suggestions** in each empty draft. Select `length` for the library and `bench` for the caller. These insert the programs below. Save each one with the same project command.

Save the library as **Length.gv**. The two records carry integers with different meanings. Only `Inches` is valid here.

```gv
namespace Length;

public record Inches { int amount; }
public record Millimetres { int amount; }

private const int TenthsPerInch = 254;

public int ToTenths(Inches distance)
    requires(distance.amount >= 0)
{
    return distance.amount * TenthsPerInch;
}
```

Save the caller as **Bench.gv**. Its job is to label the incoming number as inches and pass it to the library.

```gv
namespace Bench;
import Length;

public int main(int n)
{
    return ToTenths(Inches(n));
}
```

## Stop inside a real POST

1. Keep both saved tabs open. Choose **Give: Bind Library Consumer** from **⇧⌘P**. Tick **Length.gv** and **Bench.gv**, then press Enter.
2. In **Length.gv**, click the gutter beside `return distance.amount * TenthsPerInch;` on line 11.
3. Switch to **Bench.gv** and choose **Give: Debug Local HTTP**. Wait for **Listening on** in the Debug Console.
4. Click **Give HTTP** in the status bar to copy a curl command. Open **Terminal → New Terminal**, paste and press Enter. The request waits at the breakpoint.
5. Look in **Run and Debug → Variables**. At the first stop, `distance.amount` is **12**. Click **Step Over** twice. The first step loads **254** from line 6. The next shows **3048** on line 11. Expand **Evaluated operands** to see both numbers.
6. Click **Continue**. The same POST returns HTTP 200 with `{"success":true,"result":3048}`.

Press ↑ in that terminal to recall the command. Change `"input":12` to `"input":8454661` and run it. Click **Continue** at the first stop to reach the multiplication. Inspect **Overflow** and click **Continue** again for HTTP 422. Try **12** again on the same server. Each breakpoint shows an operation that just completed.

**Stop** closes the server. Editing a file also ends the session. Try changing `254` to `250`, save both files, bind again and restart. Copy a fresh curl command because the port can change. With the edited factor, `12` gives `3000`. Restore `254` when you finish.

## Save the six predictions

With `254` restored, open a new text file and save this as **Bench.gv.tests.json** beside `Bench.gv`. Keep the separate project file `Bench.gv.json`.

```json
{
  "schema": "give.tests.v1",
  "cases": [
    {"input":"12", "value":"3048"},
    {"input":"-1", "failure":"Contract"},
    {"input":"0", "value":"0"},
    {"input":"8454660", "value":"2147483640"},
    {"input":"8454661", "failure":"Overflow"},
    {"input":"12", "value":"3048"}
  ]
}
```

Switch to **Bench.gv**, bind the two Give files again and choose **Give: Test Bound Cases**. Look for **PASS Bench.main · 6 cases, checked and prepared**. This runs locally without starting a server. The last case repeats 12 to check recovery after the overflow.

Try changing the expected `Overflow` to `Bounds` in the test file and save. Run the command from **Bench.gv** again. Case 5 should report **Expected Bounds, got Overflow**. Restore `Overflow`. If you edit the library factor to `250`, save and bind again, case 1 will report **Expected 3048, got 3000**.

Restore `254` and save. Quit the private app with **⌘Q**. Your project files stay in your folder.

## If something goes wrong

- If **Debug Local HTTP** is unavailable, use the private kit window, open both saved projects and bind just those two sources. Switch back to **Bench.gv** before launching.
- If the first line of `Bench.gv` after the namespace reports `GV4001`, check that `import Length;` matches `namespace Length;`. If `MS3058` points to `Millimetres(n)`, use `Inches(n)` instead. A missing number after `TenthsPerInch =` belongs in the library. Save, bind again and restart.
- If curl waits, look at the highlighted operation in VS Code. The server can stop twice on line 11. Press **Continue** after the multiplication to return the result. If you stopped or edited, launch again and copy the new request.
- An input of `-1` fails the contract before the multiplication. A value of `8454660` fits in a signed 32-bit integer. One more inch makes the multiplication overflow.

The debug server runs the checked evaluator once per request. It listens only on `127.0.0.1` and accepts one calculation at a time. An overlapping POST gets 409. For reverse stepping, **Give: Replay Linked Scalar** runs a separate input. The compiled HTTP service uses a different host.

## Use the checkout task

If you already have the Give checkout, you can also publish this example as compiled CIL. The checkout task runs on macOS or Linux with the .NET 10 SDK, Python 3.10 or later and the 0.14.40 extension. Open [Give 101](Give%20101.code-workspace) in VS Code and trust your local checkout. From its root create a new folder in the terminal.

```sh
mkdir -p tmp
mkdir tmp/inches
```

Save the [two Give projects above](#write-two-files) in `tmp/inches`, or copy both sources and their `.gv.json` siblings there. Open these copies in the checkout window. This task reads the files on disk. Save All before each launch.

## Make a mistake and fix it

1. In `Bench.gv` change `Inches(n)` to `Millimetres(n)`. **Save All**. Keep the saved `Bench.gv` tab active.
2. Choose **Tasks: Run Task** → **Give: Run Local HTTP**. At the library prompt type `Length.gv` and press Enter. The path is relative to the caller. Pressing Enter alone selects `Sheets.gv` for the [print shop](LabelStudio/README.md#run-the-vs-code-task).
3. The task stops before listening. `MS3058` points to the wrong argument in the caller. Change it back to `Inches(n)`, save and run the task again with `Length.gv`.
4. Wait for **Listening on**. Keep the **Serving plan** digest handy. Type each number below on its own line in the task terminal.

| Inches | HTTP | Result or failure |
| ---: | ---: | --- |
| 12 | 200 | 3048 |
| -1 | 422 | Contract |
| 0 | 200 | 0 |
| 8454660 | 200 | 2147483640 |
| 8454661 | 422 | Overflow |
| 12 | 200 | 3048 |

The contract rejects negative lengths. Multiplying 8,454,661 by 254 gives 2,147,483,894, above the signed `int` maximum of 2,147,483,647. Only that request fails. A saved edit leaves the running version in place. Press **Ctrl+C** to stop. Rerun the task to publish a change.

If the task reports a missing caller project, open the saved caller and use **Give: Create or Save as Give Project**. For `GV4001` on an import, compare the imported name to the namespace at the top of the selected library. A typo in the library such as `= ;` points to `Length.gv`. Correct it to `= 254;`, save and start again.

## Explain the overflow

Use a normal terminal at the checkout root. This command records a separate computation from the saved files. It works with the server stopped. The server never records your requests for replay.

```sh
d=tmp/inches
printf '8454661\n' | ./give trace --source "$d/Length.gv" "$d/Bench.gv" - > "$d/trace.json"
python3 - "$d/trace.json" <<'PY'
import json, sys
with open(sys.argv[1]) as file:
    trace = json.load(file)
print(trace["entry"], trace["input"], trace["failure"])
print("Plan", trace["planSha256"])
print("Library", trace["librarySha256"])
fault = next(e for e in trace["events"] if e["phase"] == "fault")
caller, operation = trace["origins"][fault["slot"] - 1]
print(fault["operation"], "in Length.gv at", operation["line"], operation["column"])
print("Called from Bench.gv at", caller["line"], caller["column"])
PY
```

Expect `Bench.main 8454661 Overflow`. The failing multiplication is at line 11, column 12 in `Length.gv`. Its call is at line 6, column 12 in `Bench.gv`. Compare **Plan** to **Serving plan**. Now insert a blank line above the multiplication, save and repeat the trace. The calculation and plan stay the same. The library digest and line number change.

With the [development extension](../../Experiments/Editor/DEBUGGING.md#replay-a-price-from-two-editable-files), bind these two saved sources using **Give: Bind Library Consumer** → **Use sources only**. Leave record entries blank. In `Bench.gv` choose **Give: Replay Linked Scalar**, enter `8454661` and continue to the fault. Use **Give: Show Recorded Call or Operation** to see the caller.

## Run saved cases in the checkout

Put the [six predictions](#save-the-six-predictions) in `tmp/inches/Bench.gv.tests.json`. Pack the current library and use its exact digest. After a library edit, repeat all four lines to test the changed version.

```sh
d=tmp/inches
./give pack Length "$d/Length.gv" > "$d/length.json"
pin=$(shasum -a 256 "$d/length.json" | cut -d ' ' -f 1)
./give test --package --entry Bench.main --module "$d/length.json" "$pin" "$d/Bench.gv"
```

Expect `PASS Bench.main · 6 cases, checked and prepared`. Try changing one prediction to see which case fails. Restore it when you are done.
