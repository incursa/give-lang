# Offline scheduling gate

This provisional experiment checks event order in the compiled Apps CLI. It requires Python 3.9 or later, .NET 10 and the integrated trip, trip-serial and slow-quote samples. It reuses the adjacent Apps suite's CLI and scratch-file helpers. It does not call a live service or run a browser.

```sh
bash Experiments/SpecAttest/Scheduling/run.sh --self-test
dotnet build Experiments/Apps/Apps.csproj -c Release
mkdir -p tmp
bash Experiments/SpecAttest/Scheduling/run.sh "$PWD/Experiments/Apps/bin/Release/net10.0/Apps.dll" > tmp/scheduling.evidence.json
```

The self-test runs ten checks with hand-built traces and local records. It needs neither the compiler nor the samples. The full gate requires **exit 0 and 35/35 passed**. It runs six builds, 23 modeled executions and six invalid commands. Exit 1 indicates a failed or unavailable probe. Invalid runner usage exits 2. An absent snapshot is incomplete. Progress goes to stderr and a single JSON snapshot goes to stdout.

## Observable behavior

| Draft rule | What the gate checks |
| --- | --- |
| REQ-MSH-SCHED-0001 | Independent trip reads reach peaks of 1, 2 and 3 at the matching limits and 3 at the default or 256. All totals are 550. A zero-delay read and dependent write can finish while the only delayed slot is occupied. |
| REQ-MSH-SCHED-0002 | Serial trip waits for each price at every limit. Flight failure blocks the total in both programs. In the default form hotel and car still run, even at limit 1. |
| REQ-MSH-SCHED-0003 | At limit 1 the retail decision releases the queued supplier with no start or stop request. At limit 2 an active supplier receives a stop request. An ignored stop followed by failure preserves the published 48 and makes overall success false. Bulk requires the supplier and returns 90 at ten units or blocks on supplier failure. |
| REQ-MSH-SCHED-0004 | Each compiled manifest resolves provider and cancellation policy. Scratch controls change just the supplier declaration to explicit false or omitted provider. Both still read and drain the supplier on a retail order. |
| REQ-MSH-SCHED-0005 | Reject 0, −1, 257, a fractional value, a missing value and a repeated option with exit 1 and no execution report. |

The checker joins events to the package graph, accounts for every terminal node and counts outstanding delayed reads from start through observed settlement. The only pre-admission cancellation here has error `unused before start`. A stop request alone does not establish settlement. These probes use synthetic timers without custom callbacks. They do not infer arbitrary provider lifetimes from the trace.

To keep runs short, the runner divides positive sample delays by 12 in disposable copies under ignored `tmp/` and preserves at least one millisecond. The oracle never compares durations. It assumes delayed providers remain pending through the initial admissions and the supplier remains active through the faster retail decision. Each subprocess has a 45-second hang guard. The snapshot includes hashes of the source, original and exercised sample manifests, host assemblies, package descriptors and checker.

## Local evidence

The six files in `records/` link five revision-1 draft rules to reciprocal planned verifications. For optional offline validation with SpecAttest Standard 0.1.0-rc.1, copy the files into `examples/monadsharp/` of a disposable validator tree with the edition's model, schemas and artifact ID policy. Set `tool` to SpecTrace.Tool.dll and `root` to that tree.

```sh
for profile in core traceable auditable; do
  dotnet --roll-forward Major "$tool" validate --root "$root" --profile "$profile" || exit 1
done
dotnet --roll-forward Major "$tool" validate-evidence --root "$root" --evidence-path "$PWD/tmp/scheduling.evidence.json"
```

A failed snapshot can be structurally valid. Use the runner exit code for the gate decision. No records are imported or published.
