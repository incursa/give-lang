# Area K compiler boundary checks

This is historical verification evidence from 2026-12-29 on Windows x64,
.NET SDK 10.0.302 and runtime 10.0.10, Release. The [integration
replay](area-k-semantic-integration.md) records the 1,115 original IDs.
These extra probes isolate failures without changing those IDs or counts.

## Ordinary Windows process stack

[COMP-01](../specs/composition.md#comp-01-substitute-by-resolved-type)
requires a call to accept the previous result. [COMP-04](../specs/composition.md#comp-04-identify-the-first-failing-boundary)
and [ADR 0002](../decisions/0002-values.md#compilation-scale) distinguish
source nesting from host resources. An explicit resource refusal would
leave support open. Terminating the process loses even the diagnostic.

The [host checks](../../Experiments/SemanticRevisionChecks/HostStackChecks.cs)
start a separate ordinary process for each case, preserve its error output
and report the last stage before a crash. Run the built test assembly with
the compiler under test and its matching dependencies.

```powershell
dotnet SemanticRevisionChecks.dll --filter host-stack
dotnet SemanticChecks.dll --strict --process-stack --filter deep/call/58/direct
```

The second command runs the original single probe. It can terminate that
process. The full matrix uses a 16 MiB worker, so its results are separate.

For the minimal source, replace `E` with `n`, then wrap the expression
in `Pass(...)` once per level. The wrong-type variant starts with `false`.

```give
namespace Depth;
private int Pass(int x){return x;}
public int main(int n){return E;}
```

Integration #32 at `7312c8b` and the same revision with Area B `4aad663`
both verified four cases and failed three. The compiler inputs listed in
the [replay](area-k-semantic-integration.md) are unchanged in `ea07149`.

| Case | Status | Observation |
| --- | --- | --- |
| `repair-58` | Verified | Removing the last closing parenthesis reports `MS2001` there. Reinsertion restores the tree and all 58 calls without changing the earlier tree. |
| `locals-58`, `direct-57` | Verified | Serialization round trips byte for byte. Checked and prepared execution return the argument at both signed limits, -17, 0 and 23. |
| `wrong-type-16` | Verified | A single `MS5108` covers exactly `false`. |
| `direct-58` | Failing | Parsing and counting all calls succeed. `DataCompiler.BindGive` overflows the process stack. |
| `package-58` | Failing | Constructing the package directly also overflows before the model can be written. |
| `wrong-type-58` | Failing | The binder overflows before returning the required `MS5108`. |

All three crashes returned `0xC00000FD`. In the direct trace,
`DataCompiler.Analysis.Bind` has 58 frames each for `Expression`,
`BindCall` and `Invoke`, plus 57 for `Argument`. The top frame is
`Value.get_Product`. The wrong-type trace reaches the Boolean leaf with
58 argument frames. The package trace repeats the same call path.

The binder owner can start at `Compiler/DataCompiler.cs` in `ea07149`,
lines 990, 1210, 1265, 1281 and 1677. Check the descent into computed
arguments and the work still needed after each returns. Preserve the
offending argument span. A larger stack in the harness or passing the
local form would leave the direct source unverified. Other operating
systems and host stack sizes are **Untested** here.
