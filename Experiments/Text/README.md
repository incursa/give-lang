# Compile a text program

Use the .NET 10 SDK from the repository root. The [eleven examples](examples) also run in the [offline Text Lab](../TextLab/README.md) and through **MonadSharp: Run Text Program** in [VS Code](../Editor/README.md).

```sh
dotnet build Experiments/Text -c Release
host=Experiments/Text/bin/Release/net10.0/Monad.Text.dll
dotnet "$host" check Experiments/Text/examples/sort.msf
printf ' z\na\nz\n' | dotnet "$host" run Experiments/Text/examples/sort.msf
dotnet "$host" build Experiments/Text/examples/sort.msf tmp/sort
```

The result is `a`, LF, `z`. The CLI reads UTF-8 through EOF, preserves an input BOM as data and adds no newline. Compilation and data errors go to stderr with exit code 1. The build writes `app.wasm` and `app.json` in the destination. The JSON includes the source code, typed operation sequence and result slot. Use a separate output directory per program.

For typed integer helpers, conditional returns and cancelable reads, use the [mixed data profile](../Data/README.md).

## Write a transformation

This [hex to Base64 program](examples/hex-to-base64.msf) converts `00ff80` to `AP+A`. The intermediate bytes can contain arbitrary binary data.

```csharp
text main(text source)
{
    var data = Unhex(source);
    var output = Base64(data);
    return output;
}
```

The experimental text profile shares the compiler's lexer, parser and UTF-16 coordinates. It takes one text argument and returns text. Define typed helpers, nest calls with matching types or bind results to locals. [Sort](examples/sort.msf) shows a helper returning a list of lines. Simple aliases reuse the same slot. The compiler checks unused helpers as well. This profile runs straight-line transformations separately from integer graphs. It has no effects, branching, recursion, general collections or graph stepping.

## Portable library

| Operations | Contract |
| --- | --- |
| `Utf8`, `DecodeUtf8` | Convert between well-formed text and bytes. Reject malformed input. Preserve BOMs. |
| `Hex`, `Unhex` | Emit lowercase hex or accept pairs of hex digits in either case. |
| `Base64`, `Unbase64` | Standard alphabet, canonical padding and zero unused bits. Both codecs reject whitespace. |
| `SplitLines`, `JoinLines` | Split on CRLF, CR or LF, preserving empty entries. Join using LF. |
| `Trim`, `TrimLines`, `NonEmpty` | Trim text or each line using ECMAScript whitespace, including U+FEFF and excluding U+0085. NonEmpty removes only zero-length entries. |
| `Distinct`, `Sort`, `Reverse` | Keep the first exact occurrence, sort in ordinal UTF-16 order or reverse line order. Case and Unicode normalization remain unchanged. |
| `Concat`, `ConcatBytes`, `AppendLines` | Combine two values of the same kind in argument order. |

Every intermediate must fit. Limits are 1,048,576 UTF-16 units per text or summed across one line list, 1,048,576 bytes per byte buffer and 65,536 lines per list. These limits apply separately to each value. Each expanded function allows 256 operations, 1,024 bindings and a path of 128 helper calls.

## Inspect and verify

The [compiler](../../Compiler/TextCompiler.cs) assigns the input slot zero. Each operation reads earlier slots and appends one result. The [emitters](Emit.cs) verify operand kinds before emitting an in-memory CIL method or a WebAssembly module. CIL calls the [.NET library](Library.cs). Wasm calls named `bcl` imports in [browser.js](browser.js) using integer handles private to each invocation. Call `runText(wasmBytes, input)` with a generated module. The lab embeds the runtime and modules together.

```sh
dotnet Experiments/Text/bin/Release/net10.0/Monad.Text.dll test
python3 Experiments/TextChecks/check.py
node Experiments/Text/browser-test.cjs
# Optional with Playwright and Chromium available
node Experiments/Text/browser-test.cjs --browser
```

The [independent checks](../TextChecks/README.md) compare raw output bytes, errors and slot reuse. Set CHROMIUM to a local browser executable if needed. See [Text Lab checks](../TextLab/README.md) for the browser interface.
