# Recover a dispatch after a process dies

Run from the repository root with the .NET 10 SDK.

```sh
sh Experiments/RecoveryPilot/run.sh
```

The script builds [WritePilot's dispatch plan](../WritePilot/Dispatch.msf) into a real CIL library and builds the C# host against it. All processes, files and messages are local. The script creates a fresh directory under ignored `tmp/` and removes it on exit. The driver kills only workers it starts. It needs no service or user data.

## What survives a restart

The caller supplies a stable GUID. A sender process calls the compiled `Dispatch.Plan.Pack` once per submission and stages the resulting UTF-8 bytes. Publication of the outbox directory accepts the job. Before acceptance the caller must retain the key and input for retry. After acceptance a new sender process gets just the spool identity. It discovers the keys from disk and uses the stored bytes without recompiling or re-evaluating the plan.

| Directory | Owner | Published record |
| --- | --- | --- |
| `outbox` | Sender | Key and exact planned bytes |
| `receiver` | Separate .NET process | Key, exact delivered bytes and one receiver-generated receipt ID |
| `acks` | Sender | Confirmed copy of the receiver record |

A parent and its child exchange JSON over redirected pipes. The receiver's local record **is the simulated delivery**. Storing the delivery and its receipt in one publication avoids a gap between the effect and its deduplication record. An equal key and payload return the original receipt. Different bytes under the same key cause a conflict.

[Recovery](Protocol.cs) skips confirmed jobs and asks the receiver to look up each remaining key and payload. A matching reply lets the sender record the original receipt. Only a missing record triggers a delivery attempt. A concurrent sender can win between lookup and delivery, so delivery itself still checks for duplicate or conflicting bytes. A conflict leaves that key unconfirmed and allows the scan to continue with independent jobs. The scan can be repeated.

## Crash checks

A child signals an explicit checkpoint after closing a flushed staging file or after publication. The parent kills that exact process while it waits for permission to continue, then waits for exit. A separate gate covers the interval after the sender receives a reply and before it stores the acknowledgement. Timeouts only detect stalls.

| Killed at | Expected recovery |
| --- | --- |
| `outbox.prepared` | No accepted job. Ignore orphaned staging, then accept a caller retry and send once. |
| `outbox.published` | Discover the stored job and send once. |
| `receiver.prepared` | Lost reply. The receiver has no committed delivery, so retry with the original bytes. |
| `receiver.published` | Lost reply. Look up the existing receipt without sending again. |
| `sender.received` or `acks.prepared` | Reconcile the original receipt without another delivery. |
| `acks.published` | Recognize the existing acknowledgement without contacting the receiver. |

Each case checks one matching record per directory and repeats recovery to verify a confirmed job stays complete. Three four-process races cover sender submissions, receiver deduplication and sender confirmations. Two conflicting submissions race at the receiver. The losing payload cannot obtain an acknowledgement, while a second independent key completes. A final control alters published outbox bytes and verifies checksum failure before delivery.

## Limits

- [Storage](Store.cs) uses `Flush(true)`, close and same-parent directory rename. It assumes a local filesystem with atomic publication and no replacement of nonempty destination directories. This tests process death. Parent-directory metadata is not flushed, so power-loss durability is unproven.
- A pending directory has no authority. It can also belong to a live process. Recovery ignores it and the outer test script removes the disposable spool after the run. A long-lived host needs an orphan cleanup policy and a retention period for committed keys.
- The pilot trusts its local participants and immutable records. SHA-256 checks the serialized fields for accidental changes. It provides no authentication. Damaged records can stop a scan. There is no format migration, repair routine, retry scheduler or fallback to a different key.
- The receiver must keep its receipt with the effect. A separate payment, message or other external action would require a corresponding downstream contract. Losing the receiver's persistent state or reusing keys outside its retention window can cause duplicate effects.
