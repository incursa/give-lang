# Plan optimizer experiment

This .NET 10 executable doubles as a library. Its sole project reference is
[Monad.Computation](../../Experiments/Computation/Plan.cs). It accepts compiler
and independently generated plans. Analysis calls no providers and leaves the
graph, its slot IDs and its observable roots intact.

Run from the repository root.

```sh
dotnet build -c Release -m:2 --artifacts-path tmp/artifacts Benchmarks/Optimizer/Optimizer.csproj
opt=tmp/artifacts/bin/Optimizer/release/Optimizer.dll
dotnet "$opt" test
DOTNET_PROCESSOR_COUNT=2 DOTNET_TieredCompilation=0 dotnet "$opt" measure > tmp/sweep.json
```

## Analyze a plan

Use an existing v1 or v2 PlanDocument, for example an export from the Library
`plan` command. All durations in the following example are hypothetical.

```sh
echo '{"workers":2,"forkNs":2500,"costNs":{"host.Mix":14000000,"Add":3}}' > tmp/profile.json
dotnet "$opt" analyze tmp/plan.json tmp/profile.json
```

Call `Monad.Optimization.Optimizer.Analyze(plan, profile)` from .NET. In the
CLI JSON, look up `exports[].name`, then `report.alternatives[].decisions[].id`
to join an occurrence back to the same revision of a compiler graph or trace.
The envelope schema is `monad.optimization.v1`.

* `workers` defaults to 2 (1–256). `forkNs` defaults to 2500 as an illustrative
  threshold. Set it to the measured incremental dispatch and join cost for the
  actual execution strategy. Generated CIL has its own eligibility and grain policy.
* Prices resolve in order from `slotNs` (single export, e.g. `{"3":5000}`),
  `costNs` (operation name), `defaultApplyNs` (all pure applies) and finally
  `defaultNs` (1 per apply, zero for structural slots). The fallback produces
  structural estimates. Only explicitly priced pure applies may fork.
* Each alternative assigns signed predicate IDs on demand. Shared predicates
  agree, constants resolve immediately and tests stop at the first false guard.
  Unknown predicates are independent booleans. Correlations between distinct
  computed predicates can make some paths infeasible. `complete:false` means
  additional paths remain after 16 traces. Avoid extrapolating from this prefix.
* `workNs` sums unique active costs, including any host latency in the profile.
  `spanNs` is ideal elapsed time with unlimited capacity under deferred demand
  and successful completion. Neither quantity includes queue delay or failure.
  `criticalPath` is one causal chain, including zero-time gates. Releasing
  earlier input slots after a gate can make IDs decrease along this chain.
  A skipped slot settles its resource predecessors before skipping its body.
  `unused` slots were never requested. Their timestamps are null.
* The model demands all roots together. It joins ordered predecessors before
  testing guards, then waits for After before requesting inputs. Select requests
  its predicate and then just the chosen input. An already demanded input can
  progress independently. Group claims across separate invocations are host-owned.
* Among pure applies ready at exactly the same ideal timestamp, keep the
  largest local and suggest up to `workers - 1` forks. A profitable pair
  requires `min(left, right) > forkNs`. The remaining work stays inline.
  The reason field distinguishes cost, host effects, worker budget and missing
  peers. These are local suggestions. Real readiness, occupied workers, nesting,
  cancellation and admission remain scheduler decisions. Equal-start grouping
  can miss opportunities with staggered arrivals and batching.
* `fuseInto` suggests inlining a cheap pure producer into its sole unary pure
  consumer. Both must be unguarded and free of explicit gates. The use count
  includes all arms, predicates, roots and After edges. A backend could share
  one dispatch and shorten the intermediate lifetime while preserving errors,
  ownership and debugging at both slots. This tool performs no code rewrite.

## Reproduce the checks

`test` covers fanout, repeated operands, nested choices, deferred inputs,
ordered skips, shared groups, a 256-slot chain, price validation and a bounded
path explosion. It compares 100 deterministic generated data DAGs with a
separate longest-path recurrence.

For structural integration with the [Task Bench generator](../TaskBench/run.py),
run the following with Python 3.10+ after building the optimizer.

```sh
python3 Benchmarks/TaskBench/run.py --check
python3 Benchmarks/Optimizer/check_shapes.py "$opt" tmp/taskbench > tmp/shapes.json
```

The second command checks hashes against the generator's evidence. It validates
every finish time, critical path and count of fork hints against independent
level calculations. The graph shapes come from
[StanfordLegion/task-bench](https://github.com/StanfordLegion/task-bench/tree/36aa7770655213789a1e46104397a42d0b0bbba8)
([Apache-2.0](https://github.com/StanfordLegion/task-bench/blob/36aa7770655213789a1e46104397a42d0b0bbba8/LICENSE.txt)).
No upstream code or data is bundled here. The 5000 ns operation cost is a
controlled input for graph checks. Use the generator's native harness for
measurements of upstream kernels.

## Track A, synthetic host controls

`measure` uses an original C# implementation of the agreed xorshift32 pair.
The analysis fixture describes two opaque callbacks and wrapping addition.
The host implements both loops, checks each lane against GF(2) jump-ahead
reference values and checks the wrapped sum on every repetition. No MonadSharp
source, generated CIL, automatic task creation or production scheduler participates.
There is no Track B whole-application result here.

* `inline` runs two separate scalar calls. `fork` creates one Task.Run per pair,
  computes the other lane locally and joins. `interleaved` advances two states
  in one serial loop. There are no canceled tasks or skipped kernels.
* Each size warms all paths. Separate batches estimate one scalar cost as half
  the inline pair and measure the interleaved control. The dispatch estimate
  is the median of five zero-round fork-minus-inline differences, clamped at
  zero. The predictor sees opaque spin costs. Its fork hint is evaluated against
  separate calls and the output also reports whether a fork beats both controls.
* Nine batches per variant rotate run order. Times include output checks and
  exclude analysis. Medians and raw ns per pair accompany allocation bytes per
  batch across the managed process. The two-lane design bounds application
  concurrency. DOTNET_PROCESSOR_COUNT influences the runtime and does not pin
  CPUs. Treat tiny measurements and close wins under contention as exploratory.

To measure fresh processes including startup with the shared harness, run

```sh
export DOTNET_TieredCompilation=0
for mode in inline interleaved fork; do
  python3 Benchmarks/Harness/run.py --name xorshift32 --track A --variant "csharp-$mode" \
    --source 9b6188d-r19-16 --input synthetic-pair-8M --workers 2 --artifact "$opt" \
    --expect-json '{"rounds":8000000,"pair":2918781402,"reps":5}' --metrics-key metrics \
    --version-cmd 'dotnet --version' --warmup 1 --repeat 5 --units 5 --unit pairs \
    --out "tmp/$mode.json" -- dotnet "$opt" kernel "$mode" 8000000 5
done
```

## Compiler implications

The [Tapir paper](https://c.wsmoses.com/papers/tapir.pdf) shows the advantage
of exposing fork/join structure to ordinary middle-end passes before lowering
to runtime calls. Here the stable plan retains dependencies long enough to
analyze costs separately, but omits loop bodies, alias proofs and layout.
[OpenCilk Cilkscale](https://www.opencilk.org/doc/reference/cilkscale/) separates
work and span from a scheduling-burden model. This analyzer computes an ideal
span and a local cost threshold only. It does not compute Cilkscale's burdened
span or predict a complete finite-worker schedule.

A useful next pass would profile by revision, slot, backend and input size,
including skew, capacity and join cost. Fit on training inputs and verify
against held-out inputs. Keep a single-thread alternative with fused loops.
The [LLVM vectorizers](https://llvm.org/docs/Vectorizers.html) distinguish
loop widening and packing independent scalar operations. Each xorshift state
has a recurrence, while the two lanes are independent. Interleaving gives the
CPU a chance to overlap instructions. A timing win alone cannot establish SIMD.
Inspect generated code before claiming vectorization.

Expose typed loops and batched kernels before extracting callbacks. Require
explicit determinism, failure and ownership contracts before sharing repeated
calls or recycling storage. Preserve signed demand and per-slot failure attribution
even after fusion. The current plan has at most 256 occurrences and lacks dynamic
task creation, cross-invocation occupancy and input-size distributions. These
limits matter for recursive work, queue pressure and memory-bound pipelines.
