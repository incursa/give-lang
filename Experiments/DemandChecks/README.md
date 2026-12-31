# Demand policy checks

From the repository root with .NET 10, run

```sh
dotnet run -c Release --project Experiments/DemandChecks
```

The suite compiles inline source through the public data compiler and runs each graph with controlled providers. A choice read holds the predicate open. The test can then distinguish starting a supplier from merely producing the right final value.

| When the choice discards the work | Deferred (default) | Prefetch | Eager |
| --- | --- | --- | --- |
| Pending read hoisted above the choice | Never starts | Starts, receives stop, acknowledges it | Starts and drains, even on late failure |
| Invalid conversion hoisted above the choice | Skipped | Skipped | Fails while preserving the selected result |
| Read or conversion inside the rejected arm | Skipped | Skipped | Skipped |
| Completely unused read feeding an invalid conversion | Skipped | Skipped | Both run, failure survives publication |

Each explicit policy has 17 cases. Eight vary operation, placement and selection. Four combine both completion orders of two required reads with both choices, sharing a supplier across conditional and unconditional consumers. Five cover unused work, two serial helper outcomes and two serial guard outcomes. One further case omits the policy to check the default.

The 52 cases use provider gates and observed events to establish ordering. The discarded Prefetch supplier acknowledges cancellation only after the test sees its token signaled and checks that the scope remains open. Each fixture uses one provider per resource name. A 15-second watchdog detects stalls. These checks cover specific .NET executions, with no claim of exhaustive scheduling, browser parity or real network timing.
