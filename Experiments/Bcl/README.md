# MonadSharp integer library

[Core.msf](Core.msf) contains 16 ordinary typed functions. The .NET 10 driver embeds that source at build time and composes it with a typed app. All arithmetic and branching execute in the resulting program. Neither a language extension nor an additional runtime library is required.

## Run the brightness tool

Run these commands from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/Bcl -- build Experiments/Bcl/sample/brightness.msf tmp/bcl/brightness.msf
dotnet run -c Release --project Experiments/Apps -- build tmp/bcl/brightness.msf tmp/bcl/brightness
dotnet tmp/bcl/brightness/Apps.dll --trace
```

The default packed color 3368601 (#336699) plus 24 per channel gives **4947633 (#4B7EB1)**. Run the last command without `--trace` for interactive input. Try `color=255 offset=-10` for 245. A negative packed input uses its low 24 bits. The offset is clamped before addition, so even the signed integer extremes cannot overflow a channel sum.

Open `tmp/bcl/brightness/index.html` for the WebAssembly version. Follow a call from the [sample](sample/brightness.msf) into `BclClamp`, `BclLess` and `BclNegative`. The host maps each occurrence to the composed file and retains the caller lines. Repeated calls can share a definition line while having distinct occurrence IDs.

## Use the library in another app

Write a typed `.msf` with a parameterless `main` and an adjacent `.app.json` as in the [Apps guide](../Apps/README.md). Use a separate generated destination. Bind literals or intermediate calls to variables before passing them as arguments.

```csharp
int main()
{
    var raw = read(input.level);
    var level = BclByte(raw);
    var shown = write(output.levelbyte, level);
    return shown;
}
```

```json
{"title":"Level","description":"Clamp to a byte","inputs":[{"name":"level","label":"Level","value":300}],"outputs":{"levelbyte":"Byte"}}
```

`Bcl build INPUT.msf OUTPUT.msf` writes the source, manifest and [origin file](origins.md). Keep these together in a dedicated directory. The origin file includes local paths and complete source text. The input is a verbatim prefix of the output. Two LF characters separate it from the library. The composer checks existing outputs before replacing them. Use one writer. Each rename is separate and an interrupted build can leave an inconsistent set. Rebuild into a fresh directory if needed.

There is no import search. The driver parses both inputs, compares function and type names ordinally and reports a conflicting library export as BCL001 on the app declaration. The binder disallows local names matching any global declaration. If an app defines a function called `red`, for example, the driver uses a separate semantic snapshot to rename the library's corresponding local and its uses. It never edits application text. All public helper names remain reserved in the composed file, even unused ones. Launch the [debugger](../Editor/DEBUGGING.md) from the generated file. It maps calls to the original app and Core.msf when the snapshots match. The standalone editor sees unresolved helpers in the original fragment until composition.

The driver parses and emits the combined text, verifies the graph, validates its manifest and constructs a source map before writing. The normal host builds both targets. Unused definitions are checked but expand to no graph nodes.

## Integer contracts

All arguments and results are signed 32-bit integers. Predicate results are 0 or 1. Counts below were measured with a single non-serial invocation and already bound arguments. Counts include nested calls and both arms. Serial forwarding and host I/O can add nodes. The app limit is 256 expanded nodes. The sample uses 125.

| Function | Behavior | Nodes |
| --- | --- | ---: |
| `BclNegative(x)` | 1 when x is negative | 5 |
| `BclLess(x,y)` | Signed x < y across the full range | 18 |
| `BclMin(a,b)`, `BclMax(a,b)` | Smaller or larger input | 19 each |
| `BclClamp(x,low,high)` | Inclusive bounds. Fails explicitly for low > high | 58 |
| `BclSign(x)` | −1, 0 or 1 | 11 |
| `BclAbs(x)` | Magnitude, saturating −2147483648 to 2147483647 | 16 |
| `BclByteUpper(x)` | Upper cap of 255. Negative inputs stay negative | 4 |
| `BclByte(x)` | Saturate to 0 through 255 | 8 |
| `BclRgb24(packed)` | Low 24 bits as a nonnegative integer | 7 |
| `BclRed(packed)`, `BclGreen(packed)`, `BclBlue(packed)` | RRGGBB order, ignore the high byte | 9 / 11 / 9 |
| `BclPackRgb(r,g,b)` | Saturate each channel then pack RRGGBB | 30 |
| `BclRequireByte(x)`, `BclRequireRgb24(packed)` | Return input unchanged in 0..255 or 0..16777215 respectively. Otherwise fail explicitly | 11 / 10 |

The grammar compares a variable against a literal. Comparing two arbitrary integers by subtracting them can wrap. `BclLess` compares their signs first, so it subtracts only when the difference fits. Remainder follows the dividend, so RGB extraction normalizes negative remainders before dividing. No color space conversion or alpha blending is implied.

A rejecting helper produces a failure and no value. Use its returned value for dependent work or a serial success gate when validation must authorize a later independent write. A failed validation leaves unrelated eligible work free to finish.

## Verify

```sh
dotnet build Experiments/Bcl -c Release
node Experiments/Bcl/origins.cjs
node Experiments/Bcl/test.cjs
```

The integration test uses Node.js with WebAssembly support and no npm packages. It builds three real app packages in a temporary directory, validates occurrence and call-line maps, runs the packaged .NET host and the existing browser scheduler under Node, and compares values, writes and failures to independent JavaScript calculations. It includes signed extremes, reversed bounds, invalid colors, declaration collisions, deterministic rebuilds and seeded extra Wasm checks. It does not automate the browser UI.

[Boundary research and compatibility decisions](BOUNDARIES.md)
