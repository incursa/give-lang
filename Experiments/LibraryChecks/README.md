# C# library consumer checks

Run from the repository root with Python 3.10+ and the .NET 10 SDK.

```sh
python3 Experiments/LibraryChecks/check.py
```

The script builds the [library CLI](../Library/Library.csproj) in Release and assembles a fresh three-project fixture under `tmp/`. It adds two generated limit cases to [Exports.msf](Exports.msf), [Helpers.msf](Helpers.msf) and [Validation.msf](Validation.msf). The CLI checks and publishes that project. The test copies only `Parcel.dll` and `Monad.Runtime.dll` into a separate [C# consumer](Consumer.csproj.in) with file references. The test relocates the executable, its two JSON host files and both DLLs before deleting the temporary build tree. It runs the consumer with only those files and the test data. Assembly checks confirm the two DLLs load locally and their other dependencies resolve from the shared .NET runtime.

## What the checks establish

* [Program.cs](Program.cs) calls all 18 exports directly, including named arguments, a zero-argument method, a 32-argument method and a 256-node chain. Reflection checks the public static surface, parameter names, order and CLR types against the fixture declarations. The script separately checks `api.json`, hashes both DLLs and verifies that a second build cannot overwrite the published package. Assembly references are checked for unexpected dependencies.
* Python calculates wraparound arithmetic, division and remainder for the Cartesian product of 12 signed integers. Magnitude division restores truncation toward zero and covers the minimum integer divided by −1. All 12 zero-divisor pairs must throw `InvalidDataException` for both division and remainder.
* `Deferred(0, "bogus")` returns 17 because the helper ignores the parsed number. `Strict(0, "bogus")` fails because serial completion requires parsing. `Required` checks that an ignored serial call survives two helper boundaries only in the selected branch. Selections exercise all four CLR result types.
* The boundary cases check null and malformed arguments even when unused, canonical integer text, Unicode and byte decoding, ordinal sorting, empty and nonempty array isolation, and limits of 1,048,576 UTF-16 units or bytes and 65,536 lines.
* A parallel loop mixes successful calls, expected failures and mutation of returned buffers for 512 iterations with at most eight workers. The caller shares a read-only input. This samples isolation across calls without assuming a particular thread schedule.
* The root imports a helper project and its validation dependency. The shared dependency must be included once. The test checks the exported declaration, the imported `ParseInt` location and both callers in outermost-first order. A separate invalid fixture checks three file-relative `MS5105` diagnostics in JSON and stderr across imported and root files with CRLF, CR, LF, UTF-8 BOMs, combining marks and emoji. JSON offsets count UTF-16 units from zero. Lines and columns start at one.
* Nine additional invalid projects must yield the expected diagnostic codes from `check --json` and fail `build` without publishing artifacts. Cases include a missing export, host reads in public and private functions, a return type mismatch, an invalid branch, recursion, a duplicate parameter, 33 parameters and 257 nodes.

The suite exercises a .NET 10 consumer on the current machine. It does not establish cross-runtime compatibility, verify every IL instruction, prove internal evaluation counts or exhaustively test concurrent interleavings.
