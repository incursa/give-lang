# Commit a compiled dispatch plan once per key

From the repository root with the .NET 10 SDK, run

```sh
sh Experiments/WritePilot/run.sh
```

The script builds the library compiler, emits `DispatchPlan.dll` from [Dispatch.msf](Dispatch.msf), and compiles a C# caller against that DLL and `Monad.Runtime.dll`. It uses a fresh directory under the checkout's ignored `tmp/` and removes it on exit. No services or user files are involved.

## Who owns the effect?

MonadSharp computes a plan. `Dispatch.Plan.Pack` trims destinations, drops blanks and duplicates, preserves first appearance and returns UTF-8 bytes with LF separators. There are no CLR callbacks. Planning can be repeated or omitted without touching the spool.

The C# host supplies a stable GUID for one intended dispatch. [DispatchStore](DispatchStore.cs) writes the bytes to a unique staging directory, calls `Flush(flushToDisk: true)`, closes the file and checks for cancellation. It then moves the nonempty directory to `<key>.dispatch` under the same parent. That publication commits the local write. The file at `<key>.dispatch/payload` is both the effect and the record used for reconciliation.

The store relies on a local filesystem where a same-parent directory rename publishes atomically and cannot replace an existing **nonempty** directory. All participants leave committed directories immutable. An earlier file-only experiment on this Mac saw multiple successful returns from concurrent `File.Move(..., overwrite: false)` calls for one key. The tests count successful publishers as well as checking final contents.

## Outcome contract

| Outcome | Meaning and caller action |
| --- | --- |
| Committed | This attempt published the directory. A later stop leaves it in place. |
| Replay | A matching payload already exists. Treat this as success for the same key. |
| Conflict | The key holds different bytes. Reject the request and keep the original. |
| Stopped | This attempt observed a stop before publication. Another attempt may still have committed. |
| Uncertain | The host lost the reply or could not verify publication. Inspect the same key with the intended bytes before deciding what to do. |

`Inspect` reports Match, Conflict, Missing or Unavailable. Missing is a point-in-time observation. A concurrent attempt can still win. Keep the same key and exact planned bytes on retry. Equivalent normalized inputs replay. A different key represents a separate dispatch. Preparation exceptions propagate before publication. Cleanup errors also propagate and require inspection if the caller lacks a reply.

## What the tests establish

- A preparation fault removes owned staging data. An incomplete nonempty record stays untouched and requires reconciliation.
- Gates hold the writer before and after publication. The first stop leaves the key missing and a retry commits. The second stop leaves the file visible and a retry replays.
- Eight prepared tasks race with equal payloads, then with two payloads. Four separate .NET processes also stage two payloads and wait for a release over standard input. Each race requires one winner. The losing attempts must agree with the winner's bytes. Timeouts only detect stalls.
- A simulated acknowledgement failure occurs after publication. A fresh .NET process opens the existing file, matches it, replays the same plan and rejects conflicting bytes.

## Limits

This demonstrates persistence across processes on the tested local filesystem. The pilot does not flush parent-directory metadata, simulate power loss, reclaim crash-orphaned staging directories or protect against another actor deleting or mutating records. A stop racing the final check can lose. Persist the key and plan across real caller restarts and version changes. A downstream delivery, payment or other external effect would need its own acknowledgement and deduplication protocol.
