# Two independent integer reads

Run on a pristine reference and a candidate using their own prebuilt Release library CLIs. Install this same test directory in both isolated trees. Use fresh output directories. From each research root, build the CLI with a local restore source and run the corresponding command.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/Library -c Release -m:2 -nr:false --source "$LOCAL_FEED" -p:NuGetAudit=false
# Reference
sh Experiments/ServiceParity/Dual/check.sh "$BEFORE" async-frame
# Candidate
sh Experiments/ServiceParity/Dual/check.sh "$AFTER" async-independent
cmp "$BEFORE/results.txt" "$AFTER/results.txt"
```

Require both process exit codes to be zero before accepting a match. The script preserves the inspected plans, emitted assemblies and API digests. The consumer checks each selected lowering and pins the loaded binaries to the API files. Compare `planSha256` in each corresponding pair of `flows.json` and `reads.json`. The test project uses a separate artifacts path and a private build symbol to keep the parent Quote consumer independent.

## Operation and observation checks

Balance uses the actual MatchedMore export. Forward and Opposite use different keys and a single import, with operand order either matching or reversing the slot order. Two observers await each invocation. Tests hold provider tasks, check admission before release and check for premature completion while a sibling remains held. Both release orders and competing failures are exercised. Distinct faults must follow operand order, including two occurrences of the same exception object. Trace checks require admission order and a start and settlement per occurrence. They allow independent settlements to race. Two identical requests also share one delegate across slots and settle under overlapping trace scopes.

The arithmetic controls use the CLR library's integer rules, including wrapping multiplication, zero divisors and widened division and remainder at the signed minimum. The task status, exception identity, cancellation token and callback trace checks describe this CLR boundary. The checks use local delegates without external I/O.

## CLR restoration checks

The final eight lines beginning with `CLR` isolate a runtime observation. Restoring the first provider's execution context triggers an `AsyncLocal` notification that writes a different offset. The original frame restores 4 before the next read. An optional second notification cancels the invocation on that restoration and prevents admission of the second read. These cases cover completed and suspended first reads, with tracing off and on. Exit code 2 reports a mismatch here. These bounded examples do not establish portable scheduling guarantees, universal equivalence or metered cost.

Four additional .NET checks run before the first asynchronous yield, with inline completion enabled. Both reads are pending when a caller in a different execution context releases one. Three `AsyncLocal` notifications form a chain. The last one observes the value written by the first notification and cancels the invocation if that value has been restored to zero. The reference observes cancellation before the second release, drains the remaining read and reports the caller's cancellation token. The checks exercise both release orders with tracing on and off.

These checks add no rows to the 184 observations. A mismatch writes the observed state to stderr and contributes to exit code 2. Compare the exit codes even when the result files match.
