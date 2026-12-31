# Call a MonadSharp library from an SDK project

For the optional [bounded stream export](../Library/Streams.md), set `<MonadSharpStream>Encode</MonadSharpStream>` to one exported function. Its name participates in the incremental build key.

With the .NET 10 SDK, run the sample from the repository root.

```sh
sh Experiments/BuildIntegration/run.sh
```

The script runs an ordinary C# project. These commands work directly too.

```sh
dotnet build Experiments/BuildIntegration/Consumer -c Release
dotnet run --project Experiments/BuildIntegration/Consumer -c Release
```

Expected output is `Pickup 0 cents, delivery 555 cents, supplier calls 1`. [Charge.msf](Freight%20Rules/Charge.msf) declares a rate lookup before the branch. Pickup skips it. A three-parcel delivery adds the local rate of 450 cents to three handling fees of 35 cents. [Program.cs](Consumer/Program.cs) supplies the local rate table and calls the exported method with a typed delegate and cancellation token.

## Add it to an existing app

1. Place the [library manifest](Freight%20Rules/Freight.msproj.json) and its sources in a dedicated folder. Keep [imports](../Library/Projects.md) under that folder.
2. Add one item and an import inside the consuming SDK-style project. Adjust the two example paths relative to that project. Import after the item.
3. Call the public static type named in the manifest and build normally.

```xml
<ItemGroup>
  <MonadSharpProject Include="../Freight Rules/Freight.msproj.json" />
</ItemGroup>
<Import Project="../MonadSharp.targets" />
```

The [complete project](Consumer/Dispatch.csproj) needs no package or manual assembly references. When imported from its checkout location, [MonadSharp.targets](MonadSharp.targets) adds a build-only project reference to the [Library CLI](../Library/Library.csproj). MSBuild resolves the compiler DLL and builds the library before C# reference resolution.

### Use a prebuilt local CLI

To keep the compiler project out of the application build, run `dotnet build Experiments/Library -c Release` once. Copy its entire `bin/Release/net10.0` directory and the targets file to the application tree. For example, put the targets file in `tools` and the CLI files in `tools/MonadSharp`. Keep the manifest item above. Set this property **before** the import, replacing the previous import.

```xml
<PropertyGroup>
  <MonadSharpCompiler>$(MSBuildProjectDirectory)/tools/MonadSharp/Monad.Library.dll</MonadSharpCompiler>
</PropertyGroup>
<Import Project="tools/MonadSharp.targets" />
```

The build uses the local `dotnet` host and accepts paths with spaces. Use a dedicated CLI directory, separate from the app's output.

## Rebuild and cleanup

- The compiler stages the generated assembly, `Monad.Runtime.dll`, optional XML documentation and `api.json` under `$(IntermediateOutputPath)MonadSharp/$(MSBuildProjectFile)/compiled`. The SDK copies the two DLLs and available XML beside the app. The API report and compiler stay out of the app output.
- Every build checks SHA-256 hashes of the manifest tree's `*.msproj.json` and `*.msf` files, the local tool DLLs and host configuration, the targets file and the generated file set. Unchanged builds skip the CLI. Changes to unrelated matching files inside that tree may rebuild the library. This avoids a second manifest parser and notices deletions and edits with preserved timestamps.
- A changed input invalidates the fingerprint before the CLI runs. Only success records a new one. A failed source build stops `dotnet run` and shows the compiler diagnostic. As with C# builds, an earlier successful app may still exist in `bin`. Avoid `--no-build` when checking changes.
- Use `dotnet clean Experiments/BuildIntegration/Consumer -c Release` to clean the matching configuration. Design-time reference resolution can use a previously generated library. Run a normal build first.

This preview supports one root manifest per consuming project, with any source imports the library compiler accepts. Use distinct application and generated assembly names and separate intermediate directories for independent builds. The tested path is a local .NET 10 console app. Packaging, deployment and IDE file watching are outside this example.

## Regression checks

```sh
python3 Experiments/BuildIntegration/check.py
```

The checks use the Python standard library and the .NET SDK. They build from the checkout, then exercise a detached app and prebuilt CLI under a temporary directory with spaces. They verify the runtime output and hashes, no-op behavior, imported source and manifest edits, removal of documentation, assembly renaming, missing or corrupted outputs, compiler diagnostics, failed-build recovery and clean rebuilds.
