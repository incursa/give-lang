# When does a local write commit?

From the repository root with the .NET 10 SDK and the Apps writer hook, run

```sh
dotnet run -c Release --project Experiments/CommitBoundary
```

The console compiles [receipt.msf](receipt.msf) with its adjacent manifest, loads the emitted CIL and runs the Apps graph. Each case creates its own temporary directory, exercises a real file writer and removes the directory after the writer settles. No network access or user file is required.

The app calculates 6 × 7, checks permission and writes 42. Its final calculation uses the original amount. Only the serial success requirement makes that calculation wait for the receipt. The harness checks the graph, observed transitions, callback count, file contents and final result.

| Case | File at completion | Write outcome | Published result |
| --- | --- | --- | --- |
| Save | 42 | ok | 43 |
| Stop before replacement | 17 | failed | none |
| Stop after replacement | 42 | ok | 43 |
| Cancel the acknowledgement | 42 | failed | none |
| Lost acknowledgement, wrong receipt or cleanup fault | 42 | failed | none |
| Missing destination | absent | failed | none |
| Staging name already occupied | 17 | failed | none |
| Permission denied | 17 | blocked | none |
| Host fault before writer invocation | 17 | failed | none |

## What the gates control

1. The writer opens a new staging file in the receipt directory, writes the amount, calls `Flush(flushToDisk: true)` and closes the stream. The driver checks the old receipt and the staged bytes before releasing the cancellation checkpoint.
2. Successful `File.Replace` is the commit point. The new path already reads 42 while a handle opened before replacement still reads 17. A late stop cannot undo the replacement. The normal writer returns the committed value. A separate control interrupts the reply, so the host sees a failed write despite the changed file.
3. The writer removes staging data only while it owns that name. The driver checks both a prior owner's collision and reuse of the name after commit. A final gate holds the callback during cleanup. The scheduler must withhold the serial successor, publication and drain until the callback settles.

All stops come from a provider-side cancellation token controlled by the test. Writes remain observable and ineligible for unused-read cancellation. Callback exceptions become failed writes. The timeout only detects stalled tests.

## Limits

This assumes one writer, a private directory and a local filesystem supporting atomic same-directory replacement. A stop racing between the final token check and the replacement may lose. The experiment tests ordered checkpoints and reopens real files. It does not simulate power loss, flush the parent directory, establish crash recovery or coordinate concurrent writers. Lost acknowledgements require reconciliation before retrying an irreversible operation.
