# Cache expiry with 64-bit ticks

[HealthPilot](../HealthPilot/README.md) represents each cache lifetime with a signed 32-bit integer. Its longest policy is 2,147,483,647 ticks, or 214.7483647 seconds. This experiment checks a five-minute policy at 100 ns precision using the existing typed callback ABI. It builds the original HealthPilot rules and the new rules into two DLLs and calls them from C#. No external health assembly, network, clock service or live probe is required.

## Run

Use the .NET 10 SDK and a POSIX shell from the repository root.

```sh
sh Experiments/WideTime/run.sh
sh Experiments/WideTime/run.sh 2999999999 3000000000
sh Experiments/WideTime/run.sh 3000000000 3000000000
sh Experiments/WideTime/run.sh -1 0
sh Experiments/WideTime/run.sh --check
sh Experiments/WideTime/run.sh --bench
sh Experiments/WideTime/run.sh --plan
```

The positional inputs are elapsed ticks and lifetime ticks for a present, healthy entry. The three examples print `hit`, `refresh` and `hit`. Invalid tick text or a negative lifetime exits with status 1. The default example uses a fixed stored timestamp and three simulated observation times. The script writes build logs to stderr, restores from a local empty feed and removes its temporary build directory.

## Where the computation lives

[Cache.msf](Rules/Cache.msf) retains the original presence check and status selection. Healthy (2) and degraded (1) have distinct policies. All other status codes use the unhealthy policy. The rule calls `CompareTicks(elapsed, limit)` through a [pure binary import](Rules/WideTime.msproj.json) and uses the sign of its integer result. Only a negative result keeps the entry. Equality expires it. A clock rollback yields negative elapsed time, preserving HealthPilot behavior even at a zero lifetime.

[TickAdapter.cs](TickAdapter.cs) owns the representation. The typed host accepts `TimeSpan`, validates all three lifetimes once and stores their invariant decimal strings. Elapsed time spans −9,223,372,036,854,775,808 through 9,223,372,036,854,775,807 ticks. Lifetimes span zero through the positive maximum. The callback parses canonical signed decimal integers and calls `TimeSpan.Compare` directly. Subtraction could overflow for opposite extremes. Floating-point units could lose a tick above 2⁵³. A date-only day number is a separate quantity and cannot express this precision.

The generated export still accepts ordinary text. Its entry checks reject null, malformed UTF-16 and excessive length on every argument. Numeric parsing happens only for a present entry and its selected limit. Thus a raw call can ignore well-formed but nonnumeric text in an unused slot. The typed host prevents invalid policy settings at construction. Callers must supply a trusted pure comparator.

## Evidence and cost

[Checks.cs](Checks.cs) compares the wide decisions with signed numeric ordering and, wherever all limits fit, the compiled [original rules](../HealthPilot/Rules/Health.msproj.json) with the original adapter's elapsed-time saturation. Cases cover unknown status codes, 215 seconds, five minutes, a day, adjacent ticks above 2⁵³, signed extremes, callback demand and malformed decimal, Unicode and overflow inputs. Seed 20261212 adds 10,000 decisions. This isolates policy evaluation. The original cache's concurrency, storage and probe logic remain outside the trial.

[Costs.cs](Costs.cs) compares direct C#, the original compiled integer rule on its supported range, and the new compiled rule with preformatted or freshly formatted elapsed time. Each row uses the same 16 present-entry fixtures within its domain. The benchmark validates each outcome, warms up for 4,096 calls, rotates seven batches of 65,536 calls and checks hit counts. It reports median batch means for elapsed nanoseconds and managed bytes allocated on the calling thread. Policy construction, compilation and input setup are excluded. Formatting can allocate a new string per call. Preformatted inputs still pay for validation, callback dispatch and parsing. These timings describe a local workload and cannot isolate delegate overhead.

## A native signed 64-bit path

Use `--plan` to inspect the current computation. The comparison appears as a pure `host.CompareTicks` activity under the presence guard. Its two inputs are text and its result is an integer. There is no resource predecessor. A native implementation would need the following changes.

1. Add an explicit signed 64-bit type to the compiler's [kind catalog](../../Compiler/TextPlan.cs), signatures, binding, callback declarations and verifier. Specify literal range, explicit narrowing, overflow and signed comparison. Keep elapsed time and nonnegative lifetime distinct at the policy boundary.
2. Give [DataNode](../../Compiler/DataGraph.cs) and [Activity](../Computation/Plan.cs) a lossless wide constant representation. The existing nullable integer literal also carries parameter indices. Keep indices, guards and slot IDs narrow. A versioned decimal-string constant payload would avoid JavaScript number rounding. The plan already has a string type tag. The producer and executor must agree on signed comparison and validate its operands.
3. Carry typed values through result slots, selection, callback arguments and the generated ABI using CLR `long` and signed CIL comparisons. A portable Wasm executor would need `i64`, signed comparison and a matching JavaScript BigInt boundary. Existing guard, demand and ordering rules can stay intact.
4. Replay the same adjacent-tick tests through every backend. Keep old 32-bit signatures and serialized plans readable. Measure the native variant against both text paths before deciding whether to move the representation into the language.
