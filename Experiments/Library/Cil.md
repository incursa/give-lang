# Persisted CIL exports

For a pure byte-to-integer computation with two loops, see [Compile two array loops together](../ArrayFusionChecks/README.md).

`Cil.Emit` verifies each library graph before creating a .NET 10 DLL. The public
static methods preserve parameter names and use `int`, `string`, `byte[]` and
`string[]`. Reference the DLL and its matching `Monad.Runtime.dll` from C#.
The public type names `System.Object` through the `System.Runtime` reference
contract so C# can compile against it without adding a private CoreLib reference.
Total integer computations can use [direct stack IL](Cil.Integer.cs).
The verifier checks the full graph and every callback first. This legacy
library profile uses wrapping arithmetic. The compiler follows all
[completion dependencies](../Computation/Boundaries.md#reading-the-common-plan).
The reachable computation may use parameters, constants, copies, addition,
subtraction, multiplication and signed less-than without calls or serial
prerequisites. A division on either possible arm still requires a getter
frame. A division with no path to a root cannot force that choice. In a straight-line
export with no guards or selections, each demanded shared calculation is
stored in a method local. Even a chain of diamonds stays linear in the
number of slots, up to the existing 256-slot limit. An unused calculation
emits no instructions. The [checked numeric profile](../NumericHost/) has
its own lowering and proof rules.

A selection branches on nonzero and evaluates one arm. Compact expressions
up to 32 reachable slots and 64 expanded result occurrences request aggressive
inlining. A larger total integer expression can still use stack IL. The
[branch analysis](Cil.IntegerRegions.cs) visits consumers before producers.
Ordinary operands and selection predicates keep the region of their consumer.
Each alternative gets a distinct region. A producer with consumers in two
regions gets one private method. Its inputs start in that method's region.
The first demand stores its result in an invocation-local value type.
Undemanded branches make no calls.

The remaining calculations have one owner. Repeated uses inside that region
share a local. A definition survives a join only when it reaches both arms.
Constants and parameters can load at each operand. Thus the wide path uses
code proportional to the graph's slots and edges, even when the result tree
would have exponentially many occurrences. A graph with many crossing values
can require many helpers. The [tests](CilTests.IntegerRegions.cs) cover the
256-slot limit, including 253 shared producers, with a bound over the combined
entry and helper IL.

[Map rules](Cil.Map.cs) in standalone maps, pipelines and segments use
locals for shared straight-line calculations up to the 256-slot model limit.
Only compact rules request aggressive inlining. Rules with guards or selections
and standalone search rules require at most 32 slots and 64 expanded occurrences.
Map rules reject serial barriers. Division and remainder require a pipeline
with explicit arithmetic or a segment rule.

Tail selections can return directly from each arm. A selection between
zero and one uses a comparison against zero, treating negative integers
as true. The inlining hint leaves the decision to the JIT. Use [N-Queens](../../Benchmarks/Queens/)
to inspect the generated machine code separately from timing.

Other synchronous exports use a private value type per export.

Every synchronous path validates the full public signature in declaration
order. Arrays are copied at both boundaries. Even an unused pure callback
must be supplied, and unreachable text arguments still undergo validation.
A read or ordered import retains the async calling convention. A getter
frame contains only reachable slots, initialized separately on each call. Typed getters cache successful values for this call only. They check
signed guards before forcing serial prerequisites. A skipped prerequisite counts
as settled and its value is discarded. A failed prerequisite throws. Select
forces its condition and exactly one operand. The public call is synchronous
and needs no graph interpreter. Eligible operands can use the task pool. The verifier bounds the frame and
dependency depth to 256 slots. Computed values may stay live until return.

## Standalone Console and numeric applications

The [Console emitter](Cil.Console.cs) loads unconditional arguments and
constants directly when they have no prerequisites. A value with a single
demand needs no cache. Repeated demands, including captures in loops, still
share results within an invocation. Checked integer arithmetic widens the
operands and tests for division by zero and overflow in the emitted method.
The caller receives the usual status, so a handler can recover from a fault.

For a Console CIL application, keep `GiveConsole.dll`, its runtime configuration
and the matching `Monad.Runtime.dll` together. A numeric C# caller can reference
`GiveNumeric.dll` directly. The [compiled row host](../NumericHost/Program.cs)
uses that reference and the signedness flags generated from the numeric ABI.
Neither application needs the checked engine, source files or saved plan at
run time.

The [SDK publisher](../OfflineKit/sdk_aot.py) checks the selected CIL file and
its digest before linking a closed Console entry point or a numeric
`int main(int)`. Native AOT requires the .NET 10 targeting and native runtime
packs and the platform linker. The resulting `api.json` retains the CIL digest
and identifies the native executable by its own digest. The
[numeric publisher](../NumericHost/publish.py) checks both images named by
the joint CIL and Wasm API and stages only the requested deployment. A failed
check or link leaves the destination unpublished.

Run the [standalone checks](../NumericHost/CompiledChecks.cs) from the repository
root after building `Experiments/Library` in Release. Append `-- --aot` to the
second command to link and run three applications with the installed SDK.
The two numeric programs check pricing and arithmetic faults. The Console
program checks prompts, output and fault handling.

```sh
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll test
dotnet run --file Experiments/NumericHost/CompiledChecks.cs
python3 -IB Experiments/NumericHost/publish_paths.py
```

## Inspect the emitted method

Run these commands after building the library compiler in Release mode.

```sh
mkdir -p tmp
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
dotnet "$cli" inspect Benchmarks/Cpu/Rules/Cpu.msproj.json > tmp/cpu-inspect.json
python3 -B Experiments/PlanViewer/build.py tmp/cpu-inspect.json -o tmp/cpu.html
```

In the [offline viewer](../PlanViewer/), choose `Pair` to see a getter frame
for pure callbacks and an adaptive CPU pair. Choose `Sum` to see a direct
integer expression with an inlining request. The compiler uses the [same
selection](Cil.Lowering.cs) for inspection and for emission.

- `exports[].cil.strategy` identifies `integer-stack`, `integer-regions`,
  `getter-frame`, `async-sequence` or `async-frame`. The `reason` explains the choice.
  When present, `blockingSlot` identifies a constraint such as a callback,
  a serial prerequisite or a division. For `integer-regions`, `sharedSlots`
  identifies the calculations with a private method and cache cell.
  Compare all [existing projects](../../Benchmarks/LoweringAudit/) or run
  the [boundary cases](../../Benchmarks/CilLimits/).
- `inlineHint` describes the method's aggressive inlining flag. Whether the
  JIT inlines a particular call requires native code inspection. The
  `cpu.strategy` field describes [scheduling](#scheduling-pure-synchronous-pairs).
  An inline CPU site can still use a getter frame.
- `slots` counts the complete verified graph. `expandedOccurrences` counts
  the result tree along value inputs, counting repeated edges and both
  alternatives. The compiler computes this exact decimal string in one
  pass over the graph. It can far exceed the number of emitted instructions.
- `unreachable` lists slots with no path from any result or completion root.
  This includes all value, guard, order and serial dependencies in the
  reachability calculation. The calculation keeps both arms of each choice.
  A run may demand fewer slots. The public argument and callback boundary
  still applies to every caller.

These optional inspection fields leave the source-independent plan and the
published API schema unchanged. They describe the ordinary scalar method.
Specialized stream entry points have separate bindings.

## Loop optimization at first use

A loop can process a large input in a single method call. On .NET 10 the
JIT can switch a running loop to optimized code while a helper called for
every element still runs in startup code. Give uses the structure of the
lowered loop to request full optimization for this work at first use.

* The [batch emitter](Cil.Batch.cs) marks row scans, encoding, decoding,
  the optional streaming loop, reduction and its per-item combine function.
* The [array emitter](Cil.Arrays.cs) marks an inline reduction with a
  vector path or the [extracted range methods](Cil.ArrayRanges.cs) when
  scheduling is available. Hardware and scalar fallback checks still run.
* The [byte transform emitter](Cil.ByteTransform.cs) marks both workers
  for a neighborhood chain admitted by the bounded fusion planner.
  Large unfused bodies retain normal tiering. For indexed reductions
  the fixed counting and mapping worker gets the same hint. The table
  builder gets it only when the emitted body fits in 512 IL bytes.
  This limit bounds the amount of user arithmetic selected for early
  optimization. It has no effect on which expressions are accepted.

The [shared emitter](Cil.cs) sets the CLR method flag
`AggressiveOptimization`. Entry wrappers, scheduling, I/O and ordinary
library methods keep the runtime defaults. No Give annotation, compiler
switch or application-wide runtime override is required. The package stays
the same. The emitted assembly and its identifier can change.

This trades some first-use compilation time for faster initial traversal.
[.NET skips the initial tier](https://learn.microsoft.com/en-us/dotnet/api/system.runtime.compilerservices.methodimploptions?view=net-10.0)
for marked methods, so they also forgo dynamic profile-guided optimization.
Check short calls, full inputs and sustained use separately.
[Method flag checks](KernelFlags.fsx) run with the batch and array suites.
They inspect the emitted assemblies directly and leave timing out of
correctness assertions.

## Exports with CLR reads and ordered effects

The [sequence analysis](Cil.AsyncAnalysis.cs) can prove that all active
providers and potentially failing operations form one dependency chain.
It checks every assignment to the reachable predicates, including impossible
assignments. Each assignment starts at the result and completion roots.
A predecessor is required before a guard, an `After` edge only after the
guard succeeds. A selection uses one arm. An active calculation must be
required on that path. Parameters and literal values may be loaded on use.
For each callback, division and remainder the analysis checks that the
prior such operation must have settled successfully before it can start.

An `async-sequence` with reason `sequential-int32` gets a [typed struct](Cil.AsyncSequence.cs)
per invocation. [Its driver](../Runtime/AsyncSequence.cs) awaits one provider
at a time, even on cancellation, and resumes at that occurrence. Shared
values remain available across suspensions. Every delegate must be bound,
even when no request will demand it. The token, order, trace, fault and
completion contracts apply on both paths.

At entry, after checking the required bindings, the generated method reads
the ambient callback trace once. Its [unobserved body](../SequenceTraceChecks/)
omits observer arguments, import names and slot numbers at the call sites.
A provider that changes the ambient trace can affect a nested invocation.
The current invocation keeps its original selection. Consecutive operations
with the same signed guard list share a test. A following unconditional
selection on that same single guard can reuse the chosen branch when its
skipped operand is already available or literal. In the `guard-runs` layout
this saves only slot 1 across suspension in [Quote](../../Benchmarks/MatchedNext/Service/Quote.msf).
The prior layout also saved slot 2. A successfully completed callback needs
no resume marker. Held calls still settle inside a provider boundary before
resuming the sequence, preserving CLR context and cancellation behavior.

For two distinct, unguarded unary integer reads followed by one supported
integer operation, the compiler can select [async-independent](Cil.AsyncIndependent.cs).
The entire graph must consist of these reads, one or two integer arguments
and the sole result. The [runtime](../Runtime/AsyncIndependent.cs) shares
immutable metadata across calls and joins both admitted reads before returning
or propagating their failures. It keeps separate provider contexts and
the restoration points around admission, error collection and result
publication. [Balance](../../Benchmarks/MatchedMore/Flows.msf) is an example.

The [closed provider API](../ProviderContractChecks/) can additionally
generate a companion for a verified pure implementation. A changed graph
or binding keeps the ordinary export. A traced or cancellable call to the
companion uses that export with the same verified provider. The [performance
record](../../GIVE_SCORECARD.md#compiler-and-runtime-overhead) distinguishes
code removed by the compiler from decisions made at invocation.

The following cases keep the `async-frame` scheduler. Inspect
`blockingSlot` for the first condition that prevented a proof.

| Reason | Why the general scheduler remains |
| --- | --- |
| `independent-admissions` | Two providers or faults can be independent. See the earlier `async.independentSlot`. The scheduler joins all admitted work. |
| `conditional-demand` | A slot can be active yet undemanded. Its declared guards alone cannot decide when to run it. |
| `grouped-resource` | Receiver identity, group claims and joins need runtime binding. |
| `async-non-integer`, `mixed-pure-callback`, `async-operation` | The typed sequence accepts only the supported integer operations and asynchronous imports. These checks include dormant slots. |
| `async-analysis-budget`, `async-guard-budget` | The product of truth assignments and live slots plus their operand, guard and prerequisite costs exceeds 65,536, or more than 1,024 live guards would be emitted. The original plan remains valid. |

In `cil.async`, the graph counts include both possible arms. `joinSites`
counts binary operands, multi-input prerequisite joins, nonempty grouped
predecessor sets, and one possible join for multiple roots. `sharedInputs`
counts distinct producers with repeated value edges. `completionRoots`
excludes the result. The frame reports argument and slot array lengths
and an upper bound on memo cells. The sequence reports saved argument
and value slots, provider fields and resume sites. These are structural
counts. A specific call can skip providers, fail early or suspend. Inspect
a [trace](../ClrTrace/) to see its actual callbacks.

The [frame emitter](Cil.Async.cs) emits a nested type with a static initializer for each such export. The CLR creates that export’s [operation plan](../Runtime/AsyncFrame.cs) on first use. It holds the static operations, dependency indices and callback positions. Every invocation receives a separate argument array, token, trace and memo table. Only demanded slots allocate memo cells. Concurrent continuations share the winning cell for that slot. A binary operation requests both inputs before awaiting them. A choice requests its condition first, then just the chosen input. Guards run before serial prerequisites. A skipped slot contributes no value. Read callbacks must return their task promptly so another ready read can start.

The public signature uses the System.Runtime reference contract for delegates, tasks and the token. The implementation binds the supplied delegates directly. No source parsing, endpoint discovery or global provider registry occurs at execution. An async frame allocates tasks, delegates and boxed values. Use the [async benchmark](../AsyncBench/README.md) to measure frame and task costs separately from the [synchronous benchmark](../ClrBench/README.md).

## Reproducibility

For the same ordered exports, emitted instructions, assembly identity, runtime
references and toolchain, repeated builds produce identical DLL bytes.
`ManagedPEBuilder` sets the COFF timestamp to zero. The emitter uses `PEReader`
to locate the module ID in the GUID heap, clears that field, hashes the complete
image with SHA-256 and writes the GUID from `BlobContentId.FromHash`. This runs
before publication and assumes an unsigned PE. Revisit the sequence before
adding signing, debug directories or embedded symbols. A changed instruction
changes the module ID. Comments and source locations can change separately in
the documentation and API description. The ID provides no authenticity check.

Run these checks from the repository root with two fresh output paths.

```sh
dotnet run -c Release --project Experiments/Library -- test
cli=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
project=Experiments/Interop/Shipping/Shipping.msproj.json
out=$(mktemp -d)
dotnet "$cli" build "$project" "$out/first"
dotnet "$cli" build "$project" "$out/second"
cmp "$out/first/Shipping.dll" "$out/second/Shipping.dll"
sh Experiments/Interop/run.sh
```

The compiler builds a [computation plan](../../Compiler/LibraryPlanning.cs) after expanding each library export. Async emission uses its predecessor links and completion roots. The generated library carries the runtime instructions, so a C# caller needs the generated assembly and Monad.Runtime.dll. It can run without the JSON document, compiler or Monad.Computation.dll. The [independent runner](../PlanRunner/README.md) exercises the JSON path separately.

## Scheduling pure synchronous pairs

The [CIL decision](Cil.Cpu.cs) is made after graph verification. The generated API describes each export's strategy, reason and, where applicable, operand IDs. The current experiment considers a single binary built-in at the result. Both operand closures must contain a potentially costly operation. Shared immutable parameters are allowed. Overlapping computed slots, selection, signed guards, serial prerequisites, reads and ordered callbacks disqualify this optimization.

Each eligible typed frame implements a constrained generic interface. The [runtime](../Runtime/CpuExecution.cs) samples both sides inline and updates the estimated shorter duration halfway toward each successful observation. The initial estimate is shared per generated site across inputs and callers. At 75 microseconds or above, with a spare worker, it copies the frame for the right operand and uses the .NET task pool. The caller evaluates the left. Inline calls avoid capturing a closure. Pure callbacks must support concurrent use and must terminate. A scheduled right sibling can run even if the left fails. Both settle before the left exception wins. A pure callback that blocks on this same pool may still starve it.

Use `using var limit = Monad.Runtime.CpuExecution.Limit(1);` for the single-worker path. A shared limit of N allows up to N−1 extra helpers across related invocations. It does not constrain unrelated callers, independent limit scopes or host-internal threads. Nested synchronous pairs run inline. Synchronous CPU work has no preemptive cancellation. Use `using var trace = Monad.Runtime.CpuExecution.Trace();` and inspect `trace.Snapshot()` after one invocation. Rebuild the DLL with its matching runtime. See [the benchmark](../../Benchmarks/Cpu/) for controls.

## Numeric contracts and short-circuit comparisons

Give keeps the ordered checks in the plan. For example, these two serial
bodies have different first failures when `n` is zero.

```give
serial int Checked(int n) requires(n > 0) { var v = 7 / n; return v; }
serial int Late(int n) { var v = 7 / n; return Require(n > 0, v); }
```

`Checked` fails its contract. `Late` tries the division first. Removing an
ordering dependency in the general case could change either result.

The [numeric scheduler](NumericTarget.EntryGate.cs) can recognize one
entry prerequisite on a pure result. The check must have the form
`Require(p, p)` with a flag predicate. The only ordering edges must point
to that check alone, with no value or guard consumer. Both CIL and Wasm
demand the original check first after input validation, including when
the outcome is known but evaluating the predicate could fail. Only the
private schedule drops duplicate demands for the completed check.
[Regression cases](../PipelineChecks/EntryGateChecks.cs) cover faults,
sharing, unused branches and competing prerequisites.

When a previous conditional use requires a particular value of a direct
input, the scheduler can compare that value against a later guard to
[prove the uses mutually exclusive](NumericTarget.Exclusions.cs).
The comparison can place the constant on either side. Operand evaluation
keeps its original order.

In emitted CIL, [membership tests](NumericTarget.Membership.cs) can
combine a tree of four to sixteen distinct equalities on one immutable
signed input and literals from 0 through 63. A full-width range check
prevents a negative value or an input such as 67 from matching 3.
Intermediate results must be private to that tree. An intervening call,
a shared intermediate or a potentially failing operation keeps the
original evaluation. The matcher accepts different associations and
either order of each literal/input pair. It runs after allocation, so
declared local indices can still differ. The Wasm backend keeps its own
emission strategy.

The [five-family comparison](../../Benchmarks/NativePortfolio/Slot34.md)
tested two further changes for variable divisors and consecutive range
checks. They remain deferred. The existing rule for a verified small
numerator and a **constant** positive divisor remains enabled.
