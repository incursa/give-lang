# Analyzing libraries and linking application entries

A math library can answer which arguments a result might use before anyone supplies an application or an event loop. An endpoint additionally needs authority to access particular host operations. A new request needs fresh values and completion state. Those decisions have different lifetimes.

Run the independent model checks with .NET 10 from the repository root.

```sh
dotnet build Experiments/BoundaryChecks -c Release -m:2
dotnet Experiments/BoundaryChecks/bin/Release/net10.0/BoundaryChecks.dll
```

## Open analysis

[EntryRegistry](../Computation/EntryRegistry.cs) takes an immutable array of `NamedPlan` definitions created with `Plan.Create`. A qualified name such as `Math.First` identifies one definition within this registry snapshot. The same short name in a different namespace is independent. A new revision gets a new registry.

```csharp
var registry = new EntryRegistry(definitions);
var library = registry.Analyze("Math.First");
var entries = registry.Link(["Api.Route0", "Api.Route1"], bindings);
var root = entries["Api.Route0"].Entry;
```

The registry verifies definitions and signatures, resolves pure `call.Math.First` applications and computes each summary once. `Dependencies` contains shared transitive definition summaries. The original Plan keeps each call occurrence distinct. `Requirements` includes all transitive `host.*` declarations, even unused ones, for preflight. A library may leave a declared provider unbound until link. It must supply all referenced Plan definitions. A pure call cannot hide an ordered operation or a read.

`Slots` is a conservative set of one-based local IDs reachable from the result and all ordered completion roots. Analysis follows guards, After, Previous, grouped predecessors and both possible Select arms. At a pure call it follows only the operands identified by the callee's zero-based `RequiredArguments`. In the test, a second argument comes from a read. The read must have an approved binding at link time, but the library ignores that argument and no request executes the read. An analysis summary neither executes arithmetic nor promises that a pure calculation cannot fail.

## Application link and invocation

[HostBoundary](../Computation/HostBoundary.cs) checks names, ordered input types, result types, effects, resource names and exact group sets. Every ordered receiver needs a host scope identity. The same receiver must resolve to one scope, and different receivers cannot alias one scope. Grouped and ungrouped uses cannot mix. Each linked root receives only its own required bindings, even when the application provides a larger catalog.

The scope is a symbolic host assertion. The host must ensure it identifies the real state and enforce [shared access rules](../Computation/Resources.md). Ungrouped order alone applies within a single invocation. A shared event loop controls admission without adding value edges between requests. One invocation's failure does not settle another request's graph.

[Program.cs](Program.cs) constructs 100 endpoint Plans, 100 private helper Plans and two shared math Plans. Every endpoint has exactly its own helper and the two shared summaries. All use one counter binding. A small test-only host drains one queue using fresh cells per call. One checked overflow occurs before the counter update. The next 100 requests and a repeated request succeed, ending at 20,014. Adversarial checks include name collisions, recursion, undeclared operations, effect substitution, invalid resource aliases, missing dormant bindings and an effect hidden behind a pure call.

## Scope

This is an opt-in, compiler-independent Plan vocabulary. It supports int, long, text, lines and bytes, int constants and predicates, Copy, integer Add, Sub, Mul, Div, Mod and Less, pure definition calls and declared host operations. Registry names are ordinal dotted ASCII identifiers up to 200 characters. Limits are 256 slots per Plan, 1,024 requirements per summary and 1,024 bindings per link. The registry can assemble more definitions than a single PlanDocument export list. No wire format changed.

The executable covers a sequential queue and the straight-line integer subset used by the requests. It does not establish concurrent exclusion, provider honesty, async cleanup, backend support for the call convention or general application execution.
