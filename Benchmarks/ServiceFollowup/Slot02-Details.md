# Quote slot 02 observations

Companion to the [paired evidence](Slot02.md). Values are per-request medians from nine measured 2,048-request batches after the first traversal and three warm batches. The last column identifies a within-pass range above 10% of that arm's median time. All measured batches in each row returned the same thread allocation per request. Both arms used the common direct Task-returning callbacks, event digest and result checks.

| Build | Mix | Mode | Pass | Give ns | Give B | C# ns | C# B | Variable |
|---|---|---|---|---:|---:|---:|---:|---|
| Baseline | Rare | JIT | A | 66.915 | 13.5 | 16.357 | 13.5 | None |
| Baseline | Rare | JIT | B | 67.078 | 13.5 | 15.828 | 13.5 | None |
| Baseline | Rare | AOT | A | 45.979 | 13.5 | 16.744 | 13.5 | C# |
| Baseline | Rare | AOT | B | 45.797 | 13.5 | 16.398 | 13.5 | None |
| Baseline | Dense | JIT | A | 129.557 | 202.5 | 46.183 | 202.5 | Both |
| Baseline | Dense | JIT | B | 131.511 | 202.5 | 46.387 | 202.5 | C# |
| Baseline | Dense | AOT | A | 100.078 | 202.5 | 42.500 | 202.5 | C# |
| Baseline | Dense | AOT | B | 100.688 | 202.5 | 42.623 | 202.5 | C# |
| Candidate | Rare | JIT | A | 57.271 | 13.5 | 16.011 | 13.5 | C# |
| Candidate | Rare | JIT | B | 56.905 | 13.5 | 15.829 | 13.5 | None |
| Candidate | Rare | AOT | A | 36.560 | 13.5 | 16.846 | 13.5 | C# |
| Candidate | Rare | AOT | B | 37.231 | 13.5 | 16.744 | 13.5 | None |
| Candidate | Dense | JIT | A | 101.034 | 202.5 | 43.620 | 202.5 | Both |
| Candidate | Dense | JIT | B | 101.095 | 202.5 | 44.840 | 202.5 | Both |
| Candidate | Dense | AOT | A | 78.817 | 202.5 | 41.951 | 202.5 | C# |
| Candidate | Dense | AOT | B | 78.857 | 202.5 | 41.728 | 202.5 | Both |

## Controls and provenance

Apple M4 Pro, arm64, macOS 27.2.1 build 26B131, SDK 10.0.302. Both self-contained Release JIT and Native AOT used .NET 10.0.16. Builds had two processors and one AOT compilation thread. The historical runner clears inherited DOTNET_, COMPlus_ and DYLD_ options and sets DOTNET_PROCESSOR_COUNT=1 and DOTNET_TieredCompilation=0. Stopwatch frequency was 1,000,000,000 ticks per second. The caller executes sequentially. Providers return completed tasks. Time excludes startup, input loading, tracing and allocation queries.

The signed base archive SHA-256 was 7edd032714bb9f9abe679a62798c1afc8f19b88dc65879503288f7a0c07b233c. The baseline pins are identical to the [earlier baseline](README.md). The unsigned patch identity and artifact hashes are in [Slot02](Slot02.md). No revision was invented. The candidate records its composite source identifier, base revision, overlay digest and signed=false. Verify with Python 3.11 or newer from the repository root.

~~~sh
lab=Benchmarks/ServiceFollowup
python3 -B "$lab/replay.py"
python3 -B "$lab/test_pair.py"
python3 -B "$lab/slot02.py"
python3 -B "$lab/capture.py" verify "$lab/evidence/slot02/candidate.json.gz" \
    --against "$lab/evidence/slot02/baseline.json.gz"
~~~

For source reproduction apply the verified seq.patch with patch -F 0 -p1 to a separate b100aeb extraction. Use the offline [build and checks](README.md) and [extra controls](Followup.md) in each tree. An identical inspection alone cannot establish identical emitted code. Fresh recompilation can change hashes even for the same source. The recorded A/B comparison reused the original baseline binaries. Retain each run separately.

A ran rare JIT, rare AOT, dense JIT, dense AOT, Give before C# in each. B reversed that full order. Both preflights passed before any measured launch. Baseline A, candidate A, candidate B and baseline B ran within one shared lock. This experiment has only two process pairs per build and cell. The CPU load and range flags preclude tail or regression claims.
