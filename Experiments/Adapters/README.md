# Generate a C# domain facade

From the repository root with the .NET 10 SDK and a POSIX shell, run

```sh
sh Experiments/Adapters/run.sh
```

The script builds the two [example exports](Delivery/Delivery.msproj.json) as a real CIL library, checks the schema against its `api.json`, generates two C# files and compiles a [detached consumer](Consumer/Program.cs). It needs no external packages. Each run prints a fresh directory under `tmp/adapters`. The generated files in its Consumer directory depend only on the standard library, DispatchRules.dll and Monad.Runtime.dll.

## Use the generated code

```csharp
using Shipping.Domain;

var request = new Shipment(new OrderId(11), new CustomerId(29), "W1", 3, null);
var quote = await Delivery.InvokeAsync(request, Rate);
var free = await Delivery.InvokeAsync(request with { OverrideCents = 0 }, Rate);

static Task<int> Rate(string zone, int customerId, CancellationToken token) =>
    Task.FromResult(125);
```

An absent override issues one read and approves 375 cents. Explicit zero skips the read and approves zero. Three parcels at 20,000 cents yield a `Decision.Rejected` with `Rejection.OverLimit` and the 60,000 cent quote. Both cases carry a typed response with the reconstructed request. Invalid arguments throw before invocation. Provider faults and cancellation propagate. A malformed receipt raises `InvalidDataException`.

The independent [pickup example](Delivery/pickup.json) uses version 2, a synchronous unary callback, text and integer outputs and rejection code 8. Call `Pickup.Domain.Locker.Invoke` for that schema.

## CLI

These commands generate one facade in a fresh directory. Repeat with `Delivery/pickup.json` and a different destination for the second export.

```sh
src=Experiments/Adapters
mkdir -p tmp/adapters
work=$(mktemp -d tmp/adapters/cli.XXXXXX)
dotnet run -c Release --project Experiments/Library -- build "$src/Delivery/Delivery.msproj.json" "$work/lib"
dotnet build -c Release "$src/Generator"
gen="$src/Generator/bin/Release/net10.0/Generator.dll"
api="$work/lib/api.json"
schema="$src/Delivery/adapter.json"
dotnet "$gen" check "$api" "$schema"
dotnet "$gen" generate "$api" "$schema" "$work/Delivery.g.cs"
dotnet "$gen" verify "$api" "$schema" "$work/Delivery.g.cs"
```

`check` validates the contract, `generate` creates a new file without overwriting and `verify` compares the file byte for byte with fresh output. Successful commands exit 0. Invalid input, mismatches, stale output and existing destinations exit 1. Output is UTF-8 without BOM, with LF endings and no timestamps or absolute paths. The delivery fixture also has a dedicated `test API SCHEMA` command used by the script.

## Schema and receipt

Start with [adapter.json](Delivery/adapter.json). The generator accepts one `monadsharp.adapter.v1` schema and one `monadsharp.library.v1` API. Use exact camelCase keys. Omit optional properties. Duplicate keys, unknown schema members and explicit nulls fail.

- Match assembly, type, export, `lines` result, async mode and every parameter and callback in ABI order. A callback declares name, input, optional secondInput, output and effect. Kinds are int, text, bytes and lines. Pure delegates return directly. Read delegates take a trailing cancellation token and return a task. Optional integer result bounds apply before the value reaches the graph.
- Give each facade its own namespace. Use ASCII identifiers of at most 100 characters starting with uppercase letters, then letters, digits or underscores. Source parameter names may start lowercase. Namespace and library paths are dotted with a 200-character maximum. The generator checks reserved record members and requires distinct generated names. Reusing a nominal type name on inputs deliberately shares that ID type.
- Each input names a C# field, an ABI parameter and a kind. Use int with optional inclusive min and max, or text for a 1–32 character ASCII identifier containing letters, digits and hyphens. A nominal int becomes a readonly record struct. A plain int with a presence parameter becomes `int?`. Its ABI takes the flag first and payload second. Null encodes as (0, 0), zero as (1, 0).
- Return a flat string array containing the positive receipt version, a decision code, all flattened inputs in ABI order and all declared outputs in order. Use canonical signed decimal int32 cells. Approval is 0. Each positive rejection code maps to a distinct enum member. Unknown status, incorrect length or version, malformed flags, nonzero absent payloads and request mismatches fail.
- Output int and text fields use the same scalar bounds. An integer `whenPresent` field must equal its named optional input when present. An integer `product` must equal two earlier plain integers multiplied in 64 bits. Pricing policy remains in [Delivery.msf](Delivery/Delivery.msf). Its input and provider caps keep the maximum total at 1,000,000,000 cents.

## Evidence and scope

The script mutates the actual API and schema, checks repeat generation under a different culture, verifies stale and overwrite failures, executes both exports, tests malformed receipts and confirms that compiling a call with swapped ID types fails with CS1503. Tests use local callbacks only.

This prototype supports 1–32 flattened parameters, 0–16 callbacks, 1–32 outputs and 1–32 rejection codes per schema. Schema files are capped at 64 KiB, API descriptions at 64 MiB and JSON depth at 32. The generator checks the selected public signature. It trusts the supplied library, metadata and policy. It does not authenticate DLLs or infer field meaning from the graph. The wire schema is a convention shared with the producer. Bump the receipt version when changing layout or meaning. Same-kind output swaps need explicit invariants to be detectable. Direct calls to primitive exports bypass facade checks.
