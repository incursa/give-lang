# C# callback interop checks

Run from the repository root with Python 3.10+ and the .NET 10 SDK installed.

```sh
python3 Experiments/ClrChecks/check.py
```

[check.py](check.py) builds the library CLI with an empty local package source and generates projects under `tmp/`. It compiles [Callbacks.msf](Callbacks.msf) through the public CLI and checks the published call sites and per-export declarations in `api.json`. A separate [consumer](Consumer.csproj.in) references only the generated DLLs and `Monad.Runtime.dll`. The script moves the executable, its host files and those DLLs to a fresh directory, deletes the temporary build tree and runs the consumer. Providers are local delegates. No network service is needed.

## Signature coverage

The driver generates 160 direct C# calls in ten libraries with 16 imports each. There are four kinds (`int`, `text`, `bytes` and `lines`), four unary input choices, 16 ordered binary input pairs, four possible results and two effects. This gives 32 unary and 128 binary signatures. Each case checks its published declaration against the manifest. Unary declarations must omit `secondInput`. Distinct operand values catch argument reversal even when both types match. Read callbacks check the exact caller token.

Each generated case uses one value per position. The signatures cover this finite type space. Values, programs and schedules are sampled.

## What distinguishes the cases

[Program.cs](Program.cs) checks public return types, argument names, order, types and required cancellation tokens. The manifest declares 16 imports, including unused names, a case-sensitive pair and a 200-character name. The 13 behavioral exports include the eight original unary combinations of integer and text with pure and read callbacks. The manifest order differs from the source call order.

| Case | Expected observation |
| --- | --- |
| `Plain`, `Show` | Methods without reads stay synchronous. Pure callbacks receive typed values. |
| `Conditional`, `Pending`, `Dead` | An unselected candidate does no work, even when the condition is pending. A completely unused read still requires a non-null delegate in the signature. |
| `Together` | Both providers enter before either gate opens. An independent provider fault propagates after the other admitted provider settles. |
| `Ordered` | A successor waits for predecessor success. A failed predecessor prevents the second callback. |
| `Shared`, `Repeated` | Three uses of one result call its provider once. Two call sites call it twice. Repeated, nested and 32 simultaneous invocations keep distinct results. |
| Cancellation and failure | A pre-canceled call admits no provider. An active provider receives the caller token and holds its cleanup gate before the call finishes. Original exceptions propagate. Null tasks and malformed or oversized callback results fail validation. |
| `Echoed` | Invalid input fails before provider admission. Valid astral text round-trips. |
| `Freeze`, `FreezeRows` | A serial producer retains its returned array. The next callback receives two independent copies of that one result. Changing either argument and the retained producer array must leave both the graph result and caller input intact. |
| `Paired` | A skipped arm admits neither supplier. When selected, both suppliers start before either finishes. A binary read waits for both operands and preserves the original exception if an operand or the read itself fails. |

The array probes deliberately mutate callback arguments and retained results to expose missing copies. They exercise the synchronous and asynchronous paths, including byte and line results at 1,048,576 bytes or UTF-16 units and 65,536 lines. Null arrays, invalid elements and oversized results must fail before a later inspector can observe them.

Thirty-nine invalid projects exercise both `check --json` and `build`. These include malformed declarations, non-root declarations, reserved and conflicting names, invalid argument and result types, missing callbacks, excess imports and forbidden host reads. Binary errors include explicit null or unsupported second kinds, incorrect arity and mismatched first or second operands. Rejected builds must leave no DLL or API manifest.

Provider gates test observable ordering. Five-second waits bound individual progress checks and the driver caps each process at 90 seconds. The suite samples a framework-dependent .NET 10 host and cooperating providers. It does not exhaustively explore schedules, measure throughput, enforce provider purity or exercise live HTTP.
