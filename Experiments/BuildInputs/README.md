# Explicit build inputs experiment

Run from the repository root with the .NET 10 SDK. The project needs only the local compiler, checked runner and SDK. For an offline build use an empty directory as the package source.

~~~sh
mkdir -p tmp/build-inputs-feed
dotnet build Experiments/BuildInputs -c Release --source "$PWD/tmp/build-inputs-feed" -p:NuGetAudit=false
dotnet Experiments/BuildInputs/bin/Release/net10.0/BuildInputs.dll
~~~

The first output line records the **public test fixture** including its values. The remaining lines summarize the checks. The example takes no user input and has no acquisition step. No project load hook, resolver, provider binding, file opener, clock, network or telemetry service participates in constant evaluation.

## Boundary under test

The [proposed inputs](../../LANGUAGE_DESIGN.md#ownership-and-explicit-inputs) are simulated by a trusted test program. Give currently compiles ordinary closed expressions. The test adds no language feature, build API, cache protocol, permission, IDE integration or wire format.

* **Declare and validate.** The trusted harness fixes two approved pins separately from the requested declarations. Each pin covers the logical key, identity, type, origin, build scope and SHA-256. Country bytes are pinned before UTF-8 decoding or newline processing. Clock ticks count 100 ns intervals since 0001-01-01 UTC. Their digest covers the invariant decimal ASCII representation. The clock is a fixture value shared by two initializers. The saved JSON uses a decimal string to preserve adjacent 64-bit values.
* **Freeze and replay.** Snapshot.cs copies the country buffer into immutable hex text and retains an immutable typed clock. Missing, extra, duplicate, conflicting, stale and mistyped inputs fail before compilation. A saved receipt must pass the caller's current pins again. A fixture author can independently approve new values. Changing a request alone grants nothing.
* **Inject and evaluate.** Example.cs contains the actual Give sources. Only hex digits, signed decimal digits and adapter-computed hex digests enter fixed templates. LoadCountries decodes the bytes, rejects NUL and empty lists, trims, deduplicates and sorts names. BuildStamp checks the ticks. Both run as checked Give constants. Source-shaped text stays data. The compiler separately rejects host reads in direct calls, helpers, unused arguments, recovery, unselected branches and imports.
* **Invalidate.** A comment containing a digest of the complete binding makes a metadata-only change visible to the current source cache. This is a test adapter technique. The experiment fixes the input-to-namespace mapping by construction. A general implementation would need tracked dependencies and separate authorization. The harness checks fresh and incremental artifacts, unchanged replay, unrelated edits, changed content, provenance and CRLF normalization. Equal results can keep the same model even when the source dependency changes.
* **Restore and run.** The test reloads the entry package, checks the exact retained definitions and allowed operations, and runs all four exports through the checked runner with no providers and zero iteration visits. The ASCII fixture requires 20 character visits at build time. Names uses 12 output bytes and two long constants use 16 more. The suite checks exact and one-under limits for iterations and output, and zero slot and data budgets, both clean and cached.

This test trusts fixed templates and its own in-memory receipt round trip. It does not evaluate arbitrary project templates, authenticate external manifests, sandbox a build system or persist secrets. The 1 KiB country fixture limit belongs to this test. Hex expansion and input validation add compile work specific to this adapter.
