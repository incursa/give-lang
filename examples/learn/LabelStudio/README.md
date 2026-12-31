# Count sheets or quote a print job

A sheet holds 12 labels and costs 80 cents. [Sheets.gv](Sheets.gv) computes the price per sheet once, when the library builds. Its public `Quote` function returns an `Estimate` with two fields, `sheets` and `cents`.

Start with 13 labels. You need two sheets, so the job costs 160 cents. Now consider 322,122,541 labels. The sheet count fits in an `int`. Multiplying it by 80 gives 2,147,483,680 cents, which exceeds the largest `int` by 33.

| Labels | [Price in cents](PrintCost.gv) | [Sheet count](SheetCount.gv) | [Serial sheet count](Serial/SheetCount.gv) |
| ---: | ---: | ---: | ---: |
| −1 | Contract | Contract | Contract |
| 0 | 0 | 0 | 0 |
| 13 | 160 | 2 | 2 |
| 322,122,540 | 2,147,483,600 | 26,843,545 | 26,843,545 |
| 322,122,541 | Overflow | 26,843,546 | Overflow |

## Run the VS Code task

The shortest route uses this checkout's [VS Code task](../../../.vscode/tasks.json). You can leave extension 0.14.40 installed. Use a trusted local checkout on macOS with the .NET 10 SDK, Python 3.10 or later and a POSIX shell. The [two-terminal version](#try-it-in-vs-code) works independently.

1. Open [Give 101](../Give%20101.code-workspace) in VS Code. Open [PrintCost.gv](PrintCost.gv) and choose **File → Save All**. Keep `PrintCost.gv` active. This task reads files on disk.
2. Press **⌘⇧P**, choose **Tasks: Run Task**, then **Give: Run Local HTTP**. Check the caller path in the terminal. Press **Enter** to accept `Sheets.gv`, which is beside the caller.
3. Wait for **Listening on** and the input prompt. Enter `13`. You should see `HTTP 200 {"success":true,"result":160}`. Enter `-1` for a `422 Contract` failure or `322122541` for `422 Overflow`. Try `13` again. Both failures leave the service running.
4. Press **Ctrl+C** in that terminal to stop. You can also choose **Tasks: Terminate Task**. Stop the task before closing the window.

Each valid line sends one HTTP request. The task also prints a `curl` command using its assigned port. Copy that command to another terminal to try an independent client. Use local test data. Other programs on your Mac can reach the listener.

If you see **Typed requests are off** after a pause, the server still accepts requests at the printed address. Use the `curl` command or press **Ctrl+C** and run the task again to type more numbers.

**Change the price in a copy.** From the checkout root, make a disposable folder with the commands below. Open the printed caller path in VS Code. On a Mac press **⌘O**, then **⇧⌘G** to paste a path.

```sh
mkdir -p tmp
studio=$(mktemp -d "$PWD/tmp/LabelStudio.XXXXXX")
cp examples/learn/LabelStudio/*.gv* "$studio/"
printf '%s\n' "$studio/PrintCost.gv" "$studio/Sheets.gv"
```

Run the task on the copied `PrintCost.gv`. Open the copied `Sheets.gv`, change `AddInk(60)` to `AddInk(70)` and save. Watch for **Still serving the previous build**. Input `13` still gives `160`. Stop the task, select the copied `PrintCost.gv` again and start the task again. Input `13` now gives `180`. Use the new address if you have another client. Changing the file never restarts the process.

**Try a different calculation.** Stop the task. Open [Reading.gv](../Temperature/Reading.gv), run the same task and type `ThermalUnits.gv` at the library prompt. Enter `0` to get `320`, or 32.0 °F. The prompt takes a file path relative to the caller. You can enter spaces without quotes.

## Try it in VS Code

Open the checkout in VS Code. The [Give 101 workspace](../Give%20101.code-workspace) opens the right folder. Use **Terminal → New Terminal**. You need the .NET 10 SDK, Python 3.10 or later, `curl` and a POSIX shell. This works with the current checkout and needs no extension update.

**Terminal 1** — start in the folder that contains `give`. These commands make a private copy of the lesson and print the file you can edit.

```sh
mkdir -p tmp
studio=$(mktemp -d "$PWD/tmp/LabelStudio.XXXXXX")
cp examples/learn/LabelStudio/*.gv* "$studio/"
printf '%s\n' "$studio/Sheets.gv"
./give publish-http --source "$studio/Sheets.gv" "$studio/PrintCost.gv" "$studio/first" &&
  dotnet "$studio/first/GiveHttp.dll" --port 5088
```

Wait for `Listening on http://127.0.0.1:5088`. Leave this terminal running. If the port is busy, use `--port 0` and copy the printed address into the next block.

**Terminal 2** — click **+** in the terminal panel and send a price request.

```sh
url=http://127.0.0.1:5088
curl -sS -w '\n' "$url/health"
curl -sS -w '\n' -H 'Content-Type: application/json' -d '{"input":13}' "$url/run"
```

Look for `{"status":"ok"}` and `{"success":true,"result":160}`. The answer is in cents. Try `{"input":-1}` to see a `Contract` failure, then send 13 again. The server keeps running.

**Change the price.** In VS Code open the path printed by terminal 1. On a Mac use **⌘O**, then **⇧⌘G** to paste the full path. In that copy of `Sheets.gv`, change `AddInk(60)` to `AddInk(70)` and save. The same request still returns 160 because the running process uses compiled code.

In **terminal 1**, press **Ctrl+C**, then build into a fresh directory and restart.

```sh
./give publish-http --source "$studio/Sheets.gv" "$studio/PrintCost.gv" "$studio/second" &&
  dotnet "$studio/second/GiveHttp.dll" --port 5088
```

When the server is listening, repeat the price request in terminal 2. Expect `{"success":true,"result":180}` for two sheets at 90 cents. Press **Ctrl+C** in terminal 1 to stop. Only the copy under `tmp` changed. The server listens on this computer only.

## Replay the price calculation

After stopping the server, use the same files in terminal 1. This records one local calculation from the saved sources. You can do it with the server stopped or while it is running. The recording never connects to the server.

```sh
printf '13\n' | ./give trace --source "$studio/Sheets.gv" "$studio/PrintCost.gv" - |
  python3 -c 'import json,sys; t=json.load(sys.stdin); print(t["entry"], t["input"], t["failure"] or t["output"], t["planSha256"])'
```

Expect `PrintCost.main 13 180` and a plan digest after the edit. The unedited files give `160`. While testing a change, compare the saved-source answer with the HTTP reply. They can differ until you restart with a new build.

To step through the calculation, use the [development extension](../../../Experiments/Editor/DEBUGGING.md#replay-a-price-from-two-editable-files). The installed 0.14.40 extension supports pinned scalar replay. For editable files on that installation, use the terminal command above.

## Try the three callers

Start in the checkout root with the .NET 10 SDK, Python 3.10 or later and a POSIX shell. Keep the same shell for these commands.

```sh
studio=examples/learn/LabelStudio
out=$(mktemp -d)
./give pack Studio.Sheets "$studio/Sheets.gv" > "$out/sheets.json"
pin=$(shasum -a 256 "$out/sheets.json" | cut -d ' ' -f 1)
for caller in PrintCost SheetCount Serial/SheetCount
do
    entry="${caller##*/}.main"
    ./give test --package --entry "$entry" --module "$out/sheets.json" "$pin" "$studio/$caller.gv"
done
```

Each caller has 17 saved cases, including the failures in the table. The two `SheetCount.main` callers live in different directories. Keep the selected file with the command you ran. An entry name alone cannot distinguish them.

```sh
printf '322122541\n' | ./give run --package --entry SheetCount.main --module "$out/sheets.json" "$pin" "$studio/SheetCount.gv" -
printf '322122541\n' | ./give run --package --entry SheetCount.main --module "$out/sheets.json" "$pin" "$studio/Serial/SheetCount.gv" -
```

The first command returns `26843546`. The second is an intentional failure. Try `13` in both commands and both return `2`.

## Why does one word change the answer?

The two callers have the same return expression.

```give
return Quote(labels).sheets;
```

The ordinary caller demands the `sheets` field and checks the nonnegative input contract. The multiplication for `cents` can stay unused. In the `serial` caller this statement also requires the whole result of `Quote` to finish. A failure computing `cents` therefore prevents the sheet count from being returned.

That rule depends on where the call appears. If an ordinary helper receives only the input count and returns `Quote(labels).sheets`, the helper can skip the price. Moving the call across that boundary can change which failures the program reports.

## Make it a local service

Start with the editable library. With `--source` the helper's adjacent project is optional. The caller always needs its project. These commands use a new directory for each deployment.

```sh
./give publish-http --source "$studio/Sheets.gv" "$studio/SheetCount.gv" "$out/count"
mkdir "$out/source"
cp "$studio/Sheets.gv" "$out/source/Sheets.gv"
./give publish-http --source "$out/source/Sheets.gv" "$studio/SheetCount.gv" "$out/count-alone"
cmp "$out/count/GiveNumeric.dll" "$out/count-alone/GiveNumeric.dll"
cmp "$out/count/api.json" "$out/count-alone/api.json"
```

Both comparisons are silent on success. A helper project that names a different source must fail before publication. The same holds for a module supplied with an outdated digest.

[Publish the callers over HTTP](../../../Experiments/Web/README.md#compare-the-three-label-programs) to make the same comparison through independent requests. Use the same pin for all three. For more on splitting a library from its callers, try [TileShop](../TileShop/README.md).
