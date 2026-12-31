# Compile a bounded search from a plan

The [prefix search model](../Computation/PrefixSearchPlan.cs) describes a search
over fixed-length strings of bytes. Its two rules operate on integers.
The [emitter](Cil.Search.cs) generates the extension loop, pair enumeration,
short circuit, decisions, recursion and checked counts as CIL. The
[runtime](../Runtime/PrefixExecution.cs) supplies buffers, a bounded frontier,
a Map join and the final checked reduction. No C# compiler runs on the plan.

## Try it

From the repository root with .NET 10, choose a fresh output directory.

```sh
mkdir -p tmp
dotnet build Experiments/Library -c Release
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
dotnet "$cli" search-plan Benchmarks/Queens/Rules/Queens.msproj.json Attacks Decide > tmp/search.json
dotnet "$cli" build-search tmp/search.json tmp/search-out
dotnet "$cli" test
```

Only the first CLI operation needs a source project. The second consumes
the document alone and publishes PrefixSearch.dll, Monad.Runtime.dll and
api.json with input and assembly digests. Deploy the two DLLs with a .NET 10
consumer. For example, a caller can run the [Queens](../../Benchmarks/Queens/)
plan with two workers.

```csharp
var result = Monad.Generated.PrefixSearch.Run(12, 12, 3, 2, default);
Console.WriteLine(result.Solutions); // 14200
```

The arguments are alphabet size (1–256), maximum depth (1–32), split depth
(1–32), worker cap (1–256 including the caller) and a cancellation token.
The report counts solutions, attempted extensions, actual pair comparisons,
rejected extensions, prefixes dispatched and distinct participating Map threads.
Thread participation alone cannot prove concurrent execution.

## Author a plan independently

Use `new PrefixSearchPlan(pair, decide).Write()` or emit the equivalent
UTF-8 JSON. See [the permutation example](PrefixTests.cs) for a second problem
with no source frontend. The outer object has exactly two fields. Its
`schema` is `monad.prefix-search.v1`. Its `rules` is an explicit
[computation document](../Computation/PlanDocument.cs) exporting Pair
then Decide. Use the normal plan writer for all fields, including defaults.
Whitespace and object key order are immaterial to semantics. The API input
digest covers exact file bytes. The reader caps input at 1 MiB.

Both rules have a single result and use only pure int parameters, constants,
Copy, Add, Sub, Mul, Less and Select. Arithmetic wraps at 32 bits. Nonzero
means true. No imports or completion edges are supported. The CIL backend
limits each rule to 32 slots and 64 expanded result occurrences to bound
duplication of shared expressions. Unsupported input fails before publication.

For each valid prefix, append each symbol from zero through alphabet minus
one. Scan the resulting prefix in increasing i, then j, for all i < j.
Call `Pair(symbol[i], symbol[j], j - i)` and stop at the first nonzero
result. Call `Decide(found, length, depth, split)` once, with found normalized
to zero or one. The decision is authoritative even for a match.

| Result | Action |
|---|---|
| 0 | Reject this extension |
| 1 | Count one solution and stop this branch |
| 2 | Save an isolated copy for the parallel frontier at exactly split, before maximum depth |
| 3 | Descend locally, provided maximum depth has not been reached |

Other actions and illegal descent or queue requests fail the invocation.
A split beyond maximum depth is valid when the rule never requests a queue.
Root traversal completes before the frontier runs. The default maps fixed
prefixes. An optional [redistribution policy](../PrefixChecks/) can hand
off children up to two levels deeper when the team has spare capacity.
The compiled visitor calls Offer before descending. On success it skips
that local descent and a worker visits an isolated copy. Each subtree owns its
scratch buffer. The frontier is capped at 65,536 copies. Cancellation is
cooperative at traversal entries and during Map. A failure or cancellation
does not publish partial counts. The depth limit bounds stack use, while
the amount of search work can still grow exponentially.

This is a reusable search pattern with fixed mechanics. General source-level
loops, arbitrary recursion, effectful rules and arbitrary-depth work stealing are outside this contract.
