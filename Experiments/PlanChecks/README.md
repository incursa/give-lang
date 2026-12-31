# Standalone plan checks

Run from the repository root with Python 3.8+ and the .NET 10 SDK.

```sh
python3 Experiments/PlanChecks/check.py
```

The script builds a temporary copy under a path containing spaces. It extracts the [Dialogue](../Dialogue/README.md) plan through `Monad.Library plan`, copies the executables to separate directories, then removes the temporary source and compiler tree. The reference runner directory contains just two managed assemblies, PlanRunner and Monad.Computation. The original checkout stays intact.

The checks cover three questions.

- Does `PlanRunner author` produce the same Pause as the compiler? The script compares parsed JSON including roots, activities and ordered predecessors.
- Do the plans behave like compiled C# Dialogue? Eight runs check exact terminal output, exit status and the runner's reported return type or EOF. Meet covers Unicode, blank answers and EOF at each read. Both Pause producers cover an ignored answer and EOF. A temporary entry point calls the existing `Terminal.Pause` and checks its return value is 1.
- Can invalid plans print a prompt? A dropped root and a changed predecessor must fail document validation. A wrong argument type, unknown operation and changed greeting effect must fail host validation. All five cases require exit 1 and empty standard output.

The CLI exposes the result type only. These cases compare transcripts and completion status, without comparing unprinted return values or proving all schedules equivalent. The executable copies require the installed .NET runtime.
