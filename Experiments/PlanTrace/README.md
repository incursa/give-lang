# Inspect one callback trace

Match the static plan and source locations from a build to one observed invocation. The inspector uses the Python 3 standard library. It reads only the three named JSON files and executes no plan or provider.

From the repository root, run `sh Experiments/PlanTrace/run.sh` with the .NET 10 SDK for the full regression. To inspect just the [two cursors](../ResourcePilot/Rules/Cursors.msf), run

```sh
mkdir -p tmp
dotnet build -c Release Experiments/ResourcePilot
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan \
  Experiments/ResourcePilot/Rules/Cursors.msproj.json > tmp/cursors.plan.json
dotnet Experiments/ResourcePilot/bin/Release/net10.0/ResourcePilot.dll --trace 2> tmp/cursors.trace.json
python3 Experiments/PlanTrace/inspect_trace.py tmp/cursors.plan.json \
  Experiments/ResourcePilot/obj/Release/net10.0/MonadSharp/ResourcePilot.csproj/compiled/api.json \
  tmp/cursors.trace.json AdvanceBoth
```

The host holds both moves until both have entered. Look for two starts before either completion. The snapshot starts only after both moves succeed. Rows follow plan slot order. The event numbers show actual order. Either move can finish first.

To inspect a [Dialogue](../Dialogue/README.md) capture, use `python3 Experiments/PlanTrace/inspect_trace.py plan.json api.json trace.json Meet`. The host prints the conversation on standard output and the value-free trace on standard error. The default export is Meet.

## What the checker establishes

- Plan and API schema versions must agree. In v1 a resource has a single `previous` link. Legacy API files without roots and access remain readable. A v2 document includes at least one grouped operation. It can also include ungrouped exports.
- For each export the checker derives the resource chain or per-group predecessor sets from the declared imports and expanded graph. It compares the resulting activities and roots to the plan and checks the matching API evidence, including every grouped access. A joint predecessor reached through two groups counts once.
- Only an absent guarded call may have skipped. Its ordering obligations pass through to the next observed action. The [guarded control](Guarded.msf) skips a joint snapshot, then moves just the left cursor. That last move must still wait for both earlier moves. The regression uses the actual compiled plan with synthetic events for this case.
- A successful trace must include demanded root callbacks and earlier unguarded operations on their resource paths. Failure or EOF may prevent a suffix from starting. Observed successors always need successful predecessors. Independent operations can still depend on data.

Exit 0 means the observations are consistent, including a valid EOF or failed run. Exit 1 means invalid input, mismatched evidence or an observed violation. Missing events cannot explain why a branch skipped. The trace contains no artifact digest or physical scope identity, so the inspector cannot prove build identity, full dataflow coverage, source location accuracy or exclusion across invocations. Normal output contains identifiers, state and coordinates without callback values.
