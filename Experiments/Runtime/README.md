# Monad.Runtime

[OrderedStream](OrderedStream.cs) runs [bounded stream drivers](../Library/Streams.md) using [synchronous buffer leases](BufferOperation.cs) and the shared spare-worker budget. The ordinary scalar API below retains its snapshot contract.

Generated .NET 10 libraries use `Monad.Runtime.dll` alongside the exported DLL. The runtime has no compiler or CLI dependency. Build it from the repository root with `dotnet build Experiments/Runtime/Monad.Runtime.csproj -c Release`. See the [C# consumer](../Interop/README.md) for an end-to-end example.

## Calls and ownership

`Monad.Runtime.Library` exposes public static operations. Generated methods call `Validate` on every argument at entry, including arguments a branch may ignore, and on the return value. The overloads preserve `int` and validated `string` values. They snapshot `byte[]` and `string[]`, including empty arrays. A caller can change a returned array without changing an input or another call's result. Keep inputs stable during a call. Copying an array is not synchronization with concurrent writes.

The other operations borrow arrays read-only for the duration of a call. Text and Data adapters can therefore borrow immutable storage, freeze new results and measure or forward slots without cloning their arrays. Sort and reverse work on private copies. Filters allocate an exact-size result. Future operations must preserve these ownership rules.

`Library.DecodeUtf8Span`, `HexSpan` and `Base64Span` read a
`ReadOnlySpan<byte>` for one call. They have the same input and output
limits as the array operations. A caller must keep the bytes stable during
conversion. The resulting string is independent of that storage. See the
[Give range operations](../TypesBcl/Binary/README.md#print-the-fields-you-need).

### Scoped byte slices

[BorrowedBytes.With](BorrowedBytes.cs) lends stable bytes to one synchronous
callback. A slice has zero-based byte offsets relative to its parent. An
empty slice at the end is valid. Indexing outside the view raises
`IndexOutOfRangeException`. A negative or oversized range raises
`ArgumentOutOfRangeException`, including when adding offset and length would
overflow. No view interprets byte order, encoding or machine word size.

```csharp
byte[] buffer = [99, 4, 5, 88];
OwnedBytes saved = BorrowedBytes.With(buffer, bytes => bytes.Slice(1, 2).Retain());
Array.Clear(buffer);
int sum = saved.With(bytes => bytes[0] + bytes[1]); // 9
```

The caller keeps the source unchanged through the call. Copies of a view and
its subslices share one lifetime. An explicit `EndBorrow()` on any alias ends
them all, as does callback exit, including exceptions. Access to an expired
or default view raises `ObjectDisposedException`. Independent calls have
independent lifetimes. The .NET implementation uses a read-only ref struct,
so safe C# cannot capture or return the view. To retain data beyond the
call, `Retain()` copies only the selected bytes. An owned snapshot can lend
its bytes again or copy them into caller storage with `CopyTo`.

[SegmentRules](SegmentExecution.cs) borrows each fixed frame or packet through
its reduction. Stages and publication receive only scalar results. The
provider owns its storage and may reuse it after the segment callback
returns. Existing segment errors and demand rules still apply.

Run the checks from the repository root.

```sh
dotnet build Experiments/BorrowChecks -c Release -m:2
dotnet Experiments/BorrowChecks/bin/Release/net10.0/BorrowChecks.dll
python3 -B Experiments/BorrowChecks/escape.py
```

## Asynchronous library calls

[AsyncSequence](AsyncSequence.cs) drives [proven integer sequences](../Library/Cil.md#exports-with-clr-reads-and-ordered-effects) with at most one outstanding provider. Each call owns a typed continuation. A provider must settle before the next callback can start or the result can return. Cancellation checks prevent subsequent calls. The same trace, exception and cancellation rules apply to both implementations.

[AsyncFrame](AsyncFrame.cs) supports the remaining generated exports with read or ordered callbacks. Generated code installs the static operation plan once per export. Each invocation holds its own providers, arguments, slot tasks, trace and cancellation token. A slot allocates a memo cell only when requested. The winning cell alone can call the supplier. The caller must await the returned task before disposing any provider it supplies. The frame joins admitted reads, including on a sibling failure. Cleanup outside the provider task remains the host's responsibility. A single failure propagates its original exception. Multiple failed slots produce an AggregateException in operand order. A shared failing slot appears once. Only an OperationCanceledException carrying the requested invocation token acknowledges a read cancellation. Other cancellations become InvalidDataException with the original cause.

For a [callback trace](../ClrTrace/README.md), open a `using var trace = Monad.Runtime.CallbackTrace.Begin();` scope per invocation. Await the export, then call `trace.Snapshot()`. The opt-in recorder follows the execution context and captures import names, export names, slot IDs, phases and sequence numbers. Keep concurrent invocations in independent contexts. The recorder covers the callbacks of async exports only.

For details, see the [callback contract](../Library/README.md) and [HTTP consumer](../ClrInterop/README.md).

## Values and failures

Invalid input or an oversized result raises `InvalidDataException`. Each value allows 1,048,576 UTF-16 code units or bytes. A line array allows 65,536 non-null strings with the same combined UTF-16 limit. These limits apply to individual values. A graph may retain several values at once.

| Operations | Contract |
| --- | --- |
| `Length`, `ByteCount`, `Count` | Validate and count UTF-16 units, bytes or line entries, including empty lines. |
| `Utf8`, `DecodeUtf8` | Strict Unicode, no normalization. Preserve an existing BOM and reject malformed sequences. |
| `Hex`, `Unhex`, `Base64`, `Unbase64` | Lowercase hex output, even-length hex input of either case. Standard canonical Base64 with required padding, zero unused bits and no whitespace. |
| `SplitLines`, `JoinLines` | Split CRLF, CR or LF and retain empty entries. Join with LF, counting separators against the result limit. |
| `Trim`, `TrimLines`, `NonEmpty` | Trim ECMAScript whitespace, including U+FEFF and excluding U+0085. NonEmpty drops only zero-length entries. |
| `Distinct`, `Sort`, `Reverse` | Keep the first exact occurrence, sort by ordinal UTF-16, or reverse line order. |
| `Concat`, `ConcatBytes`, `AppendLines` | Concatenate two values of the same kind without adding separators. |
| `ParseInt`, `FormatInt` | Invariant signed 32-bit decimal. Parsing requires the exact formatted spelling, rejecting plus signs, leading zeros, negative zero and whitespace. |
| `Div`, `Mod` | Truncate toward zero. A zero divisor fails. Minimum integer divided by −1 wraps to the minimum and has remainder zero. |

Run `python3 Experiments/LibraryChecks/check.py` for the generated DLL and caller boundary, and `sh Experiments/Interop/run.sh` for the shipping example.

### Ordered calls

Each ordered slot waits for its previous slot on that resource before evaluating its guards. A skipped slot keeps the chain intact. The frame joins the result with the final slot on every resource. The effect provider must finish its work before acknowledging success. Awaiting a canceled task cannot retract an emitted prompt or restore a consumed answer. Different invocations have independent frames, so hosts sharing a device must coordinate their sessions. Run `sh Experiments/OrderChecks/run.sh` from the repository root to exercise these cases.

### Instance coordination

[ResourceScope](ResourceScope.cs) belongs to the provider. Use `Bind` to expose typed methods to a grouped library or `RunAsync` for a complete host operation. A claim waits for all requested groups together. Conflicting waiters keep queue order. Disjoint work can pass. The .NET lock protects queue bookkeeping only. The runtime awaits each provider task outside the lock. Successful or failed settlement frees the claim. A cancellation request cannot release an active callback that is still running.

Within a call the plan establishes source order. Across calls the runtime orders conflicting requests by admission to the queue. A scope does not infer identity across wrappers, processes or separate hosts. Reuse it wherever the same object is reachable. Keep claims nonrecursive, avoid nested waits across scopes and include cleanup in the returned task. See [the standalone tests](../ResourceChecks/README.md).

A pending claim can delay a later request for any of its groups. For example,
while one operation owns `stock`, a request for both `stock` and `price`
blocks later requests for `price`. If the waiting caller cancels, the next
admission can use `price` even before that caller resumes. The active owner
keeps `stock` until its callback settles.

`AsyncFrame` copies the guards, success dependencies, receiver predecessors,
completion roots and group names when installing the plan. A grouped call
captures the argument references before checking its bindings. The method
that runs after a wait belongs to the scope that granted the claim. Keep
the referenced data stable through the call. The [worker checks](../WorkerChecks/ResourceControls.cs)
exercise withdrawal, binding changes during a wait and a ready value whose
save still needs validation.
