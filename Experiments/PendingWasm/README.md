# Print the price while the console waits

[Helper.gv](Helper.gv) imports Give.Console and Give.Http. Its private
`Ask` function uses a scoped `serial prompt` region to finish writing the
prompt before reading a line. The GET can start alongside the prompt.
The [inline version](Prompt.gv) expresses the same ordering in main.
Leave the input blank to see the discounted price. Enter a quantity to
print and return the total.
The Give source has no host declarations, tasks or cancellation parameters.
The [single-write control](Calculator.gv) omits the prompt and returns the
total without writing it.

This experiment tests the [portable BCL proposal](../../docs/design/011-portable-bcl.md#can-give-own-the-wait).
The checkout compiler offers independent input and output under the
experimental `--duplex` option. The [standard Console profile](../ConsoleChecks/README.md)
orders both on the same receiver. Under that ordering, printing after an
unfinished line read must wait. A program that relies on flushing a prompt
before starting a read needs that ordering or an explicit prerequisite.

## Run one model on three targets

Build [Helper.gv](Helper.gv) once into a verified model. Each target
reopens that file and checks the same operations, grants and dependencies.
Use a .NET SDK targeting .NET 10, the Native AOT prerequisites for the
build machine and Node 26. Run from the repository root with a fresh
`demo` directory.

```sh
mkdir demo
./give plan --duplex Experiments/PendingWasm/Helper.gv > demo/calculator.json
./give compile-plan --target cil --duplex --allow-get price demo/calculator.json demo/cil
./give compile-plan --target aot --duplex --allow-get price demo/calculator.json demo/aot
./give compile-plan --target wasm --duplex --allow-get price demo/calculator.json demo/wasm
node --single-threaded Experiments/PendingWasm/parity.mjs demo
```

To compile directly from the same source, use a new destination.

```sh
./give compile --target wasm --duplex --allow-get price Experiments/PendingWasm/Helper.gv demo/direct
```

On Windows, use Git Bash for these commands or build
`dotnet build Experiments/OfflineKit/Tool -c Release` and replace `./give`
with `dotnet Experiments/OfflineKit/Tool/bin/Release/net10.0/give.dll`.
Use a byte-preserving redirect for the saved model.

The build checks the GET name against the request in the model. The
running host separately supplies the destination. A write-only program
such as [Notice.gv](Notice.gv) needs no `--allow-get`. The duplex option
accepts one application source with the bundled libraries or a saved
entry package. It cannot be combined with `--wasi` or the numeric pair.
The self-contained offline kit keeps its existing compiler options.

Try each target separately. Leave the quantity unanswered until the
prompt and 300 appear. Type 4 and expect 1200. The [launcher](demo.mjs)
supplies a local HTTP service that returns 325 and serves the same Wasm
file to a browser. Finish the browser session first. Closing the terminal
session stops the service.

```sh
node --single-threaded Experiments/PendingWasm/demo.mjs cil demo
node --single-threaded Experiments/PendingWasm/demo.mjs aot demo
node --single-threaded Experiments/PendingWasm/demo.mjs wasm demo
```

| Target | What runs | How input can wait |
| --- | --- | --- |
| CIL | `dotnet demo/cil/GiveProgram.dll` with its runtime files and .NET 10 | A worker reads the line while an asynchronous HTTP request can complete. |
| Native AOT | `demo/aot/GiveApp` (`.exe` on Windows), built for the local runtime identifier | The same managed program is linked into the executable with its runtime. |
| Wasm | `demo/wasm/GiveProgram.wasm` with the emitted `host.mjs` and `session.mjs` | The module returns pending work to the event loop. Each reply releases its dependents without JSPI. |

To run CIL or AOT directly, append `--get price http://127.0.0.1:PORT/price`
with a listening loopback service. Only the demo launcher and test harness
need Node for these two targets. The [managed host](../Runtime/Duplex/ManagedHost.cs.txt)
writes Give output to stdout and reports the final value or error on stderr.
Use `--max-writes N` to refuse writes after N successes and `--trace` last
to log starts and completions.

The [comparison](parity.mjs) checks all three images, model hashes and
operation manifests and compares the CIL input to the native build with
the managed DLL. It starts each artifact with a real HTTP server. One case
withholds input until the price write completes. Another holds the HTTP
reply until the read completes. It checks exact output, results, failed
writes, bad input, arithmetic overflow, failed HTTP responses, redirects,
malformed bytes, excessive length and a missing grant. A failed prompt
must leave input untouched. Use the [browser check](#verify-the-wait)
to compare the actual bytes loaded in Chromium and Node.

The [compiler checks](compiler_checks.py) exercise the Release CLI directly.
They compile a copy of the caller, remove it, then compile its saved model
and check the resulting artifacts. Omit `--aot` to run the CIL, Wasm and
refusal checks without a native toolchain.

```sh
dotnet build Experiments/OfflineKit/Tool -c Release
python3 -IB Experiments/PendingWasm/compiler_checks.py --aot
```

## Try the single-image harness

From the repository root with an SDK targeting .NET 10 and Node 26, choose
a fresh output file. The optional reference check compares the two orderings
in the [async runner](../MapExecution/AsyncEntryRunner.cs), checks refusals
and runs the [prompt cases](#order-a-prompt-without-stalling-the-price).
Only the supplied source is emitted to Wasm.

```sh
dotnet run --project Experiments/PendingWasm -c Release -- --target wasm --duplex Experiments/PendingWasm/Helper.gv Calculator.wasm --check-reference
node --single-threaded Experiments/PendingWasm/desktop.mjs Calculator.wasm
```

Open the printed loopback URL while the desktop waits. Both sessions should
print 300 before either has a quantity. Enter 4 in the browser for 1200
cents. Enter 2 in the terminal for 600 cents. The desktop invocation also
serves the page and the HTTP price endpoint. It closes the server on exit.

To run from a separate directory, copy the published `demo/wasm` directory
and place [desktop.mjs](desktop.mjs), [runtime.mjs](runtime.mjs), [serve.mjs](serve.mjs),
[index.html](index.html), [wire-test.mjs](wire-test.mjs),
[requests.mjs](requests.mjs) and [check.mjs](check.mjs) beside that directory.
Run `node --single-threaded desktop.mjs wasm/GiveProgram.wasm` there.
Use only trusted images and adapters. No compiler or saved model is needed at runtime.

## Reuse the host

Build two more programs next to the calculator. Use fresh output paths.

```sh
dotnet run --project Experiments/PendingWasm -c Release --no-build -- --target wasm --duplex Experiments/PendingWasm/Stock.gv Stock.wasm --allow-get stock
dotnet run --project Experiments/PendingWasm -c Release --no-build -- --target wasm --duplex Experiments/PendingWasm/Notice.gv Notice.wasm
node --single-threaded Experiments/PendingWasm/interop.mjs .
```

The [interoperability check](interop.mjs) uses one driver with three
different sets of supplied resources. [Notice](Notice.gv) needs only a
write callback. [Warehouse](Stock.gv) needs output and a GET named
`stock`. Supplying only `price` must fail before the first write. The
calculator also needs input. Reuse a compiled module across sessions
with different providers and overlapping occurrence IDs.

An embedding can inspect requirements before deciding what to supply.

```js
import {load, get} from "./host.mjs";

const program = load(bytes);
console.log(program.manifest);
const result = await program.run({
    writeLine: line => output.append(line),
    http: new Map([["stock", get("/warehouse/available")]])
});
```

The URL belongs to this browser embedding. The Give program asks for a
logical resource. The deployment must map each allowed name explicitly.
The test supplies in-memory responses for stock and uses real loopback
HTTP for the browser and desktop calculator comparison.

## Verify the wait

Pass the path to a Chromium headless shell as the last argument.

```sh
node --single-threaded Experiments/PendingWasm/check.mjs Calculator.wasm /path/to/chrome-headless-shell
```

The check requests V8 single-threaded mode on both hosts, hides both JSPI
entry points and disables browser worker constructors. It checks for zero
module imports and unshared memory. The module runs on one event loop per
session. The OS and the surrounding browser or Node process can still use
other threads for I/O and internal services.

The test compares the digest of the bytes each host actually loads with the
input file. The desktop test holds the stdin pipe open. The browser checks
that the draft and text selection survive the price update and submits
the form on a later turn. Neither sends a quantity until the price is
printed. Check the transcript, rendered price and total, and
one actual loopback HTTP GET per invocation. A timeout only catches a stall.

| HTTP body | Printed before input | Quantity | Final total |
| --- | --- | --- | --- |
| 325 | 300 | 4 | 1200 |
| 176 | 151 | 4 | 604 |

Direct export checks supply replies in both orders and interleave instances.
They also cover failed writes, a delayed write acknowledgment, overflow,
provider failure, invalid request IDs, duplicate replies, a truncated packet,
a 404, invalid UTF-8, nonnumeric input from HTTP and an oversized body.

## Order a prompt without stalling the price

`--check-reference` binds both [Prompt.gv](Prompt.gv) and [Helper.gv](Helper.gv) against Give.Console
and Give.Http, saves and reopens each model and runs the [same cases](PromptChecks.cs)
through checked and prepared execution. Controlled providers hold each reply.
No network or terminal is needed for these cases. Only this internal
duplex experiment permits private Console helpers in the caller. Public
helpers, application host declarations and the standard profile's
restriction to main remain separate checks.

| Duplex source | Operations allowed to start while the prompt write is pending |
| --- | --- |
| `serial prompt` around the write and read | Prompt and GET. A successful write releases the read. |
| Replace that region with `par prompt` | Prompt, GET and read. Buffered input can be consumed too early. |
| Keep the region and make `main` serial | Prompt alone. The GET has to wait for the answer. |

For the scoped case, let the GET return 325. Hold the quantity until the
host has acknowledged the price of 300. Reverse the order with a buffered
quantity of 4. Both must write 1200 after 300 and withhold the return
value until the last write completes. Fail the prompt with input available
and expect no read or later write. Fail the price write and expect no
total. Each failure must reach the caller.

The [Wasm checks](check.mjs) also replay the prompt receipt while the price
write is pending, then replay the price receipt against the total. A stale
reply must leave the current operation untouched. Test each ordering
independently of the JavaScript driver.

Run the [source variants](variants.mjs) against the built experimental
compiler. Adjust the assembly path for a custom artifacts directory.

```sh
node --single-threaded Experiments/PendingWasm/variants.mjs Experiments/PendingWasm/bin/Release/net10.0/PendingWasm.dll
```

These checks recompile the `par` and serial entry controls. Another caller
reads two lines, performs two GETs and prints Unicode and empty lines.
The tests distinguish a completed GET with invalid content from a failed
transport and reject unsupported expressions and ungranted endpoints.

## Start another request during a wait

Run the [loopback test](requests.mjs) with the same file and no browser.

```sh
node --single-threaded Experiments/PendingWasm/requests.mjs Calculator.wasm
```

The host starts one instance per POST. It supplies the one-byte request
body as that invocation's input line and records its output separately.
Both instances fetch the price from the same server with JSPI disabled.

1. Send A's headers and withhold its body. Wait for the receipt for 300.
2. Submit B with quantity 4. Read its entire response of 1200.
3. Only then send A's quantity of 2 and expect 600.

The client controls the order without sleeps. This checks admission and
resumption on one event loop. The adapter owns HTTP ingress. The calculator
has no listener and the test doesn't share a terminal between requests.

## What runs where

1. [Binding](../Library/Duplex/DuplexProfile.cs) uses the built-in Console operations and the
   [Give.Http](../TypesBcl/Http/README.md) sources. The compiler's internal
   experiment admits one selected provider namespace. The caller may not
   declare host operations. The loader reopens the model and links the exact
   signatures and resources for ReadLine, WriteLine and SendV3.
2. [Lowering](../Library/Duplex/Lowering.cs) checks the closed HTTP request arguments using
   the checked runner, without contacting a server. The checkout compiler allows one
   GET name with `--allow-get NAME`, no entity
   or request headers, and a 16-byte response limit. The embedding must
   independently supply that exact name. Only the single-image harness
   defaults to `price`.
   The [response computation](../Library/Duplex/Slices.cs) becomes a pure bytes-to-int entry
   using the original Give definitions. The [standalone Wasm emitter](../Library/BrowserWasm.Standalone.cs)
   compiles it, including status and length validation, UTF-8 decoding,
   the success requirement and decimal parsing.
3. For Wasm the [linker](../Library/Duplex/Linker.cs) adds the [scheduler](../Library/Duplex/Emitter.cs) and UTF-8
   literals to that closed module. Each turn visits the live graph in
   dependency order, preserving the previous operation on each receiver,
   successful statement prerequisites and value inputs. The first failed
   prerequisite suppresses the consumer. Wait for all completion roots
   before publishing the value or selecting a fault in root order.
4. The [session driver](../Runtime/Duplex/session.mjs) validates a complete batch and routes
   its replies to the issuing instance. The [BCL adapters](../Runtime/Duplex/host.mjs) bind
   the supplied operations, check canonical decimal input and render
   integer output or a UTF-8 literal. The terminal acknowledges the stdout
   callback. The browser appends text without replacing the input field.
5. For CIL and AOT the [managed emitter](../Library/Duplex/ManagedEmitter.cs) generates
   typed C# methods from the same live slots. Await the prerequisites of
   each operation inside its method. Start the other methods without
   waiting for that one to return a value. Drain all started work and
   select failures in model root order. The [HTTP decoder](../Library/Duplex/ManagedDecoder.cs)
   compiles the pure response subprogram, including reachable Give helpers.
   The [SDK build](../Library/Duplex/ManagedBuild.cs) produces deterministic IL. For AOT a
   small entry point links that assembly by reference. Neither application
   loads a model, a Wasm engine or a Give evaluator at runtime.

## Experimental interface and limits

The experimental Wasm ABI requires a single UTF-8 JSON custom section named
`give.host`. Keep this section when packaging. Earlier unversioned images
require their matching driver or recompilation. The host refuses missing
or unsupported versions before running the entry.

```json
{
  "version": 1,
  "entry": "Notice.main",
  "operations": [
    {"id": 2, "operation": "Give.Console.WriteLine", "resource": "stdout"}
  ]
}
```

Each positive ID denotes one occurrence. The other operation contracts
are `Give.Console.ReadLine` on `stdin` and `Give.Http.SendV3` on `http`.
The latter also requires `endpoint` and `maxBytes` (16). The manifest
describes a trusted compiler output. It cannot grant an endpoint or
authenticate the module. Bind all operations before calling `start()`.

Each instance runs once. Call `complete(id, status, value)` on each
reply. Both exports return two i32 values.

| Field | Meaning |
| --- | --- |
| State | 0 waits, 8 returns the result. −1 rejects a transition without consuming a request. −2 through −5 report overflow, provider failure, invalid HTTP response or invalid decimal input. |
| Value | Number of new requests when waiting, final result on success, zero on failure or rejection. |

Read that many consecutive records from memory offset zero before
dispatch. Each holds three little-endian i32 values, the occurrence ID,
payload and length. For writes, length −1 selects a decimal integer
payload. Otherwise the payload points to that many UTF-8 bytes. Other
operations require zero payload and length. Snapshot the entire batch.
The next reply can reuse those bytes.

Reply to the issuing instance with status 1 and the parsed input, packet
length or write receipt. Status 3 reports a provider fault. Read status 5
records a consumed line whose integer conversion fails. Copy at most 18
packet bytes to offset zero, including the two-byte big-endian HTTP
status. Literals start at `max(18, 12 * operations.length)`. An idle turn
needs a reply to earlier work. No polling or stack suspension is necessary.

This experiment supports straight-line integer callers, scoped and
entry-wide ordering, literal and integer WriteLine, decimal reads, repeated
GETs with one common decoder, and checked addition, subtraction and
multiplication. One call per receiver can be pending at a time. It rejects
caller branches, grouped receivers and unsupported dependencies. It does
not cover loops, arbitrary HTTP grants, cancellation or general text I/O.
The pure HTTP library has its own verified control flow. Default Console
compilation, existing Console artifacts and WASI commands retain their
original ordering and host contracts.
