# Run the Give browser compiler on CIL and WebAssembly

This experiment compares the **compiler itself** on two runtimes. It also
executes the WebAssembly programs the compiler returns. Only use trusted
compiler sources and backends. The examples are input data for the compiler.

## Run the comparison

Use a .NET SDK with the .NET 10 targeting pack and runtime, PowerShell and
Node.js with multi-value WebAssembly. The optional standalone compiler also
needs WebAssembly GC and exception handling. Use a checkout with the restored
Library dependencies. From the repository root, run the following commands.

```powershell
dotnet build Experiments/Library/Library.csproj -c Release --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
& ./Experiments/NumericHost/CompilerComparison/check.ps1
```

The default paths use the current checkout. If the compiler and backend are
in separate source trees, supply both locations. The fixture root includes
`Experiments/SelfHosting/WasmCompiler`, the lexer, assembler, parser,
`examples/collections/Stack.gv` and `Experiments/TypesBcl/ScalarText/Positions.gv`.
The backend directory holds `BrowserWasm*.cs`, `BrowserWasm.mjs` and
`WasmEncoding.cs`. The check reads those trees without modifying them.

```powershell
& ./Experiments/NumericHost/CompilerComparison/check.ps1 `
    -FixtureRoot $compilerRoot -BrowserBackend $libraryDirectory -Standalone -ControlFlow
```

Use `-Standalone` to require and test the additional import-free compiler
module. It needs both `BrowserWasm.Standalone.cs` and
`BrowserWasm.Standalone.mjs`. Omitting the switch still runs the compiler as
WebAssembly with its browser value host.

Use `-ControlFlow` with fixtures supporting scoped branches and counted loops.
It adds checks for scope errors, invalid increments, empty ranges and overflow
in both range bounds and loop bodies. Use `-TextLiterals` with fixtures that
compile string literals. It compares raw and escaped supplementary characters,
scalar traversal and errors for invalid escapes and assignments. The switches
are independent.

The script compiles a few small drivers with the installed SDK and reuses the
Release Library. Each run prints fresh paths for the packages and Wasm files
in the temporary directory and the assemblies in `bin/Release` beside the
script. The latter directory must allow .NET to load assemblies. Preserve
both paths when investigating a failure.

## Check bounded recursion and nested records

Add `-TailCalls` for compilers supporting bounded direct self-calls.
The examples exercise 12,000 transfers, simultaneous argument replacement,
short-circuit guards, dormant faults and checked overflow. The compiler must
refuse mutual recursion, a moving bound and work after a recursive call.

Add `-NestedRecords` for compilers supporting finite record layouts.
The checks use forward declarations, subrecords selected by a branch,
dormant and demanded fields, and records carrying text, characters, flags
and integers. They reject recursive layouts, unknown members and arguments
of the wrong nominal type.

Both switches require the corresponding source capability. For each edit in
these groups the reference frontend separately compiles the editor source.
The checked result must agree with the hand-written expectation. A shared
refusal must match the reference diagnostic at the exact UTF-16 offset,
including after a Windows line break or a supplementary character. Entries
within the Console profile also run as production Console CIL and ConsoleWasm.

## Compare the Native AOT compiler

On Windows x64 with the MSVC linker and cached .NET 10 Native AOT packs,
specify the installed pack version. Use matching versions of the IL compiler,
Windows x64 compiler tools, Native AOT runtime pack and ILLink tasks.

```powershell
& ./Experiments/NumericHost/CompilerComparison/check.ps1 `
    -FixtureRoot $compilerRoot -BrowserBackend $libraryDirectory `
    -Standalone -ControlFlow -TextLiterals -TailCalls -NestedRecords `
    -NativeAotVersion 10.0.16
```

The script looks in `NUGET_PACKAGES` or the default per-user cache. It runs
the SDK's `LinkNative` target offline with one worker and warnings treated as
errors. It checks that the JIT client, compiler image and support library
retain the same hashes across the link. The native executable runs alone,
with no package, managed assemblies or checked engine in its directory.
Every response must match the JIT run. Both clients reject stale package
IDs, bad arguments, malformed UTF-8 and invalid JSON.

The link project and native intermediates stay in the temporary directory.
Only the executable needs a local directory where Windows allows execution.
Missing packs or a failed link fail the requested comparison.

## What is compared

1. The reference frontend builds a closed package from the Give compiler
   sources. The two entries are `Browser.main(text) -> bytes` and
   `Playground.ErrorOffset(text) -> int`. Both emitters reopen that package.
2. A fixture-specific CIL emitter lowers the package to ordinary methods.
   Intermediate values are shared within one call. Lazy arguments and record
   fields retain the producing frame so unused computations can stay dormant.
   The generated image carries the package digest. A separately compiled C#
   client calls it in an isolated directory with just the client, its runtime
   configuration, the compiler image and a private primitive library.
3. The browser backend emits one module per entry. Node runs both with
   `BrowserWasm.mjs`. If present, the fixture's page loader also handles the
   edits. Standalone mode additionally runs both entries from one module with
   zero imports. The checked runner and the JavaScript package evaluator with
   Wasm arithmetic kernels supply independent execution paths.
4. For each edit, the checks compare every output byte and the UTF-16 error
   offset. They instantiate each accepted program without imports and check
   the `run` status and value as well as the `main` result or trap. A refusal
   must emit no bytes. A later valid edit must still work.
5. The [production CIL emitters](../../Library/Cil.md) independently exercise
   the signed-digit kernel and single-input numeric examples. The controls
   cover arithmetic faults, demand order, stale images, malformed plans,
   incompatible signatures, unsupported instructions and occupied outputs.

The private emitter covers only the compiler fixture's pure operations and
value layouts. It uses boxed values and a .NET stack. It does not extend the
supported Console ABI or change command-line target selection. The reference
frontend still builds the initial package. The native link exercises the
comparison client. The check measures agreement on the supplied cases,
with no performance or browser UI claims.
