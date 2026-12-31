# Compiler plan checks

Run from the repository root with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/PlanCompilerChecks
```

The executable references only `Monad.Compiler`, which brings in `Monad.Computation`.
It loads [the fixture](Rules/Checks.msproj.json) with `LibraryProject.Load`, binds
with `DataCompiler.AnalyzeLibrary` and calls `LibraryPlanning.Create` for each
export. The expected steps are hand-written, so deliberate changes to expansion
order require reviewing the expected slot numbers.

To also compare the complete CLI JSON document with the library result, run
these commands after the standalone check.

```sh
dotnet build -c Release Experiments/Library/Library.csproj
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan Experiments/PlanCompilerChecks/Rules/Checks.msproj.json | dotnet Experiments/PlanCompilerChecks/bin/Release/net10.0/PlanCompilerChecks.dll --stdin
```

## What the fixtures exercise

- `Route` calls the same helper twice with the comparison operands reversed.
  Slots 7 and 8 have opposite guards and share a terminal, so 8 still has
  predecessor 7. The roots are result 16, journal tail 5 and terminal tail 17.
  Rebinding only `Capture` to `Terminal` adds a separate tail at 12.
- `Verify` requires a serial caller to retain the work of an ignored helper.
  Its two independent operations share a start prerequisite. The next sibling
  waits for the entire helper.
- `Pause` retains ordered work alongside a constant result. The unused read
  stays optional. `Finish` counts a returned ordered tail once. `Minimum`
  checks a zero-argument export returning the smallest signed 32-bit integer.

## Where the compiler still matters

Within a compilation, export and activity ID identify the matching graph node.
Its span and outermost-first call sites map back through `LibraryProject.Locate`.
The check distinguishes two callers on one line after a supplementary Unicode
character. Moving the source shifts spans while preserving serialized plan
bytes. Keep the matching compiler graph and project for source navigation.

The compiler verifies signatures, supplies lower-case type names and maps
imports to `host.X` operations. A forged text operand for integer comparison
must fail at this boundary. The host implements those operations and schedules
all roots. It must require successful resource predecessors before testing guards,
apply serial prerequisites after guards and demand only the chosen branch of
a select. These are structural checks. Execution, timing and provider failure
handling need separate runtime tests.
