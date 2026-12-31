# Platform lease and idempotency study

Run from the Give checkout root with the .NET 10 SDK. Only projects in this
checkout are needed. The host compiles [Lease.gv](Lease.gv) on startup and
round-trips the scalar plan before running the checks.

```sh
d=Experiments/PlatformStudy
dotnet build "$d" -c Release -m:2 --artifacts-path "$PWD/$d/obj/artifacts"
dotnet "$d/obj/artifacts/bin/PlatformStudy/release/PlatformStudy.dll"
```

## What the checks show

[Reference.csv](Reference.csv) contains the first recorded case in each of 21
categories from the prior Incursa study's 4,320 factory transitions. The
reference was `src/Incursa.Platform.InMemory/InMemorySystemLeaseFactory.cs` at
Platform revision `21d9588916c9a276e23aa5949d37626f495ac136`. For each operation
the cases cover absence and both owner matches before, at and after expiry.
[The checks](Program.cs) compare all four output fields in proof-guided and
fully checked modes. This is fixture replay. Platform is never loaded.

| Operation | Factory behavior reproduced |
| --- | --- |
| 0 Acquire | Deny any live row. At or after expiry replace it and increment its fence. Start absent rows at 1. |
| 1 Renew | Only the matching owner can renew. Set expiry from now and increment the fence. At or after expiry delete the matching row and report failure. |
| 2 Release | Delete a matching row even after expiry. Acceptance records removal because the factory method returns void. |

[LeaseStore](LeaseStore.cs) accepts an explicit owner and clock sample in ticks.
Each ordinal resource key has one slot with a shared Give runtime `ResourceScope`.
The claim covers reading the immutable row, comparing owners, running Give,
and publishing the replacement or deletion. An exception before publication
leaves the original row intact. Slots survive deletion to keep queued callers
on the same scope, so memory grows with the number of distinct keys.

Two independent evaluations of one expired snapshot grant **2/2**. With the
first publication paused, 127 more callers queue on that key. An extra waiter
cancels and a different key completes before the gate opens. Exactly **1/128**
wins and everyone observes the same owner, expiry and fence. The test uses a
gate and queue counts, with a timeout only to detect a hang.

## Idempotency

[Idempotency.gv](Idempotency.gv) models the four states and three commands in
`tests/Incursa.Platform.TestUtilities/InMemoryIdempotencyStore.cs` at the same
revision. This is the test utility's contract. [Idempotency.cs](Idempotency.cs)
compares every transition in both execution modes and rejects out-of-range states
and commands. The host supplies valid keys, ordinal case-insensitive lookup and
conditional update. If another caller changed the state, it retries the pure
decision against the new state.

Of 64 simultaneous attempts, one starts on a missing key, one starts after
failure and none starts after completion. The reference accepts a subsequent
failure for the same key, allowing another start. That last case deliberately
demonstrates the cost of having no attempt identity. A production provider
would need a durable conditional transition tied to the active attempt.

## Absent and damaged receipts

Run the [competing writers and recovery checks](DisputedReceipts.cs) from the checkout root.

```sh
dotnet run -c Release --project Experiments/PlatformStudy -- disputed-receipts
```

A missing intermediate receipt stops the next publication. A writer that staged its decision before discovering the gap must also stop. Restoring the same valid history lets readers and writers recover the original state. The store compares a staged receipt with the bytes of the decision before attempting to publish it. A damaged candidate can be discarded and the same request retried. A lost acknowledgement after the commit has different behavior. An identical retry reads the existing result, and an altered request with that ID is rejected.

These checks assume a local store with cooperating writers and immutable installed receipts. They exercise damage at explicit interruption points. They do not guarantee atomicity against unrelated processes modifying files during installation, storage hardware failures or distributed consensus.

## Limits and provider work

- This models factory transitions within one store. It omits handle timers,
  loss notifications and context. Use fresh owner tokens per acquisition.
  Reusing a token lets an old handle act as the new owner. Removal resets the
  fence history. The host exposes the row only for inspection in tests.
- Give requires nonnegative time and positive acquire/renew durations. These
  study constraints narrow the factory inputs. Arithmetic uses checked signed
  64-bit ticks, without calendar range checks. Caller samples may age in a queue.
- For a database, use authoritative server time and enforce one atomic
  conditional write or transaction per key, including concurrent creation.
  Review the PostgreSQL application SQL and SQL Server lease procedures for
  timestamp precision, row retention and renewal rules. Specify a persistent
  fencing sequence if downstream writers require monotonic tokens, and have
  those writers reject older tokens. Test with independent connections.
- Retrying after a lost reply can change the answer or advance a fence twice.
  Store a unique request ID, request fingerprint and original outcome in the
  same transaction as the change. Replay matching retries and reject a reused
  ID with different inputs. Test a lost commit acknowledgement and concurrent
  retries. The original lease fixture has no durable receipts or cross-process exclusion.

## Attempt identity, retry and explicit publication

[The fenced example](Fenced.gv) is a separate, stricter contract for an operation with a retriable result. It keeps the original late-failure behavior above as a negative control. Run from the repository root with .NET 10 and a local volume that supports hard links.

```sh
mkdir -p tmp
ledger=$(mktemp -d "$PWD/tmp/receipts.XXXXXX")
d=Experiments/PlatformStudy
dotnet run -c Release --project "$d" -- receipts "$ledger" < "$d/requests.jsonl"
dotnet run -c Release --no-build --project "$d" -- receipts "$ledger" < "$d/requests.jsonl"
python3 -B "$d/restart.py"
```

Both launches return receipt sequences 1, 2, 3, 4, 5, 5, 6. Only receipt 5 publishes `report-42`. The response for that receipt is replayed when the caller sends the same finish command again. A repeated response is not a second publication. Each key has its own attempt counter, version and receipt sequence. A rejection consumes a receipt number without changing the version.

| Command | Preconditions in Give | Accepted change |
| --- | --- | --- |
| Start | Matching version, missing or failed job, zero incoming attempt | Enter running, increment the version and allocate a fresh attempt |
| Finish | Matching version and running attempt | Enter completed, increment version and publish the supplied output |
| Fail | Matching version and running attempt | Enter failed, increment version and allow a new start |

A delayed writer with a current version but a retired attempt cannot finish a job. A delayed failure cannot reopen a completed job. [The host](FencedStore.cs) binds the actual state to the checked plan. A retry with the same ordinal key, request ID and input returns its original decision even when newer receipts exist. Reusing an ID with changed input fails. Only Finish accepts an output, limited to 4 KiB of UTF-8.

The host takes a per-key `ResourceScope`, reads the committed suffix, evaluates Give and flushes a staging file. One hard-link operation installs the file at the next sequence number. The host checks cancellation immediately before the link. A losing writer reloads the winner's receipt and retries the pure decision. A cancelled or failed stage does not publish. After the link, reply loss cannot undo the commit. The final name contains the complete command, policy pin and decision. That decision selects the publication. There is no separate external side effect. Cold readers validate every decision again with all dynamic checks enabled. A changed policy pin, malformed receipt or gap in the observed history fails replay.

The first implementation used `File.Move(pending, target, overwrite: false)`. A four-process run on the test Mac returned two accepted grants for sequence 1 and left only 59 receipts after 64 unique commands. A single-process queue did not expose this error. [The cross-process regression](restart.py) now checks all 64 decisions, exactly one grant, four matching finish retries and the number of actual publications. The normal [controlled checks](FencedChecks.cs) also pause a writer before the link, cancel active and queued requests, inject I/O and lost-acknowledgement failures and corrupt stored decisions. [Independent JS](fenced.cjs) checks 84 transitions, dormant overflow, demanded overflow and contract rejection.

Use a trusted, append-only local directory. This study retains receipts and in-memory indexes for the lifetime of the job. It has no compaction or cross-key transaction. Only macOS arm64 has been exercised here. Hosts with no atomic link support fail publication. The tests cover process restart and competing local writers. They do not establish power-loss durability, filesystem integrity, network storage semantics, distributed exclusion or exactly-once delivery to another system.
