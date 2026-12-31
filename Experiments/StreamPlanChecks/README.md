# Ordered stream body checks

Run from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/StreamPlanChecks
```

[StreamPlan.Create](../Computation/StreamPlan.cs) recognizes a single invocation
that a host may opt into repeating. The checks load [a project](Rules/Encode.msproj.json),
compile [its typed source](Rules/Encode.msf) with `DataCompiler.AnalyzeLibrary`,
and call `LibraryPlanning.Create`. The computation library itself has no compiler
or runtime dependency.

| Role | Encode slot | Required behavior |
| --- | ---: | --- |
| Input | 1 | Single bytes argument |
| Project | 2 | Pure bytes projection from the input |
| Decide | 3 | Ordered integer decision from the projection |
| Tag | 6 | Select complementary integer literals 0 and 1 |
| Transform | 7 | Pure bytes operation on the input guarded by positive Tag |
| Payload | 8 | Select transformed bytes for nonzero Tag, otherwise the projection |
| Commit | 9 | Ordered integer result from Tag and Payload on a separate resource |

The decision uses integer truth. With `Invert` set, a nonzero decision produces
tag zero. Both literal polarities are tested. A direct producer can hoist the
constants and use different operation names. The recognizer walks backward
from the result, checks all nine distinct roles including both literals, and
retains the original plan and its one-based IDs.

The tests exercise a document round trip, reject a compiled serial variant,
and mutate both compiled and source-free plans. Only candidates accepted by
`Plan.Create` count toward the stream rejection total. Unsupported bodies throw
`InvalidDataException` and remain available for ordinary execution.

These checks establish the declared shape. The host must bind the four
`host.*` operations, ensure declared purity and distinct resource instances,
bound in-flight data, handle failures and preserve each ordered stage across
items. No provider executes during recognition.

[Parity.cs](Parity.cs) runs one scalar generated method per item, one generated stream over all items, and a separately authored plan using different names, reordered literals and the opposite decision polarity. It checks payload and tag order, total work, the final receipt, invalid provider names, missing operations, mismatched resources and shared owner identity. The checks also reject collisions with the two generated method names. The [source-free binding](../StreamExecution/StreamBinding.cs) depends only on the model and runtime assemblies.
