# Ordered effects in generated libraries

From the repository root with the .NET 10 SDK and a POSIX shell, run

```sh
sh Experiments/OrderChecks/run.sh
```

The script builds the CLI and a two-file library, then runs an independent C# caller against only the emitted OrderProbe.dll and Monad.Runtime.dll. The script prints a fresh directory under `tmp` containing the DLLs, API description, diagnostics and build artifacts. The namespace, signatures and callback arguments in [Program.cs](Program.cs) are checked by the C# compiler.

## Why a resource matters

The [project](Orders.msproj.json) assigns Ask, Give and Merge to the same ordered resource, `terminal`. Audit uses `ledger`. Fetch is an ordinary read. In [Split](Orders.msf) a first terminal operation, a ledger operation and the read producing the result can all start. The second terminal operation must wait for the first. In Serial, the explicit serial scope orders all four. The two examples use identical providers.

Each provider reports its own admission before receiving an externally controlled reply. The test asserts its prerequisites inside the provider. The driver waits for all members of a parallel group before releasing any of them. Ten-second deadlines catch deadlocks. Assertions use ordering and completion state without measuring wall-clock latency.

## 28 callback schedules and contract checks

* **Hidden dependencies.** An unused call to [Maybe](Helpers.msf) must still consume its predicate if it could issue an ordered callback. An unselected branch must skip that callback. A disabled occurrence cannot hide an earlier pending or failed effect, even when it ends the chain.
* **Demand.** An ordinary discarded read stays dormant. A demanded read can overlap the independent ordered chains. An immediate result failure still drains required work. A shared occurrence produces one reply or one root error even if it feeds multiple operands.
* **Ordering.** A failed terminal step suppresses its successors on that resource. A failed serial step also suppresses following work on other resources. A two-input operation waits for both arguments. The test completes them in reverse order, then repeats with a fault.
* **Lifetime.** Two overlapping calls use identical resource names. Canceling one must preserve its provider's cleanup, prevent later calls in that chain and leave the other invocation free to complete. A pre-canceled call starts no providers.
* **Expansion.** Sixty-four identical, discarded effects in nested helpers must each run once and await their predecessor.
* **Contracts.** The consumer derives chains from the compiler graph in `api.json` and fixture resource identities. It compares all 11 exports with `plan.json`, including input order, guards, explicit serial dependencies, previous-resource links and completion roots. An ordered result appears in the roots once. A 200-character resource identifier is accepted. Eleven malformed declarations must each fail CLI validation and emission without creating the requested output.

These tests cover in-process asynchronous callbacks under controlled schedules. The application still owns any coordination between separate invocations that use the same physical terminal or ledger. A successful callback is the provider's acknowledgment. It gives no guarantee about external persistence or retries.
