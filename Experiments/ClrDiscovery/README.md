# Review a local DLL for CLR callbacks

This .NET 10 preview inventories public methods declared in a managed assembly. It reads PE metadata with `PEReader` and `MetadataReader`. It never loads the target into the runtime, follows dependencies, executes method bodies or attributes, or edits a project.

From the repository root, try the included [fixture](Fixture/Providers.cs).

```sh
dotnet build Experiments/ClrDiscovery/Fixture -c Release
dotnet build Experiments/ClrDiscovery -c Release
tool=Experiments/ClrDiscovery/bin/Release/net10.0/Monad.ClrDiscovery.dll
dotnet "$tool" scan Experiments/ClrDiscovery/Fixture/bin/Release/net10.0/Fixture.dll
```

Exit 0 writes one JSON report to stdout, even when no method matches. Invalid arguments or an unreadable assembly produce exit 1 and JSON on stderr with `schema` and `error`. Run the built tool directly when piping JSON to other programs.

## Interpret the report

Schema `monadsharp.clr-discovery.v1` includes the simple `assembly` name and a `methods` array in metadata order. Each row has a hex MethodDef `token`, `declaringType`, `name`, display `signature`, boolean `compatible` and `reasons`. Overloads have distinct tokens. Tokens and suggested names can change on rebuild.

Compatible rows include a `proposal` like this one.

```json
{
  "manifest": {
    "name": "Clr_Slice_06000006",
    "input": "lines",
    "secondInput": "int",
    "output": "lines"
  },
  "requiredEffect": "pure",
  "adapter": "global::System.Func<string[], int, string[]> Clr_Slice_06000006 = global::@DiscoveryFixture.@Providers.@Slice;"
}
```

**Compatibility covers the call shape only.** The manifest fragment intentionally omits `effect`. The fixture's `Log(int)` also matches a synchronous shape, but writes to the console and must not be approved as pure.

1. Review the implementation and its dependencies. Synchronous candidates require deterministic, side-effect-free behavior. Asynchronous reads must be safe to omit, overlap and cancel. Reject a candidate when those promises cannot be established.
2. For an approved candidate, choose a stable, unique name and add the reviewed `effect` to the fragment. Put only that completed declaration in the root project's `clrImports` list. The project limit is 16. Omit `secondInput` for unary methods.
3. Reference the provider assembly in the C# consumer. Use the typed `adapter` assignment to select the overload. Pass the delegate in the order shown by the generated export's `api.json`. Follow the [library guide](../Library/README.md) for the export's own cancellation token and async return.

## Signature rules and limits

Each value position independently supports `int` (`int`), `text` (`string`), `bytes` (`byte[]`) and `lines` (`string[]`). A public static method on an accessible, non-generic type may take one or two values. A synchronous result must be a value. A read adds a final `CancellationToken` after the values and returns `Task<T>`. Only ordinary framework references to the token and generic task are recognized. Metadata identity checks do not certify the publisher or implementation.

Excluded rows omit the proposal and list one or more reason codes.

| Area | Codes |
| --- | --- |
| Method or declaring type | `instance`, `abstract`, `special-name`, `native-import`, `unmanaged-only`, `inaccessible-type`, `generic-method`, `generic-type` |
| Arguments and return | `arity`, `by-ref`, `unsupported-input`, `unsupported-output`, `calling-convention` |
| Cancellation | `missing-final-cancellation-token`, `unexpected-cancellation-token` |
| Preview limits | `unsupported-identifier`, `signature-limit` |

The scanner restricts adapter names to ASCII identifiers, skips signatures over 1,024 bytes and rejects type nesting beyond 128 levels. It inventories declared public methods in the supplied module only. It cannot resolve inherited members, verify nullable promises, validate provider behavior or guarantee compilation against a particular consumer's references. Use trusted local build artifacts. This process has no isolation boundary for malformed input.

## Reproduce the checks

```sh
python3 Experiments/ClrDiscovery/check.py
dotnet build Experiments/Library -c Release
python3 Experiments/ClrDiscovery/check.py --library Experiments/Library/bin/Release/net10.0/Monad.Library.dll
```

The test builds a DLL with an execution sentinel and a second DLL spanning 160 value and effect combinations. It checks exclusions, overload selection, deterministic output and malformed input, then compiles all generated method groups without running them. The optional library check verifies rejection of incomplete declarations and compiles a consumer of an emitted library with two explicitly reviewed fixture callbacks.
