# Pinned monthly billing example

This study uses the [existing Gregorian translation](../CalendarShift/Gregorian.gv)
to calculate a subscription deadline. It assumes a monthly cycle starting
at the supplied UTC tick, followed by three full grace days. This is an
example policy. The calendar calculation comes from the
[Incursa.Types duration study](../CalendarShift/README.md).

Run the focused offline replay from the Give root using Python 3.10+ and
the .NET 10 SDK with v22 module support.

```sh
python3 -B Experiments/IncursaCompatibility/Pinned/check.py
```

## Dependency chain

| Source | Direct import | Result |
| --- | --- | --- |
| [Gregorian](../CalendarShift/Gregorian.gv) | None | Shift by calendar months, clamping the day to the target month. |
| [Cycles](Cycles.gv) | Incursa.Gregorian | Return the final covered tick just before renewal. |
| [Statements](Statements.gv) | Billing.Cycles | Add three days and reject a result outside the UTC calendar. |
| [Client](Client.gv) | Billing.Statements | Expose only Subscriptions.main. |

For example, opening at tick 0 gives a final grace tick of
`29375999999999`. Opening at `3155350464000000000` gives
`3155378975999999999`. One tick later fails with Contract.

The [driver](check.py) packs both dependent libraries with explicit
`--module FILE SHA256` arguments. Each v22 document must name exactly one
direct import with the digest of that file. Packing Statements supplies
both Cycles and Gregorian. Scalar linking takes Statements as the
positional root and the other two as explicit dependencies. The retained
package receives all three in reverse order and selects only the client.

[The source comparison](BillingCheck.cs) binds the same source snapshots
in memory with CreateWithImports and LinkWithImports. It reads no packed
module files. Its scalar bytes must match CLI link output, including a
check that the plan stayed scalar. The source-only retained package must
likewise match the retained package built with the three pins.

## What the replay verifies

- A caller importing Statements cannot call LastCoveredTick or Shift.
  Explicitly importing Gregorian permits Shift but still hides FirstDay.
  The package also refuses to expose Shift as an application entry.
- A temporary copy changes only the private CheckMonth body to reject
  targets before March 0001. All three module digests must change, with
  unchanged exported declarations and unchanged dependent sources. Both
  execution paths reject a missing leaf, a wrong digest, a stale Cycles
  import and a stale Statements import.
- The original [C# calendar oracle](../CalendarShift/Oracle.cs) computes
  the renewal. The test applies the grace rule with DateTimeOffset. The
  4,810 pinned rows cover a complete 400-year cycle of month ends and ten
  boundary inputs. Six range failures map to Contract. The deliberate
  private change adds failures at ticks 0 and 1. The source and corpus
  digests are in the driver.
- The harness stages RequestHost and removes the compiler build output and
  packed modules. It replays the rebuilt and original scalar plans and
  retained packages in checked and prepared modes. Each response must have
  the exact value or failure, no host calls and no publication.

This covers the local .NET interpreters, UTC ticks and the stated policy.
The example has no clock, provider bindings or persistent billing state.
