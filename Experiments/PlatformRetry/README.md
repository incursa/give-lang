# Retry a fenced report in memory

Run from the Give root with .NET 10.

```sh
export DOTNET_PROCESSOR_COUNT=2
out=$(mktemp -d)
mkdir "$out/offline"
dotnet build Experiments/PlatformRetry -c Release -m:2 -nr:false \
    --source "$out/offline" --artifacts-path "$out" -p:NuGetAudit=false
dotnet "$out/bin/PlatformRetry/release/PlatformRetry.dll"
```

[Reports.Submit](Reports.gv) receives a row count and formats the report.
[Recovery.Resend](Recovery.gv) already has the output and can recover a
lost reply. Both call [Delivery.Finish](Delivery.gv) in one package. Only
the two callers are exported. The host reloads the package and the original
[Fenced.gv](../PlatformStudy/Fenced.gv) scalar plan from their serialized bytes and checks
both round trips. It runs the same cases with the checked and prepared
schedulers and grants exactly two ordered callbacks on one journal.

## Receipt and conflict rules

A job and request ID form the exact key. Both are ordinal strings, stored
separately. A replay must also match the command, original version, attempt
and output. The read cursor is the number of receipts for the job, including
rejections. The cursor can change during a retry. The command cannot.

- Zero means another writer changed the cursor. Give reads again and retries
  up to three writes total. Exhaustion returns zero without consuming the key.
- A positive receipt means acceptance. A negative receipt means rejection.
  Both settle the request. Only an accepted Finish publishes its output.
- [The journal](Journal.cs) replaces the immutable job snapshot under a
  lock. The output on a committed receipt is the publication. A caller can
  receive that receipt many times.

[The checks](Program.cs) interleave a competing rejection and a retired
attempt between read and write. They also queue two callers ahead of either
write. Both return receipt 2, one after a conflict, with one published
report. The watchdog detects hangs. Further cases cover cancellation before
dispatch and commit, read and staging failures, a lost acknowledgement,
oversized UTF-8 output, changed input, case, Unicode spelling and delimiter
collisions. The fixture has no file ledger, durability or external delivery.

## Compiler observation

On stage 27, changing the Sequence declaration to
`read long Sequence(string job);` produced GV4003 when Reports called
Finish. A retained helper containing a read cannot cross that call boundary.
Both hooks here use the same ordered receiver. The claim covers each
callback individually, so the conditional write still has to check its cursor.
