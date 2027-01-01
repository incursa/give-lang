# Mixed graph lifetime checks

Run from the repository root with the .NET 10 SDK after integrating the Data compiler and runtime.

```sh
dotnet run -c Release --project Experiments/DataLifetime
```

The executable references only the Data project. It compiles the existing quote and serial examples, compiles two variants of an ignored helper, and verifies small hand-authored graphs through the public API. Task gates control provider outcomes and callback cleanup. The 15-second watchdogs only diagnose stalls.

The 23 invocations cover these cases.

- Three overlapping quotes publish 48 for retail, 140 for bulk and 48 for serial retail. Only ordinary retail drops the supplier. Its result appears before the stop request, and its scope stays open during cleanup.
- Two helper variants show that a serial call retains an otherwise unused failing read through a nonserial wrapper.
- Three shared-read cases return xx, xy or yy. An undecided consumer keeps the producer alive. Two consumers can use one completed read.
- Five completion cases distinguish late success, late failure, a foreign cancellation after a stop request, an already completed read and unrequested cancellation. Only a matching, requested token acknowledges a stop.
- A provider and a cancellation callback can both fail. A separate observer exception must reach the caller after cleanup.
- Six permission cases cover successful and failed serial predecessors, a blocked result with a pending operand, guarded-out and blocked reads, and an unused read with slot zero as the result.
- Two release checks cover a 256-node chain and mixed text, bytes, lines and integers. The copy chain should peak at two retained slots. Previews must respect UTF-16 boundaries and summarize bytes and lines.

The assertions check the observed event stream against the returned report, one terminal state per node, no stop before admission, publication and drain, and live-slot counts. The observer-error case instead checks exception identity and waits for provider completion. These are finite in-process CIL checks with controlled providers. Slot counts do not measure heap residency or prove object collection. Browser scheduling and external provider behavior require separate tests.
