# Library projects

Save a UTF-8 `.msproj.json` file next to your sources. The [Shipping example](../Interop/Shipping/Shipping.msproj.json) builds a library with five public methods.

```json
{
  "assembly": "Shipping",
  "type": "Acme.Shipping",
  "sources": ["Quote.msf", "Rates.msf", "Manifest.msf"],
  "exports": ["Price", "Cartons", "Destinations", "Manifest", "ReadManifest"]
}
```

From the repository root, check the project before building it.

```sh
dotnet run -c Release --project Experiments/Library -- check Experiments/Interop/Shipping/Shipping.msproj.json --json
mkdir -p tmp
out=$(mktemp -d tmp/shipping.XXXXXX)
dotnet run -c Release --project Experiments/Library -- build Experiments/Interop/Shipping/Shipping.msproj.json "$out"
```

All four fields are required. Optionally include `imports`, an array of local `.msproj.json` paths. The root project may also declare `clrImports`. Use exact JSON field names once each. Each project needs at least one source or import.

- Use simple or dotted ASCII identifiers for assembly and type. The assembly names `Monad.Runtime`, `System.Runtime` and `System.Private.CoreLib` are reserved regardless of case.
- List 1–64 distinct, case-sensitive function names in the root project's export order. Imported projects may have empty exports. Only the root defines the generated API. Public names are limited to 200 characters each. Each exported graph permits 32 parameters and 256 nodes including parameters. No `main` is required. Library code cannot use `ReadText`.
- Use relative paths with forward slashes from each declaring manifest. Keep normalized paths inside the root project's directory and avoid symbolic links. Imports are visited depth-first in list order before local sources. Cycles are errors. Each normalized source path contributes once, even across shared imports.
- Each UTF-8 `.msf` file must parse independently. Diagnostics use root-relative file paths, one-based lines and columns, and zero-based UTF-16 offsets. The loader permits 64 projects including the root, 64 KiB per manifest, 256 unique sources and 1 MiB of source bytes in total, including any UTF-8 BOM.

## Calling C# from a library

Declare callbacks in the root manifest. The C# caller supplies delegates on each method call. The manifest never loads a DLL. Imported projects must omit `clrImports` entirely, even if empty. Their source files can use callbacks declared by the root.

```json
{
  "assembly": "Quotes",
  "type": "Acme.Quotes",
  "sources": ["Quote.msf"],
  "exports": ["Price"],
  "clrImports": [
    { "name": "JsonRate", "input": "text", "output": "int", "effect": "pure" },
    { "name": "Fetch", "input": "int", "output": "text", "effect": "read" }
  ]
}
```

In `Quote.msf`, call each callback like a unary function.

```text
int Price(int id) {
    var json = Fetch(id);
    var rate = JsonRate(json);
    return rate;
}
```

C# calls `await Acme.Quotes.Price(id, JsonRate, Fetch, cancellationToken)`. Here `JsonRate` is a synchronous `Func<string, int>` that parses JSON. `Fetch` is a read-only `Func<int, CancellationToken, Task<string>>` that can use an HTTP client. The host must honor the declared effects and cooperate with cancellation.

- Declare at most 16 distinct case-sensitive identifiers of up to 200 ASCII characters. Avoid builtins, type names, functions, parameters, local names and `cancellationToken`.
- Every callback requires `name`, `input`, `output` and `effect`. Add `secondInput` for a binary callback. Omit it for a unary callback. Explicit `null` is invalid. Use lowercase `pure`, `read` or `ordered` for the effect.
- After source arguments, supply each callback referenced in the expanded export once, in manifest order. This includes callbacks on unselected branches. Ordered calls also have resource obligations. An export with any read or ordered callback also requires a final `CancellationToken` and returns a `Task<T>`. Other exports remain synchronous.

### Two arguments and arrays

Each input and the result can independently use `int`, `text`, `bytes` or `lines`. These map to C# `int`, `string`, `byte[]` and `string[]`, respectively. The runtime copies arrays when passing them to a callback and when accepting its result.

For example, a host can fetch a byte range and split it into lines. Save this manifest beside `Rows.msf`.

```json
{
  "assembly": "Reports",
  "type": "Acme.Reports",
  "sources": ["Rows.msf"],
  "exports": ["Preview"],
  "clrImports": [
    { "name": "FetchBytes", "input": "text", "secondInput": "int", "output": "bytes", "effect": "read" },
    { "name": "FirstRows", "input": "bytes", "secondInput": "int", "output": "lines", "effect": "pure" }
  ]
}
```

In `Rows.msf`, pass `input` first and `secondInput` second.

```text
lines Preview(text key, int size, int count) {
    var data = FetchBytes(key, size);
    var rows = FirstRows(data, count);
    return rows;
}
```

C# calls `await Acme.Reports.Preview(key, size, count, FetchBytes, FirstRows, cancellationToken)`. The read delegate is `Func<string, int, CancellationToken, Task<byte[]>>`. The pure delegate is `Func<byte[], int, string[]>`.

Editors can call `LibraryProject.ParseClrImports(manifest)` to check a root manifest string and obtain ordered callback contracts without reading files. The 64 KiB limit counts UTF-8 bytes including any initial BOM. Use `LibraryProject.Load(path)` to follow imports and parse source files.

### Ordered resources

For a conversation, declare both directions on one resource. For example, the [dialogue manifest](../Dialogue/Rules/Dialogue.msproj.json) includes these entries in `clrImports`.

```json
[
  {"name":"WriteLine","input":"text","output":"int","effect":"ordered","resource":"terminal"},
  {"name":"ReadLine","input":"text","output":"text","effect":"ordered","resource":"terminal"}
]
```

Only ordered imports take a resource. Use a case-sensitive identifier of 1 to 200 ASCII characters. All calls on the same key in one expanded invocation form a chain in program order. The last call is a completion obligation, even when the return value ignores every call. A write should complete after its prompt becomes visible. A read should complete after consuming one answer.

An excluded branch consumes no input. A skipped step preserves the order of the surrounding active steps. Failure stops successors on that resource. Separate resources may overlap. Use an explicit serial region when success must carry across resources. The host must arbitrate access across invocations and account for any effect that happened before a cancellation or error.

### Access groups on a provider instance

Use `groups` with `ordered` when the provider shares state across invocations. For example, the [cursor project](../ResourcePilot/Rules/Cursors.msproj.json) declares this operation.

```json
{"name":"Snapshot","input":"text","secondInput":"text","output":"text","effect":"ordered","resource":"pair","groups":["left","right"]}
```

Here `pair` is a receiver role. Each binding of the role identifies an actual provider object. Choose one group for all its operations to exclude other operations on the instance. To coordinate a singleton, reuse its scope in every call. Use separate scopes for independent instances. Use multiple groups on an operation requiring joint access. The order of group declarations has no effect on admission.

Use 1 to 16 distinct, case-sensitive group names per operation, each at most 200 ASCII letters, digits or underscores with a nonnumeric first character. One receiver cannot mix grouped and ungrouped calls. Neither pure nor deferred read callbacks accept groups. Even a grouped method in a dormant branch needs a valid binding. It executes only on the selected path.

The generated delegate parameter becomes a `Monad.Runtime.ResourceMethod<TDelegate>`. See [the provider](../ResourcePilot/CursorPair.cs) for the binding code and [resource semantics](../Computation/Resources.md) for limits. A host that cannot implement the contract must reject the call before invoking providers.
