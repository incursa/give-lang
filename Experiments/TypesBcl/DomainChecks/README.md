# Private domain libraries

Run from the repository root with .NET 10. The first invocation needs
only the original scalar linker. The second includes that baseline and
also requires private shapes and interfaces in named applications.

```sh
export DOTNET_PROCESSOR_COUNT=2
dotnet build Experiments/TypesBcl/DomainChecks -c Release -m:2 -nr:false
driver=Experiments/TypesBcl/DomainChecks/bin/Release/net10.0/DomainChecks.dll
dotnet "$driver" --baseline
dotnet "$driver"
```

[Program.cs](Program.cs) reads each original library and pins its exact
module bytes. It then creates a namespace in memory, prefixes the existing
column-zero declarations with private and appends four public scalar
wrappers. A separate namespace imports those wrappers. No generated source
is saved and no host capability is supplied.

| Original library | Checks |
| --- | --- |
| [Calendar](../Calendar.gv) | Month index, days after adding a month, inherited bounds, leap years, fixed-duration ticks and overflow |
| [Uuid](../../../examples/give/Uuid.gv) | Network byte order, v7 timestamps, v4 and v7 construction, version, variant and length contracts |
| [Decimal](../../../examples/give/Decimal.gv) | [RoundCents](../../../examples/give/RoundCents.gv), signed ties to even, interface addition and multiplication, invalid scale, parse failures and overflow |

Each of the 70 cases checks a specific value or failure category in ordinary
and fully checked execution. The four paths are the original pinned scalar
library, the named source package, the pinned named library with a source
consumer and standalone linking of the same named library. Scalar plans
and entry packages round-trip through their wire formats. The driver checks
the visible declarations, module surface and exported application roots.
Direct calls from the consumer to private library functions must fail to
bind in both source and pinned packages.

The baseline reports 140 executions. The complete suite reports 560,
excluding metadata and visibility assertions. Failure messages distinguish
packaging, retained execution and standalone linking. A link binds the
whole module, so a diagnostic in a sibling wrapper can affect every link
of that library.
