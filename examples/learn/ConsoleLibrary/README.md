# Use a library from a Console program

[Show.gv](Show.gv) prints an integer before and after a library call. The program owns the Console. A second file, [Steps.gv](Steps.gv), owns the calculation.

```give
namespace Lesson.Steps;

private int Twice(int n)
{
    return n + n;
}

private const int Increment = Twice(5);

public int Advance(int x)
{
    return x + Increment;
}
```

The compiler calculates `Increment` as 10 when it builds the library. Only `Advance` is public. The caller imports both `Give.Console` and `Lesson.Steps`, declares `int x = 5;` and then assigns `x = Advance(x);`.

## Run from source

Start in the folder containing `./give` in this checkout. Use a POSIX shell, Python 3.10+ and the .NET 10 SDK. Keep the same terminal for the whole lesson. The commands copy the examples into a new folder so you can edit them freely.

```sh
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/ConsoleLesson.XXXXXX")
cp examples/learn/ConsoleLibrary/*.gv* "$d/"
./give check --source "$d/Steps.gv" "$d/Show.gv"
./give test --source "$d/Steps.gv" "$d/Show.gv"
./give run --source "$d/Steps.gv" "$d/Show.gv"
```

Expect one passing case and these four lines.

```text
Starting program...
Hello!
Value of x: 5
New value of x: 15
```

Each caller has a [v3 project](Show.gv.json) next to it. Its [saved cases](Show.gv.tests.json) check the exact output, including the last newline, and either the exit status or a failure. If you see `GV4012`, check that you supplied the library before the caller. Give uses only the files you select.

## Keep a specific version

Pack the library once. A pin is the expected SHA-256 of the exact module file. The value below belongs to the unedited example. For a dependency from someone else, get the expected digest independently.

```sh
./give pack Lesson.Steps "$d/Steps.gv" > "$d/steps.json"
pin=ad78290d971bb893b28cb2daf6d0c2147b4955560d5715469fc7ed641c65937a
./give check --module "$d/steps.json" "$pin" "$d/Show.gv"
./give test --module "$d/steps.json" "$pin" "$d/Report.gv"
./give test --module "$d/steps.json" "$pin" "$d/Ask.gv"
printf '5\n8\n' | ./give run --module "$d/steps.json" "$pin" "$d/Ask.gv" -
```

[Ask.gv](Ask.gv) computes `Seed = Advance(-5)` at build time. Its four tests include failure at either prompt. With the piped input above you see these two lines.

```text
First: Result: 15
Second: Total: 23
```

For a live conversation, run the last command without the `printf` and pipe. Keep the final `-` so the program reads stdin. Enter 5 and 8 on separate lines. When several commands share a pipe, [use LF between lines](../../../Experiments/ConsoleChecks/README.md).

[Report.gv](Report.gv) takes one argument. Its seven cases include `2147483638`, which prints the original value before failing with `Overflow`. For `2147483647` it prints `Skipped` and exits with status 7. That branch never calls `Advance`.

## See where the 5 came from

Before editing the example, ask the compiler to explain the private constant `Seed`. The command below needs no input. You can also replace `--source "$d/Steps.gv"` with `--module "$d/steps.json" "$pin"`.

```sh
./give build-trace --source "$d/Steps.gv" "$d/Ask.gv" | python3 -m json.tool
```

Find the two `Freeze` events. The library first calculates `Twice(5)` and saves 10 as `Increment`. The caller then asks for `Advance(-5)`. Adding 10 gives 5, the value saved for `Seed`. These calculations finish before the program asks for a number. With the development extension you can [follow both files in VS Code](../../../Experiments/Editor/DEBUGGING.md#inspect-a-constant-from-an-imported-library).

## See which version ran

In the copy of `Steps.gv` under `$d`, change only `Twice(5)` to `Twice(6)` and save. You can make that edit with this command.

```sh
python3 - "$d/Steps.gv" <<'PY'
from pathlib import Path
import sys
p = Path(sys.argv[1])
text = p.read_text()
assert text.count("Twice(5)") == 1
p.write_text(text.replace("Twice(5)", "Twice(6)"))
PY
./give run --source "$d/Steps.gv" "$d/Show.gv"
./give run --module "$d/steps.json" "$pin" "$d/Show.gv"
./give pack Lesson.Steps "$d/Steps.gv" > "$d/revised.json"
```

The source prints 17 and the original module still prints 15. Try two deliberate failures, one command at a time.

```sh
./give test --source "$d/Steps.gv" "$d/Show.gv"
./give run --module "$d/revised.json" "$pin" "$d/Show.gv"
```

The first command catches the old expectation of 15. Change only the final 15 to 17 in the copied `Show.gv.tests.json` and repeat that test. The second command refuses the revised module before the program prints anything. Keep the original pair together. Select the revised module with its own verified digest when you want the new behavior.

## Run in VS Code

Use the matching extension in a trusted local copy of this checkout. For an unedited session, open the original files in this lesson.

1. Open [Ask.gv](Ask.gv) and [Steps.gv](Steps.gv) in separate saved tabs. Choose **Give: Bind Library Consumer** → **Use sources only**. Leave record entries blank. Select just those two files.
2. Focus `Ask.gv` and choose **Give: Run Give**. Answer both prompts in the Give terminal. A run uses the plan checked at launch. Editing the library between answers affects a later run.
3. Choose **Give: Detach Open Package**. Bind again with **Add pinned modules**. Select the original `steps.json`, enter the pin above and select only `Ask.gv` as source. Run again. Rebind if you change a module.

Select one Console caller per binding. Libraries must be pure, including unused declarations. Supply each dependency with its own `--source` or `--module` option. A pinned library needs its pinned dependencies too. Only the caller imports `Give.Console`. This workflow needs no table or read approval.

## Find which addition failed

This exercise uses the **development extension** and its matching checkout. Installed 0.14.40 can run this example. Its **Replay Last Run** command works on [standalone programs](../../../Experiments/Editor/DEBUGGING.md#replay-a-give-application-with-console-input) only.

1. Bind the original `Ask.gv` and `Steps.gv` as above. Run `Ask.gv`, enter `5`, then `8`. Expect `Result: 15` and `Total: 23`.
2. In `Ask.gv` choose **Give: Replay Last Run**. Step through the byte counts and then the recorded operations. At `x + Increment` on line 12 of [Steps.gv](Steps.gv), the Call Stack shows which invocation of `Advance` led here. In [Ask.gv](Ask.gv), the first call is on line 11 and the second on line 14. **Step Back** moves through the same recording. No second terminal opens.
3. Start a new **Run Give** for each row below. Choose **Replay Last Run** after each failure and use **Continue** with breakpoints cleared to see the first fault. Check **Phase** in Variables. A later `propagated` operation received an earlier failure.

| First input | Second input | First fault |
| ---: | ---: | --- |
| 2147483638 | Leave unanswered | `Advance` at `Steps.gv` line 12, called from `Ask.gv` line 11 |
| 5 | 2147483633 | `Advance` returns 2147483643. Adding `Seed` at `Ask.gv` line 14 overflows. |
| 5 | 2147483638 | The second `Advance` overflows at `Steps.gv` line 12, called from `Ask.gv` line 14. |

The last two runs print the same prompts and no total. The recording keeps operation status, call sites, byte counts and exit status. Your answers and printed text stay out of replay. To see how `Increment` and `Seed` were computed, use [compiler evaluation](#see-where-the-5-came-from) separately.

Try the same steps with the original pin. Use the read-only module view for the library. Editing, replacing or rebinding a file expires the history. [Recording limits](../../../Experiments/Editor/DEBUGGING.md#replay-a-bound-console-run) also apply.

For pure programs, try [two callers of a packing library](../TileShop/README.md).
