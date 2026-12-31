# Offline choice conformance

Run from the repository root with Bash and the .NET 10 SDK. Pass an absolute path to a built CLI with its runtime files beside it.

```sh
dotnet build -c Release
cli="$PWD/bin/Release/net10.0/Monad.dll"
bash Experiments/SpecAttest/Choice/run.sh "$cli" --self-test
mkdir -p tmp
bash Experiments/SpecAttest/Choice/run.sh "$cli" > tmp/choice.evidence.json
```

The self-test checks a scalar CLI result and the oracle's response to synthetic partial traces and graph mutations. It emits no conformance evidence. The full command builds the runner in an isolated directory under ignored `tmp/`, executes temporary programs and removes the directory on exit. The runner invokes the CLI via `dotnet` with a 15-second limit per command. It has no Manager or network dependency.

Exit 0 in full mode requires 32/32 cases. Expect exit 1 and failed observations on a compiler without choice support. A missing snapshot indicates an incomplete run. Status lines go to stderr. The JSON on stdout contains case identities, command outcomes and hashes of the source, CLI, runner and adjacent compiler when present.

## Independent oracle

For ordinary calls, hold `main/second` with `pause FILE main/second`, then test separate drained and fault-injected runs. No resumption API is assumed. A paused **Run** omits the held occurrence from its trace. A full **run** response also includes matchesSource and expected. The checks compare every observed value, attempt, failure and world entry against the literal expectations in Cases.csx.

| Number | Held remote read | Drained remote read | Injected remote failure |
| --- | --- | --- | --- |
| 1, 9 | result 1 | result 1, read 0, validation skipped | result 1, read failure only |
| 10, 11 | no result | read 0, validation fails | no result, read failure only, validation blocked |

A serial caller must wait even for number 1. Separately, an arm can return a value despite another selected operation failing. The failed operation prevents a later serial write. Faulting a dormant write must produce no attempt or failure for that write.

The draft specification and reciprocal verification records are in `records/`. The seven rules additionally probe signed limits, forwarded values in both arms, nonzero and failed conditions, arm privacy, and Flow v1 select layout with and without an enclosing guard. The three invalid JSON cases require a visibility diagnostic naming the offending reference. The pre-feature parser's unknown-operation error is insufficient.

For optional SpecAttest 0.1.0-rc.1 validation, copy the eight records into `examples/monadsharp/` in an isolated Standard validator tree and supply the emitted snapshot separately to `validate-evidence`. A structurally valid snapshot may contain failing observations. No import or publication is performed.
