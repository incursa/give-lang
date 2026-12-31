# Text compiler and runtime differential checks

Run from the repository root with the .NET 10 SDK, Python 3.10 or newer and Node.js 20 or newer. The checks use only standard libraries.

```sh
python3 Experiments/TextChecks/check.py
```

The command builds [Text.csproj](../Text/Text.csproj) in Release, writes generated fixtures and packages to a temporary directory under `tmp/`, and removes them on exit. A mismatch exits nonzero. Reproduce a failure with the same command and the case name and zero-based index from the error. The generator uses seed `20261212`.

Use `--no-build` to reuse the Release binary. To focus on a generated program, run `python3 Experiments/TextChecks/check.py --no-build --filter lineCount lineDouble`. The filter keeps the helper, nested call, unused result, malformed byte and invalid program checks. Include `identity` for isolated UTF-16 surrogates.

## What a pass establishes

* Python builds the expected operations and slot references before compilation. It checks the source, operation order, operands and result in `app.json`. Helper and alias cases include a result produced before the last operation.
* A Python oracle applies each operation and checks the size of every intermediate. Literal vectors pin strict decoding, canonical Base64 pad bits, BOM preservation, whitespace, first-occurrence equality and ordinal UTF-16 ordering. Each CLI invocation receives raw bytes. Success requires exact output including final line endings. Failure requires exit 1, a diagnostic and no stdout.
* Node instantiates each generated `app.wasm` with tracing imports. Distinct signed handles reveal rewired operands, accidental use of slot numbers, lost reuse or extra calls. The same module bytes then execute through the shipped [browser host](../Text/browser.js) against the oracle. This checks the real Wasm dispatch and JavaScript library under Node. It does not exercise a browser UI.
* The suite checks independent consumers of one line collection, immutable reuse after sorting or reversing, repeated byte operands, nested calls and a failing operation whose return value is unused. Invalid signatures, incompatible nested arguments, cycles and oversized plans must fail without emitting a package.

The full suite covers all 17 operations. The size cases exercise 1,048,576 UTF-16 units or bytes per value, 65,536 lines, 256 operations and over-limit inputs, including helper expansion. The runner reports the number of modules, paired inputs and rejections it exercised. These are selected boundary cases and generated pipelines. They do not establish general compiler equivalence, heap limits or timing guarantees.
