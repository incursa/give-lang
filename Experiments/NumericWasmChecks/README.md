# Checked WebAssembly exports

The [numeric emitter](../Library/NumericWasm.cs) compiles a verified model
to an import-free WebAssembly module. Each experimental entry point emits
one function named `run`. Keep the original model with the module. Its
record descriptors identify the declared types, field order and signedness
of the cells. The module needs no Give runtime or source text.

| Emitter | Inputs to `run` | Results after the status |
| --- | --- | --- |
| `NumericWasm.Emit(plan)` | Numeric input cells in declaration order | One numeric cell |
| [`EmitRecord(plan)`](../Library/NumericWasm.Records.cs) | Numeric input cells or a single byte window | All numeric leaves of the declared result |
| [`EmitWriter(plan)`](../Library/NumericWasm.Buffers.cs) | Input cells with an optional byte window, followed by the destination window | Number of bytes written |
| [`EmitMap(map)`](../Library/NumericWasm.Map.cs) | Source and destination windows of signed 32-bit cells | Number of bytes written |
| [`EmitSegments(plan)`](../Library/NumericWasm.Segments.cs) | Source window and destination window for indexed pairs | Number of bytes written |
| [`EmitArrays(package)`](../Library/NumericWasm.Arrays.cs) for an integer result | One byte window per argument in the closed entry | Checked integer reduction |
| [`EmitArrays(package)`](../Library/NumericWasm.Transforms.cs) for a bytes result | Source window and destination window | Number of bytes written |

The [unsigned varint matcher](../Library/VarIntLowering.cs) specializes
only the canonical decoder. A changed termination rule or field offset
must use its own checked loop when the ordinary record emitter supports
it. The [record checks](VariableWords.cs) verify the matcher decision
and execute each decoder against the same inputs.

The specialized emitters are library experiments. The general numeric
command and the `cil,wasm` pair keep their single-result contract. A
rejected model produces an error before the emitter returns a module.

## Calling convention

Use `i64` for every parameter and payload cell, including each offset and
length. In JavaScript pass `BigInt` values. Follow the model's depth-first
record order. Sign-extend narrow signed integers and zero-extend unsigned
values. Pass 0 or 1 for a Boolean or bit. A character must be a Unicode
scalar. Preserve all 64 bits of a `ulong` and use `BigInt.asUintN(64, cell)`
to read it as unsigned.

The first result is an `i32` status. Success is 0. A failure clears every
payload cell. The Give failure codes are 1 for overflow, 2 for division by
zero, 3 for bounds, 4 for a failed contract and 5 for invalid data. An
invalid host window or input cell also returns 5.

A byte window takes two adjacent parameters, the offset and byte count in
the exported `memory`. A byte field expands in place. For a writer with
`record.Frame.tag.int.data.bytes`, call
`run(tag, sourceOffset, sourceLength, destinationOffset, capacity)`.
Keep the input stable until the function returns. The writer checks the
selected value before returning 6 for insufficient capacity or 7 for
overlap between the input and the selected output prefix. Overlap with
unused capacity is allowed. The same rules apply to byte transforms and
[grouped records](../Library/NumericWasm.Groups.cs). A failed call leaves
caller memory untouched.

Array programs use the same verified loop descriptions as the CIL array
emitter. A filter can change the number of rows in a reduction. A histogram
or neighborhood transform writes one byte per input byte. A grouped
reduction checks the input stride and writes all groups in key order,
including groups with no input rows. The model defines each row's encoding.

An integer map consumes and produces little-endian signed 32-bit integers.
Offsets and lengths still count bytes. An incomplete input cell fails with
status 5. The map wraps arithmetic at 32 bits and validates shift counts
before shifting. Only a selected operand or an explicit dependency can
propagate an item failure. A named capability requires a host binding and
is outside this closed emitter.

The segment collector accepts a stable in-memory source in the model's
fixed-width or packet format. A packet starts with an unsigned little-endian
32-bit payload length. Each output pair is the original zero-based ordinal
and the signed result, both little-endian 64-bit integers. Filtering keeps
the ordinal. `Take` counts accepted pairs, so an unread tail cannot fail
the call. An incomplete demanded frame, invalid packet length or slice
outside a payload returns 5. This is the collecting interface. It has no
stream, cancellation or publication callbacks.

Only modules with caller buffers export memory. It starts at one 64 KiB
page. Grow it before the call and acquire a fresh view after growth. The
maximum is 2 MiB or 1 MiB per array input, whichever is larger. A segment
collector also allows room for its largest possible output, up to 16 MiB
of pairs plus 1 MiB of input. Each input is limited to 1 MiB.
Static tables are private. Record readers that use both a caller window
and static tables store the tables in a second, unexported memory.
These readers and collection programs that need private intermediate
storage require a host that supports WebAssembly multi-memory.

## Run the checks

From the repository root, use a .NET SDK that targets .NET 10, the .NET
10 runtime and Node.js with WebAssembly multi-value, bulk memory and
multi-memory support.

```sh
dotnet build Experiments/NumericWasmChecks -c Release -m:1
node Experiments/NumericWasmChecks/check.cjs Experiments/NumericWasmChecks/bin/Release/net10.0/NumericWasmChecks.dll
node Experiments/NumericWasmChecks/typed.cjs
```

Pass `records`, `writers`, `maps`, `segments`, `arrays` or `transforms` after
`typed.cjs` to run one suite. The [numeric conformance suite](../Architecture/README.md)
runs all six groups after the scalar checks.
The checks reopen saved models, compare checked results with generated
CIL, then validate, instantiate and call the Wasm modules in Node. The
large array capacity cases use independent expected answers and generated
CIL to avoid building a checked array for every append. The map suite
also compares Wasm with `MapRunner` on graphs outside the compact CIL
profile and checks that the CIL emitter refuses those graphs.

## Standalone browser compiler

[`BrowserWasm.EmitStandalone`](../Library/BrowserWasm.Standalone.cs) emits a
single import-free module from a verified entry package. It compiles the
reachable Give bodies, including calls, guarded expressions, delayed fields
and iteration. The module implements its own UTF-8, text, byte and typed
column operations. It contains no model interpreter. It requires WebAssembly
GC, exception handling, multi-value results and bulk memory. Use a dedicated
worker for interactive compilation.

Build the Release checks as above. Pass the root of a checkout containing
`Experiments/SelfHosting/WasmCompiler` or a saved compiler package with both
`Browser.main` and `Playground.ErrorOffset`. The source command reads the
application units from that checkout. It leaves them unchanged. Use a new
destination for each build. To compare compiler images byte for byte,
use the same backend build and the same application sources for both
the source and package checks.

```sh
node Experiments/NumericWasmChecks/compile-browser.mjs --source-root . give-compiler.wasm
node Experiments/NumericWasmChecks/compile-browser.mjs --package evidence/browser.json reopened.wasm
```

The builder validates the image and checks a successful translation and a
refusal before writing the file. It fails if the selected backend cannot
lower a dependency. The general console and numeric commands keep their
existing contracts.

### Use the compiler in a worker

Serve the compiler as `application/wasm` beside
[`BrowserWasm.Standalone.mjs`](../Library/BrowserWasm.Standalone.mjs).
For distribution, keep [LICENSE](../../LICENSE), [NOTICE](../../NOTICE) and
the [Unicode notice](../ConsolePortable/Unicode-LICENSE.txt) with the compiler,
or use the [static bundle packer](../BrowserWasm/README.md).
Use a trusted compiler build. The adapter takes care of the byte window
and copies the result for each call.

```js
import {createStandaloneCompiler} from "./BrowserWasm.Standalone.mjs";

const module = await WebAssembly.compileStreaming(fetch("./give-compiler.wasm"));
const compile = createStandaloneCompiler(module);
const {bytes, offset} = compile("int main(int x){return x+1;}");
if (offset >= 0) {
    console.log("Rejected source at UTF-16 offset", offset);
} else {
    const program = await WebAssembly.compile(bytes);
    console.log(WebAssembly.Module.exports(program));
}
```

The compiler and the program are different modules. The compiler takes
Give source. An accepted program has separate `run` and `main` exports.
Check those exports and the program's imports before executing it. The
self-hosted compiler defines the supported source subset.

### Module contract

The entry takes one `text`, `bytes` or `int` and returns `bytes` or `int`.
A text-to-bytes entry may also export a text-to-int diagnostic. Both roots
share a private function table, code for common dependencies and constants.
The only public storage is non-shared linear memory.

| Export | Contract |
| --- | --- |
| `memory` | Source starts at byte zero. Text is strict UTF-8, preserving BOMs, line endings and embedded NULs. Ordinary text inputs have 48 pages. Other entries start with 16 pages. |
| `run(i32)` | Pass the input byte count or the integer itself. The two i32 results are the Give status and either an integer or the byte count written at zero. |
| `errorOffset(i32)` | Optional diagnostic on the original input. Returns the status and the UTF-16 offset, with −1 for accepted source. |

For entries with `errorOffset`, the adapter grows the 16-page source
window as needed. Source length must fit a signed 32-bit byte count.
Ordinary text values have a limit of 1,048,576 UTF-16 units. Three bytes
per unit suffice for any valid UTF-8 input in that limit. Owned byte values,
including columns, are limited to 1,048,576 bytes. The module checks the input extent and
encoding before the first demand. A Give failure returns a nonzero status
and zero payload without updating memory. Only a completed byte result
overwrites the corresponding prefix. A zero-length compiler result with
status 0 signals rejected source. It leaves the source in place for
`errorOffset`. Reload the source before querying a successful translation.

The byte operations include strict UTF-8, hexadecimal and canonical padded
Base64, byte access, replacement, concatenation and retained slices.
A direct byte index outside its input returns invalid data (5). A failed
slice extent returns bounds (3). Replacement checks the index before
narrowing the replacement octet, preserving the original buffer.
`Fold` and `FoldBytes` check the model's 65,536-step limit before the
seed and complete each carried value before the next step.

Bounded self-calls admitted by the frontend arrive as finite iteration.
The loop carries the previous activation's values until the next arguments
have been bound. Unused arguments stay lazy. A nondecreasing self-call
fails source validation and a cyclic call graph fails package validation.
The target cannot add general recursion to the source language.

The standalone backend lowers `Optional`, `Attempt`, `Resolve` and `Recover`
through the verified model. An absent optional skips its payload. A present
payload can fail. Recovery handles only a Give value failure and evaluates
its fallback only on failure. Observing a failure leaves it attached to its
producer for other consumers. An attempted record completes the required
fields in declaration order, while ordinary projection can leave a sibling
undemanded. Integer bit reads and replacements check positions before
shifting. A from-end position of one selects the most significant bit.

### Private integer values and columns

The standalone module keeps signed and unsigned 8-, 16-, 32- and 64-bit
integers, `bit`, `bool` and `char` distinct inside the application. A wide
field, argument or result keeps its 64-bit pattern in Wasm. Conversion
checks the destination range. An invalid Unicode scalar returns status 5.
Checked arithmetic reports overflow before a trapping Wasm instruction
can run. Shifts and rotations use the declared operand width.

The column reader validates the header, count and complete payload before
returning a value. Integer rows use the declared width in little-endian
order. Bit and Boolean rows require a canonical zero or one and retain
their separate type headers. Appending or replacing a row preserves the
original snapshot.

The standalone module stores rows in pages of 32. Larger columns use a
tree of pages, with five index bits per level. An edit copies only the
path to the changed row. Growth across a page boundary can add a new
root without rebuilding the other pages. Encoding visits each leaf in
order and preserves the column type header and byte layout.

The column checks compare checked execution, CIL and standalone Wasm on
the same scalar plans. They append across each tree level, replace one
row and reread the earlier value. They also check failure order when a
replacement expression fails and the column has a truncated header.

Stacks, lists and buffers retain their generic element types through
specialization. In a nested record column, projecting a field uses its
flattened offset to select a direct field in the current product. A buffer
reset changes the visible prefix of the new buffer. Existing snapshots
keep their original values, including after a write reuses a position.

The module evaluates dependencies in bounded batches. A suspended call
keeps its argument bindings and, for a loop, the current iteration and
carried state. One private Wasm loop resumes the pending producers before
their callers. A suspended computation is invisible to Give failure
handlers. The call budget counts each new frame once across resumptions.

The compiler keeps a private table of producers for the verified slots.
Identical function bodies can share a table target. Their original
positions still identify the correct frame and local slot. The module
checks cached values, failed demands and inactive guards before calling
a producer. Its public memory contains only the input and completed output.

### Byte values and slices

`ConcatBytes` joins immutable byte ranges. The standalone module stores
large joins as a balanced tree so adding another fragment does not copy
the entire prefix. A slice can span fragments. A retained slice keeps its
bytes even after the caller edits another copy. `ReplaceByte` copies the
affected page and shares untouched ranges with the original.

The byte limit is 1,048,576 per value. The module checks the combined
length before joining. An invalid slice returns status 3. Reading or
replacing a missing byte returns status 5. A replacement outside 0 to 255
returns status 1 after the index check. The module materializes contiguous
bytes for codecs, column decoding and output. A failed call publishes no
partial bytes to the caller's memory.

### Line collections

`SplitLines` treats CRLF as one separator and keeps empty fields, including
the last one. `TrimLines` uses the same character set as `Trim`.
`NonEmpty` filters only zero-length strings. `Sort` compares UTF-16 units
in ordinal order. `Distinct` keeps the first occurrence in input order.
These operations and `Reverse` leave the original list intact.

A list can contain up to 65,536 strings totalling 1,048,576 UTF-16 units.
`AppendLines` checks both limits. `JoinLines` includes each inserted LF
in the text limit. An encoded row carries one little-endian 32-bit byte
length per item followed by that item's strict UTF-8 bytes. An empty list
therefore differs from a list containing one empty string. Column reads
check every row before returning a count or value.

For graphs in the CLR text library's supported subset, the standalone
checks rebuild the library function and require its serialized plan to
match the retained plan before comparing CIL, checked and Wasm results.

### Linked scalar stages

A pure entry can call a named scalar composition. The standalone compiler
emits the stages reachable from the selected entries. A repeated call uses
a fresh frame. Each part resolves its own fold and iteration steps, even
when another part has a step with the same name. The next stage starts
only after the previous one succeeds and completes its entire value.
Suspension preserves the stage number and its bound input.

Scalar record publication supplies all leaves in declaration order. The
backend restores the nested products used by retained callers and honors
the module identities checked by the linker. Private fold state is eager.
A value failure inside a stage keeps its Give status for a surrounding
observation. Terminal scalar option and result publications cannot be
linked as retained call ports. The hosted emitter continues to reject
linked libraries explicitly.

### Execution limits

Host exhaustion is separate from a Give failure. General-purpose
`EmitStandalone` modules trap on exhaustion of their per-call budget of
1,048,576 frames. The browser compiler built by `compile-browser.mjs`
uses the [self-hosting compiler's worker policy](../SelfHosting/WasmCompiler/BrowserTarget.cs)
for both source and package builds. That policy allows the lexer to scan
long edits without counting every temporary frame toward the budget.
Run these compiler images in a dedicated worker that the host can terminate.

The adapter rejects malformed JavaScript strings before encoding and throws on a
nonzero status. It leaves ordinary source refusals available as
`{bytes, offset}`.

### Verification

Run the first command for independent value, column, input and refusal
checks. The optional integration checks consume the self-hosting driver's
retained `browser.json`, `sources.json`, `cases.json` and expected programs
in one directory. Supplying an image also checks byte identity between the
source and reopened-package builds. Add `--stress` to compare longer
expressions and reuse after a failure. The stress checks also select
programs from the supplied evidence. They insert a Unicode comment,
break a return expression and repair it on the same compiler instance.
The test compares both entries with checked execution. Accepted edits
must keep the same program bytes and pass the original calls. Refusals
must return the checked UTF-16 offset and an empty output.

```sh
node Experiments/NumericWasmChecks/standalone.mjs
node Experiments/NumericWasmChecks/standalone.mjs evidence give-compiler.wasm --stress
node Experiments/NumericWasmChecks/worker.mjs /path/to/chromium give-compiler.wasm evidence
```

The standalone checks compare a tagged payload with the host UTF-8
encoder across the Unicode scalar range. Moving the payload past its tag
checks the actual write into the shared input and output window. A failed
concatenation at the byte limit leaves the input untouched. The compiler
integration check calls both exports directly with malformed UTF-8 and
lengths outside the current memory window. It checks for status 5 with
an unchanged input window, then verifies source offsets and compiled images
on the same module. The [integration comparison](../BrowserIntegration/compare.mjs)
checks valid and invalid edits beyond the initial window and a subsequent repair.

The worker check serves the compiler and test inputs over loopback to a
headless Chromium-family browser in an isolated temporary profile. Omit
`evidence` for the smaller worker smoke test. The worker loads the compiler
and byte adapter, compiles a record example, rejects a malformed edit and
compiles the example again. It transfers the original program buffer back
to the page for independent instantiation and execution. With evidence,
the worker also compares every output byte and rejection offset and runs
both exports of each generated program against the recorded calls. A
failed `run` must match the expected status and value. The same call
through `main` must trap.

## Browser entries with a value host

[`BrowserWasm.Emit(package, entry)`](../Library/BrowserWasm.cs) accepts a
public entry in a verified `EntryPackage`. Use this experiment for pure
programs such as the Give-written browser compiler. The entry and all
its dependencies must be in the package. The emitter checks every body
in that closure, including dormant branches. Unsupported operations,
capabilities, linked scalar libraries and unsupported ports fail with
`GV3010` before the emitter returns an image.

This module imports value operations from
[`BrowserWasm.mjs`](../Library/BrowserWasm.mjs). It needs WebAssembly
reference types. Wasm code performs selection, arithmetic, calls, loops
and delayed projections. The host stores values and invocation frames,
indexes Unicode scalars and encodes typed columns. It can resume a long
chain of delayed fields through the module's own compiled function.
The module contains constants, column headers and the entry signature.
Running it requires neither the model nor a compilation service.

Pass a trusted emitted module to `instantiateBrowserWasm`. Use
`WebAssembly.compile` to compile large images asynchronously in a browser.

```js
import {instantiateBrowserWasm} from "./BrowserWasm.mjs";

const compile = instantiateBrowserWasm(await WebAssembly.compile(compilerBytes));
const errorOffset = instantiateBrowserWasm(await WebAssembly.compile(offsetBytes));
const {status, value} = compile(source);
if (status !== 0) throw new Error("Give compiler failed with status " + status);
if (value.length === 0) {
    const error = errorOffset(source);
    if (error.status !== 0) throw new Error("Could not read source offset");
    console.log("Rejected source at UTF-16 offset", error.value);
} else {
    const program = await WebAssembly.compile(value);
    console.log(WebAssembly.Module.exports(program));
}
```

The exported `run` takes a private frame. Call the returned JavaScript
function with separate arguments in declaration order. It accepts signed
32-bit integers, Booleans, Unicode scalar numbers for `char`, strings for
`text` and `Uint8Array` for `bytes`. Inputs and results have separate byte
storage. Text is limited to 1,048,576 UTF-16 units. Byte values, including
encoded columns, are limited to 1,048,576 bytes. A failure returns
`{status, value: null}` with the Give codes above. A bad argument returns
5. Host resource errors propagate separately. The optional `maxFrames`
setting limits call and iteration frames per invocation, including the
entry frame. Its default is 1,048,576.

The compiler's `Browser.main` result is a second Wasm image with no
imports. An empty byte result signals a rejected program. Use
`Playground.ErrorOffset` on the same source to locate the error. A
successful translation reports offset -1. Verify the generated image
and its exports before executing it.

### Reproduce the browser checks

Build the checks as above. The first command below runs standalone
models, including malformed columns, Unicode edge cases, delayed fields,
arithmetic faults and array kernels compared with CIL. The second takes
a saved compiler package that exports both entries. It compares generated
bytes and source offsets with checked execution, then validates and runs
the generated modules.

```sh
node Experiments/NumericWasmChecks/browser.mjs
node Experiments/NumericWasmChecks/browser.mjs compiler.json
```

Append `--stress` to the second command to compare longer expressions
with checked execution, including failures followed by a fresh call.

To create `compiler.json` in a checkout with the Give browser compiler,
use the library's `package` command with `--entry Browser.main` and
`--entry Playground.ErrorOffset`. Supply `examples/collections/Stack.gv`,
`Experiments/TypesBcl/ScalarText/Positions.gv`, the self-hosting
`Lexer.gv`, `Assemble.gv` and `Parser.gv`, and the compiler's `Digit.gv`,
`Wasm.gv`, `Compiler.gv` and `Browser.gv`. Save standard output as UTF-8.

To collect the two images without invoking the checked reference, run
the following from the repository root. The check driver writes binary
standard output, so use a byte-preserving pipe.

```js
import {execFileSync} from "node:child_process";
import {writeFileSync} from "node:fs";

const checks = "Experiments/NumericWasmChecks/bin/Release/net10.0/NumericWasmChecks.dll";
for (const [entry, file] of [["Browser.main", "compiler.wasm"], ["Playground.ErrorOffset", "offset.wasm"]]) {
    const image = execFileSync("dotnet", [checks, "--emit-browser", "compiler.json", entry],
        {maxBuffer: 64 << 20});
    if (!WebAssembly.validate(image)) throw new Error("Invalid module for " + entry);
    writeFileSync(file, image, {flag: "wx"});
}
```
