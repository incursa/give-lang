# Compile a MonadSharp library for C#

Explore the [offline plan viewer](../PlanViewer/) with source-free plan JSON or run `inspect PROJECT [--stream EXPORT]` in the library CLI for source links and compiler decisions. The preview ZIP includes ready-to-open pages under `Plans/`. The [scalar CIL decision](Cil.md#inspect-the-emitted-method) records the body, its reason and any inlining request. CPU scheduling is a separate decision.

For [bounded streams](Streams.md), add `--stream EXPORT` to the build command. The generated synchronous drivers use borrowed buffers. The ordinary scalar export keeps its original callback and snapshot contracts.

Run from the repository root with the .NET 10 SDK. The [shipping application](../Interop/README.md) builds a library and calls it from an ordinary C# project.

```sh
sh Experiments/Interop/run.sh
```

To inspect the intermediate files, use a new or empty output directory.

```sh
project=Experiments/Interop/Shipping/Shipping.msproj.json
dotnet run -c Release --project Experiments/Library -- check "$project" --json
mkdir -p tmp
out=$(mktemp -d tmp/shipping.XXXXXX)
dotnet run -c Release --project Experiments/Library -- build "$project" "$out"
```

| File | Purpose |
| --- | --- |
| Shipping.dll | Public static methods on Acme.Shipping, emitted directly as CIL |
| Monad.Runtime.dll | Shared validation, text, codec and arithmetic operations |
| Shipping.xml | Optional CLR documentation for exported methods with adjacent plain-text `///` summaries |
| api.json | Export names, kinds, declaration locations, expanded dependencies and SHA-256 hashes of the DLLs |

Reference both DLLs as shown in [Dispatch.csproj](../Interop/Consumer/Dispatch.csproj). Keep the XML next to the library for documentation lookup. No compiler, source files, JSON reader or graph interpreter is needed at application runtime. The caller supplies arguments using `int`, `string`, `byte[]` and `string[]`. Nulls, invalid Unicode and values outside the [runtime limits](../Runtime/README.md) fail at the public boundary, even for an argument the chosen branch never uses. Arrays are copied at entry and return.

## Compile a map independently

Use `map-plan PROJECT ITEM` to write a unary map document, then
`build-map PLAN.json FRESH_DIRECTORY` to compile the document alone.
For a fused filter, map and reduction, see [record pipelines](../PipelineChecks/).
`Monad.Generated.IntegerMap.Run(int[] items, CancellationToken token)`
reads a stable array, allocates a separate result and executes the ordered
loop directly in CIL. Cancellation throws without publishing the result.
The backend accepts closed pure integer bodies with no Div, Mod or After.
Straight-line bodies can use all 256 slots. Guards or selections limit the
body to 32 slots and 64 expanded occurrences. Use the [map runner](../MapExecution/)
for supported binding and scheduling policies outside that subset.

## Authoring

The [manifest](../Interop/Shipping/Shipping.msproj.json) names an assembly, one public static type, its sources and its explicit exports. [Local imports](Projects.md) include source definitions in a single namespace. Only the root export list selects methods for the public type. Keep helpers private by omitting them. A library needs no main function.

```csharp
/// Compute the retail price or use a supplier rate for bulk orders.
int Price(int units, text rate)
{
    var parsed = ParseInt(rate);
    if (units < 10) { return units * 12; }
    else { return units * (parsed + 1); }
}
```

A C# call to `Price(4, "pending")` returns 48. Calling `Price(10, "pending")` throws `System.IO.InvalidDataException` because the selected calculation needs the conversion. Putting `serial` on the function forces the earlier conversion to succeed before choosing a result. C# still evaluates the arguments to the call. Passing the return value of a C# network call cannot defer that call.

## Supply C# methods to MonadSharp

Declare the permitted callbacks in the root [project](Projects.md) and call them like other functions in the [.msf source](../ClrInterop/Quotes/Quotes.msf). The [C# consumer](../ClrInterop/Consumer/Program.cs) supplies the implementation on each invocation.

```csharp
int local = Quotes.PriceJson(10, json, RateJson.Parse);
int remote = await Quotes.Price(10, RateJson.Parse, client.Fetch, token);
```

| Declaration | C# parameter | Execution |
| --- | --- | --- |
| JsonRate, pure, text to int | `Func<string,int>` | Parse only when the rate is needed |
| Fetch, read, int to text | `Func<int,CancellationToken,Task<string>>` | Start the read on demand and await its completion |

A CLR callback accepts one or two arguments. Each argument and the result can independently use `int`, `text`, `bytes` or `lines`. A binary read or ordered call appends a token after the two inputs. For example, the [grocery manifest](../BatchPilot/Rules/Grocery.msproj.json) declares FetchQuote as `Func<string, int, CancellationToken, Task<string[]>>`. Array arguments are snapshotted independently, even when two input slots refer to one value. Array results are copied before downstream use. Its effect is a promise by the caller. Keep pure callbacks deterministic, safe to invoke concurrently and free of observable side effects. [Independent CPU operands](Cil.md#scheduling-pure-synchronous-pairs) may run on separate threads even in a synchronous export. Reads must be safe to overlap and to omit. The host owns endpoints, client lifetime, deadlines and cancellation handling. Only pass trusted implementations. The compiler cannot inspect C# behavior.

The [emitter](Cil.md) appends one delegate per distinct referenced import after the source parameters, in manifest order. This includes references on dormant paths. A read or ordered callback anywhere in that expanded export adds a final required `CancellationToken` and changes the return type to `Task<T>`. Other exports stay synchronous. Changing a helper can therefore change the public signature. In `api.json`, inspect each export's `isAsync`, `clrImports` and each `ClrCall` node's `resource` and source locations.

Only the selected branch runs. Shared uses of a slot reuse its result. A [proven sequence](Cil.md#exports-with-clr-reads-and-ordered-effects) saves typed values across suspension. Other asynchronous exports share a memoized task per demanded slot. Two independent reads may overlap even with equal arguments. [Ordered callbacks](Projects.md#ordered-resources) use the same asynchronous signature as reads. They wait for their predecessor on the named resource. The last call per resource is a completion obligation. Run `dotnet run -c Release --project Experiments/Dialogue -- --trace` from the repository root to see the difference. Use `serial` to require predecessor success. The runtime waits for admitted sibling operations to settle on failure. A token request alone cannot terminate an uncooperative provider. A null delegate fails immediately even on a dormant path. Callback results must meet the runtime value limits. Null tasks and invalid results raise `InvalidDataException`.

Run `sh Experiments/ClrInterop/run.sh` to exercise loopback HTTP, or `python3 Experiments/ClrChecks/check.py` for the offline contract checks. The [data host](../Data/README.md) retains its separate ReadText protocol. The [type bridge](../Types/) is a separate experiment.

## Tools and limits

`check PROJECT --json` returns `success` and `diagnostics`. Each diagnostic has a code, a message and a location when a source span exists. Check and build exit 1 on invalid input. Rebuild into a fresh directory so consumers of an earlier build keep a matched pair of DLLs.

In `monadsharp.library.v1` each export includes a graph. IDs are local to that export and begin at 1. Parameter nodes come first and use zero-based literal indices. Inputs are ordered value operands. A signed guard selects the nonzero or zero path. After edges name required predecessors. Select takes a condition and two alternatives. File locations are root-relative, with zero-based UTF-16 offsets and one-based line and column numbers. Call sites are ordered from the outermost call inward.

Up to 64 exports, 32 parameters per function, 256 expanded slots per export including parameters, 1,024 expanded bindings and 128 helper calls per path are supported. The root can declare up to 16 CLR callbacks. Recursion, arbitrary CLR member lookup, writes and overloads are unsupported. This prototype emits assemblies for .NET 10. It does not generate a PDB or implement source stepping from a C# process.

```sh
dotnet run -c Release --project Experiments/Library -- test
python3 Experiments/LibraryChecks/check.py
dotnet run -c Release --project Experiments/Types
```

## What consumers can learn before they call

Projects exporting a grouped callback emit `monadsharp.library.v2` in api.json and `monad.computation.v2` through the plan command. The import carries the symbolic receiver in `resource` and its exclusive group set in `groups`. An export's `access` entries associate each grouped slot with its groups and its distinct ordering predecessors. The graph node at the same ID carries the argument slots, guards and source locations. Completion requires all `roots`. Actual instance identities belong to each invocation and never appear in the compiled graph.

The generated C# method expects the provider's typed ResourceMethod bindings. Its XML documentation includes parameter claims even without a source summary. [Try the compiled cursor example](../ResourcePilot/README.md) or [inspect the behavior](../Computation/Resources.md). Every callback on a receiver must use the same provider scope. Two receiver roles in one invocation must bind different scopes, since the compiler may already have planned them as independent. A claim protects the callback, including asynchronous cleanup. To exclude competitors across multiple operations, the host must protect the whole sequence.
