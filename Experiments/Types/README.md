# Checked records and bounded lists in a CIL library

From the repository root with .NET 10 and the Compiler, Runtime and Library projects, run

```sh
dotnet run -c Release --project Experiments/Types
dotnet run -c Release --no-build --project Experiments/Types -- --lower
```

The first command prints two verified graphs, emits and loads a CLR assembly in memory, invokes both methods and runs the rejection and boundary tests. A batch pays one setup fee plus the same fee per item. Three labels at 125 cents cost 500 cents. Four bytes at two cents cost ten cents. Prices use wrapping signed 32-bit arithmetic.

The second command prints the primitive library source. To try other inputs, append a domain file, a facade file and one or more export names after `--lower`. Domain binding and list errors point to the input files. Later compiler diagnostics point to the generated `Primitive.msf`. Use the standard Library build command to persist the sample in a fresh directory.

```sh
mkdir -p tmp
work=$(mktemp -d tmp/types.XXXXXX)
dotnet run -c Release --no-build --project Experiments/Types -- --lower > "$work/Primitive.msf"
echo '{"assembly":"BatchPrices","type":"Demo.Pricing","sources":["Primitive.msf"],"exports":["ParcelCents","TransferCents"]}' > "$work/Batch.msproj.json"
dotnet run -c Release --project Experiments/Library -- build "$work/Batch.msproj.json" "$work/out"
```

## What the example checks

[Pricing.msf](Pricing.msf) declares four nominal scalars over `int`. The shared binder checks all helpers, including unused ones. Swapping `OrderId` and `CustomerId` fails before erasure. `Charge` asks for a `Billable` shape. The binder selects `Units` and `Price` by name and exact type, in that order, even though the record stores price first. Duplicate names in either declaration fail. The call site fixes the requested shape, so there is no search for a matching overload.

[Batch.msf](Batch.msf) provides two public entry points. The local extension recognizes two parameter spellings. `Size` requires a direct list parameter. The ordinary library backend validates array inputs, including all strings, at the CLR boundary.

| Facade parameter | Specialization | CLR parameter | Maximum |
| --- | --- | --- | --- |
| `List<text>` | `lines`, `Count` | `string[]` | 65,536 elements and 1,048,576 total UTF-16 units |
| `List<byte>` | `bytes`, `ByteCount` | `byte[]` | 1,048,576 bytes |

Each example graph contains four parameters, a count, a multiplication and an addition. Neither ID participates in the arithmetic. [Checks.cs](Checks.cs) also derives an order ID using division by zero. The ordinary method returns 500 because the shape omits that field. Making `Price` serial retains its success dependencies and the emitted method throws. These are specific execution tests for the pure library model.

## Integration limits

- The domain accepts typed integer and nominal scalars, flat record construction and field views, copies, scalar returns, arithmetic, calls and `par` or `serial` regions. It reserves `main` for a binder-only entry. Only plain integer domain signatures can be exported or called from the facade. The facade can also use primitive library operations. Lists have no type variables or nesting.
- A declaration admits 1–64 fields. Every field of a shape parameter becomes an integer parameter, including unused fields. The library accepts at most 32 flattened parameters per function and 256 nodes per export. A valid 33-field shape can therefore fail when used by a helper.
- [TypeBridge.cs](TypeBridge.cs) renders bound steps and passes the combined source to `DataCompiler.AnalyzeLibrary` and `DataVerifier.VerifyLibrary`. The graph retains generated spans. Lowered files and CLR signatures expose primitives, so C# callers can still swap integer arguments. Keep the checked inputs as the source of truth.
- Production integration needs shared syntax for list types, a library entry in the nominal binder, source spans across erasure and a decision about nominal public wrappers. This experiment adds no syntax to the shared compiler.
