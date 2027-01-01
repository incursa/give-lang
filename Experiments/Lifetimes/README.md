# Import lifetime experiment

Run from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/Lifetimes/Lifetimes.csproj
```

The process exits successfully only if all assertions pass, including reproduction of the unsafe control. The same gated child produces two orders.

| Permission used for the in-memory action | Required trace |
| --- | --- |
| Returned task alone (deliberate violation) | value 7 → action → child |
| Successful drain | value 7 → child → action |

## Contract under test

`ScopedImport.Start` supplies a provider with a `TryRegister(Func<Task>)` delegate. Each accepted registration reserves one slot under a lock before invoking the factory outside the lock. A synchronous factory throw faults that slot. Admission returns true even if the child fails.

The adapter closes admission under the same lock when it observes the provider task terminate or captures an invocation throw. This lock orders racing admissions against close. The raw task can finish before the adapter observes it. By the time `Invocation.Value` is observable, close has occurred. A rejected registration returns false without invoking its factory.

- `Value` mirrors the provider's integer or failure. A child fault leaves an available value intact.
- `Drain` settles after the provider and **every** admitted child terminate. Only successful settlement permits the modeled dependent action. The tests compare fault identities without relying on completion order.
- Gates force the event order, including close while a factory is still returning its task. The watchdog fails a hung run and never grants permission.

This is an isolated test of cooperating providers. They must register work before it starts and represent its full lifetime, including cleanup. Escaped callbacks, untracked work and nonterminating providers defeat that assumption. The experiment supplies no foreign-code safety guarantee, language syntax, executable lowering, resource ordering or v0 permissions.

## Concurrent admission and terminal outcomes

Run the same checks with one logical processor after the Release build.

```sh
DOTNET_PROCESSOR_COUNT=1 dotnet Experiments/Lifetimes/bin/Release/net10.0/Lifetimes.dll
```

Two factory calls remain in progress across close. Each registers a nested task before close and tries again after close. The four admitted tasks take turns finishing last. A separate run faults all four and checks the exact causes. The outer-only control releases the action while a nested child is still pending.

A shared gate also starts four registration attempts and provider completion together. Either side can win the lock for each attempt. An accepted factory must run once and contribute its own fault. A rejected factory must never run. An earlier, gated child keeps drain pending until all admission decisions are checked. The printed summary is independent of who wins.

The matrix gives a provider and two children each of three terminal states in all six orders of opening their gates. It checks the following [Task.WhenAll rules](https://learn.microsoft.com/en-us/dotnet/api/system.threading.tasks.task.whenall?view=net-10.0) against the adapter.

| Outcomes after all three finish | Drain | Cases | Action |
| --- | --- | ---: | --- |
| All succeeded | Successful | 6 | Released |
| At least one canceled and none faulted | Canceled | 42 | Blocked |
| At least one faulted, including mixtures with cancellation | Faulted with every fault | 114 | Blocked |

The nonfaulted control incorrectly permits a canceled drain. In this adapter, a factory throwing `OperationCanceledException` synchronously contributes a fault. Supplying a canceled task contributes cancellation. This distinction documents the experiment's exception mapping. v0 has no cancellation policy. The 162 cases cover gate orders and terminal states for this topology only. They do not enumerate scheduler interleavings.
