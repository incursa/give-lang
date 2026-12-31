# Run a Give program over local HTTP

Use a checkout with `./give publish-http`, the .NET 10 SDK, Python 3.10 or later and a POSIX shell. Start in the checkout root. These commands build files on this computer. They do not deploy to a remote service or change the installed VS Code extension.

To pause an incoming POST on macOS, follow [Debug your first Give HTTP request](../../examples/learn/Units.md). The private editor runs the checked evaluator and holds the original request as you step. The task below starts an independent compiled service. The same lesson includes the [checkout commands and saved cases](../../examples/learn/Units.md#use-the-checkout-task).

## Run a saved pair in VS Code

Follow [Label Studio](../../examples/learn/LabelStudio/README.md#run-the-vs-code-task) to use the checkout task **Give: Run Local HTTP**. The task launches only when selected in a trusted workspace. Save all files first. The active `.gv` file is the caller. Enter its library path at the prompt. The prompt starts with `Sheets.gv` every time.

The task copies the two sources and their adjacent projects to a private folder, then runs `./give publish-http --source`. The caller needs a v3 project. The library's project is optional and checked if present. A changed selection on disk during publication cancels startup. The task rechecks file identity and bytes before releasing the private host to listen on an assigned loopback port. After launch, an observed saved change prints a warning. The active build keeps serving until stopped. The printed plan digest can be compared with a [separate saved-source recording](../LanguageChecks/Modules.md#record-a-linked-scalar).

Enter one signed 32-bit integer per line. The terminal client sends a single `POST /run` for each accepted number. It skips blank or invalid lines, follows no redirects and never retries or reconnects by port. A clean idle close turns off typed input and leaves the service available for independent clients. Stop and restart to get a fresh terminal connection. A failed request or lost host ends the task. Ctrl+C and **Tasks: Terminate Task** close the private lifetime pipe. Losing the task owner also ends the host. Use the commands below for a fixed port or a deployment you want to keep.

## Publish from a source library

[Reading.gv](../../examples/learn/Temperature/Reading.gv) imports [ThermalUnits.gv](../../examples/learn/Temperature/ThermalUnits.gv) and takes a temperature in tenths of a degree Celsius. To convert −0.1 °C to Fahrenheit, send `-1`. The result is `318`, or 31.8 °F, because the conversion truncates toward zero.

```sh
degrees=examples/learn/Temperature
out=$(mktemp -d)
./give publish-http --source "$degrees/ThermalUnits.gv" "$degrees/Reading.gv" "$out/reading"
dotnet "$out/reading/GiveHttp.dll" --port 5088
```

When the host prints `Listening on http://127.0.0.1:5088`, use another terminal to run the following commands. Keep the server running between requests.

```sh
curl -sS http://127.0.0.1:5088/health
curl -sS -H 'Content-Type: application/json' -d '{"input":-1}' http://127.0.0.1:5088/run
curl -si -H 'Content-Type: application/json' -d '{"input":1193046294}' http://127.0.0.1:5088/run
curl -sS -H 'Content-Type: application/json' -d '{"input":0}' http://127.0.0.1:5088/run
```

Health returns `{"status":"ok"}`. The first conversion returns `{"success":true,"result":318}`. The next returns HTTP 422 with `{"success":false,"failure":"Overflow"}`. The final request still succeeds with `320`. Press Ctrl+C in the first terminal to stop.

## Use a pinned library

Continue in the first terminal. The pack command takes the declared namespace. The publisher takes the resulting file and the SHA-256 of its exact bytes, including the final newline.

```sh
./give pack ThermalUnits "$degrees/ThermalUnits.gv" > "$out/units.json"
pin=$(shasum -a 256 "$out/units.json" | cut -d ' ' -f 1)
./give publish-http --module "$out/units.json" "$pin" "$degrees/Difference.gv" "$out/difference"
dotnet "$out/difference/GiveHttp.dll" --port 5088
```

Repeat the request with `-1`. This time the answer is `-1`. [Difference.gv](../../examples/learn/Temperature/Difference.gv) converts a change in temperature, so it omits the offset. Stop the process before reusing its port.

The caller needs its adjacent `.gv.json` v3 project. With `--source` the compiler reads the namespace from the library file and checks its adjacent project if present. With `--module` the publisher verifies the pin before producing any output. Use one pure, self-contained library and a public `int main(int)` or `serial int main(int)` caller supported by [numeric CIL](../NumericHost/README.md). A record with one integer field at the entry boundary still has a different type. Inside the program, the temperature libraries use records to keep the units distinct.

Choose a new destination for each build. The output contains `GiveHttp.dll`, its `.deps.json` and `.runtimeconfig.json`, `GiveNumeric.dll` and `api.json`. The last file records the numeric interface and hashes for the linked plan and generated code. Move the whole directory to a machine with the ASP.NET Core 10 runtime. The host needs neither the checkout nor the SDK. Changing the library after publishing leaves an existing deployment unchanged.

## Compare the three label programs

[Label Studio](../../examples/learn/LabelStudio/README.md) uses one library for three different callers. Use the same pin and a separate directory for each. Two callers have the same entry name, `SheetCount.main`.

```sh
studio=examples/learn/LabelStudio
out=$(mktemp -d)
./give pack Studio.Sheets "$studio/Sheets.gv" > "$out/sheets.json"
pin=$(shasum -a 256 "$out/sheets.json" | cut -d ' ' -f 1)
for caller in PrintCost SheetCount Serial/SheetCount
do
    ./give publish-http --module "$out/sheets.json" "$pin" "$studio/$caller.gv" "$out/$caller"
done
dotnet "$out/SheetCount/GiveHttp.dll" --port 5088
```

In the second terminal, send a contract failure, a very large order and a small order.

```sh
for n in -1 322122541 13
do
    curl -sS -H 'Content-Type: application/json' -d "{\"input\":$n}" http://127.0.0.1:5088/run
    printf '\n'
done
```

Stop the first server, then repeat with `"$out/PrintCost/GiveHttp.dll"` and `"$out/Serial/SheetCount/GiveHttp.dll"`, one server at a time.

| Deployment | −1 | 322,122,541 | 13 |
| --- | --- | --- | --- |
| `SheetCount` | Contract | 26,843,546 | 2 |
| `PrintCost` | Contract | Overflow | 160 |
| `Serial/SheetCount` | Contract | Overflow | 2 |

## Request and process limits

- The host binds IPv4 loopback only. Omit `--port` or use `--port 0` for an assigned port and read the address it prints. Fixed ports run from 1 to 65535.
- The service accepts only a JSON object with one property named `input` and a signed 32-bit integer token. A quoted number, decimal, duplicate name, extra property, query string or malformed body gives HTTP 400. Bodies over 65,536 bytes give 413. Use uncompressed UTF-8 `application/json` or expect 415.
- Successful operations return HTTP 200 with a JSON integer. Give failures return 422 with `success` set to `false` and a `failure` name. No result is supplied on failure. Each request invokes the selected kernel with fresh input. A client disconnect cannot interrupt synchronous arithmetic already in progress.
- The server accepts no source paths, bindings or programs in a request. Use it locally with test data. It has no authentication or TLS. Other processes with access to the loopback interface can invoke it.
- `give serve` retains its existing standard-input protocol. The [outbound HTTP library](../TypesBcl/Http/README.md) is a separate use of HTTP.

## Check the implementation

```sh
dotnet build Experiments/Library -c Release
dotnet build Experiments/NumericHost -c Release
dotnet run -c Release --project Experiments/Web -- test
python3 -IB Experiments/Web/check.py
```

The deployment suite also exercises task cancellation, losing the owner, a busy port and an independent local peer that counts requests. For the actual desktop workflow on macOS, run each of these commands from the checkout root. The checks use a temporary profile and a test-only development extension that observes that window's terminal output. The Give extension and the ordinary process task have no dependency on the test API.

```sh
python3 -IB Experiments/Editor/tests/http_task.py
python3 -IB Experiments/Editor/tests/http_task.py --close --idle
```

The first desktop check opens Give 101. The second leaves a real HTTP connection idle until the server closes it, checks an independent client, then closes the private window and verifies process and listener shutdown. Omit `--idle` to test window close alone.

The in-process suite holds one callback during a second request and a graceful stop. It also counts callback entries on malformed requests. The deployment suite compares the saved cases and additional requests with independent arithmetic and the checked runner. It verifies relocation, exact program selection, refusal of stale pins and recovery after failure.

## Earlier .msf examples

```sh
dotnet run -c Release --project Experiments/Web -- serve examples/apps/calculator.msf --port 5088
```

In another shell, send two requests.

```sh
curl -sS http://127.0.0.1:5088/health
curl -sS -H 'Content-Type: application/json' \
  -d '{"left":6,"op":3,"right":7}' http://127.0.0.1:5088/run
```

The calculator returns `result` 42 and `success` true. Its operation numbers are 1 for addition, 2 for subtraction, 3 for multiplication, 4 for division and 5 for remainder. Try 4 with a right operand of zero to inspect a failed run.

### Hosting

- The process compiles one trusted local `.msf` file and its adjacent `.app.json` manifest before listening. It loads the emitted CIL once. Restart to pick up edits. No HTTP operation loads files, accepts source or changes runtime settings.
- Omit `--port` or use `--port 0` for an OS-assigned port. The first line prints `Listening on http://127.0.0.1:<port>`. A fixed port must be in 1 through 65535. Only the IPv4 loopback interface is used. Press Ctrl+C for graceful shutdown. For process automation, signal `dotnet Experiments/Web/bin/Release/net10.0/Monad.Web.dll serve ...` directly.
- `--max-reads 1` through `--max-reads 256` controls concurrent delayed reads **per request**. The default is 256. Serial success dependencies still apply. There is no aggregate concurrency limit across requests.
- This local experiment has no authentication, TLS, remote providers or persistent writes. Any process with local access can request a run. Inputs, write values and execution events appear in the response. Use simulated data and keep the listener local.

### HTTP contract

`GET /health` returns HTTP 200 with `{"status":"ok"}`. Send `POST /run` with uncompressed UTF-8 `application/json` and no query string. The body must be one flat object with each manifest input exactly once, using case-sensitive names. Every value must be a signed 32-bit JSON integer. Strings, fractions, exponents, duplicates, omitted fields and unknown fields are rejected. Choice inputs use one-based indexes. A program with no inputs takes `{}`.

| Status | Meaning |
| --- | --- |
| 200 | The scope drained successfully. |
| 422 | The graph ran and drained with a failure. |
| 400 | Invalid JSON, input names, integers or choice indexes. |
| 413 | Request body exceeds 65,536 bytes. |
| 415 | Unsupported media type, character set or content encoding. |

Both execution statuses carry the Apps report with `result`, `success` and `events`. A published value can survive a later failure. Inspect `success` for the whole scope. The response is sent after drain. Event times are observations and independent operations can overlap.

Each request has a fresh invocation. For `examples/apps/quote.msf`, send `{"number":4,"remote":8}` to see the unused lookup canceled. At 10 units the lookup remains necessary. A disconnected client interrupts that request's simulated delays, including mandatory reads. The host discards the response. It only acknowledges last-consumer cancellation to the graph when the graph itself requested it. Neither kind of cancellation affects another request.

The `test` command runs real Kestrel and HTTP clients. It checks strict validation, body boundaries, concurrent calculator calls, and three overlapping quote requests controlled by gates. The calculator and quote fixtures are copied into the local `samples` folder next to the executable for this command. The server exposes no static files.
