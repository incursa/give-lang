# What will break first in a larger Give port?

Audit of Give v3 at `15a8a8b`, .NET 10.0.302, Python 3.14.2. The [replay](limits.py) exercises the shipped command implementations in an isolated checkout. These are size and correctness observations. The proposed changes below have no effect on existing artifact meanings.

**The first risk is whether a helper stays a call.** The same compiler rejected a nine-line program and built a 124,000-line program. What matters is how the source is represented, how much gets expanded into each body and which tool has to read the result.

## A small reproducible failure

```gv
namespace Audit;
public int main(int n) { return R6(n); }
int R0(int n) { return n * 2 + 1; }
int R1(int n) { return R0(n) + R0(n+1); }
int R2(int n) { return R1(n) + R1(n+1); }
int R3(int n) { return R2(n) + R2(n+1); }
int R4(int n) { return R3(n) + R3(n+1); }
int R5(int n) { return R4(n) + R4(n+1); }
int R6(int n) { return R5(n) + R5(n+1); }
```

This is a finite, acyclic call graph. Each helper asks for two different inputs. Sharing a function definition must still give each call its own state.

| Generated source | Standalone `give plan` | Retained `give package` |
|---|---:|---:|
| Stop at R5, removing R6 | 222 slots | 37 total, largest body 6 |
| Include R6 as shown | MS5111 | 43 total, largest body 6 |
| Keep R6, change main to return n | MS5111 | 42 total, largest body 6 |
| Apply a small fee helper 42 times | 253 slots | 133 total, largest body 127 |
| Apply it 43 times | MS5111 | 136 total, largest body 130 |

Both execution modes of the service returned 960 at input 4 for R6. The replay checks four values per depth per mode. The [expansion pass](../../Compiler/DataCompiler.Expansion.cs) measures even uncalled definitions. It charges an expanded helper at every call site on the scalar path. Type checking all declarations makes sense. Requiring a valid private helper to fit a particular output representation even when unreachable is a separate decision.

The [common plan](../Computation/Plan.cs) itself accepts **256 activities per body**, including arguments. Both paths accepted a 256-slot body and rejected the 257th. A constant, an operation and a field projection can each cost a slot. This is a real representation limit today. A service package can contain many such plans, but supports different entry types and operations. Switching commands alone can therefore change what is available.

## Measured boundaries

Each row below has an accepting case and an adjacent rejection in the replay.

| Pressure | Last success in the test | Next failure |
|---|---|---|
| [Expression parser](../../Compiler/Parser.cs) | 64 additions or 32 calls summed together | One more addition or term, MS2010. Calls, operators and grouping share a budget |
| Nested conditional expressions | 16 | 17, MS2012 |
| [Function parameters](../../Compiler/DataCompiler.Library.cs) | 32 on a helper | 33, MS5201 |
| Bindings | 1,022 aliases plus the parameter and function binding, one emitted slot | Another alias, MS5112 |
| Call chain with identity bodies | Standalone 128 call edges. [Retained](../Computation/EntryRegistry.cs) 64 bodies including the root | Standalone 129 edges. Retained 65 bodies even though acyclic |
| [Record layout](../../Compiler/DataCompiler.Records.cs) | Eight children of eight scalar fields each. Separate depth test reached 16 levels | Adding one version field across that layout, or level 17, GV2004 |
| Scalar record input | Reading one field of 64 plus 95 increments took 255 slots | 96 increments passed type checking, then planning failed with GV3000 |
| [Scoped library](../../Compiler/GiveModule.Scoped.cs) | 64 public declarations | 65 rejected by pack |
| [Application package](../../Compiler/GivePackage.cs) | 64 files. Separate single-file test with 1,024 declarations | 65 files even with just 3,240 bytes, or 1,025 declarations |
| [Experimental model conversion](../ModelLanguage/Codec/CheckedModel.cs) | 4,096 total slots round-tripped through both .gasm and .gmb | One extra one-slot method. JSON package succeeded, both conversions rejected it |

Two details matter when porting existing code.

- [Record lowering](../../Compiler/DataCompiler.Records.cs) allocated a parameter and 64 projections for a single-field read. These are static slots. Slot count alone says nothing about which fields ran. Exercise plan generation alongside type checking.
- The 4,096-slot fixture serialized to 684,783 bytes of package JSON, 119,973 bytes of model text and 14,653 compact bytes. The total slot check happens before encoding. Compression cannot remove it.

## Growing the tariff application

The [existing generator](../../Benchmarks/Preview/Project/generate.py) creates 4,000 lines per region, two files, one record, 32 bodies, and four public routes. Extra clauses add independent price tests to every band without adding declarations or lines. All successful measurements below are produced by the real package writer.

| Regions | Extra clauses per band | Source bytes | Package bytes or failure | Total slots | Largest body |
|---:|---:|---:|---|---:|---:|
| 25 | 0 | 1,363,400 | 12,706,551 | 74,850 | 120 |
| 31 | 0 | 1,690,616 | 15,756,111 | 92,814 | 120 |
| 32 | 0 | 1,745,152 | 1,056 declarations exceed 1,024 | — | — |
| 31 | 1 | 1,718,888 | 16,516,479 | 97,278 | 126 |
| 31 | 2 | 1,747,160 | [Package exceeds 16 MiB](../Computation/EntryPackage.cs) | — | — |

The final two failures have different causes. All source sets fit the source byte budget. At 31 regions the 992 bodies and 31 records already use 1,023 declarations. Adding one region fails independently of how much work any endpoint requests. With two extra clauses and 31 regions it is the total serialized JSON that fails. A different project will reach these limits at different source sizes.

## The same value through different hosts

The function `public int main(bytes b) { return ByteCount(b); }` accepted 800,000 and 1,048,576 raw bytes through [run-plan](../RecordRunner/Program.cs), and rejected the next byte. [The service](../RequestHost/EntryService.cs) caps a whole JSON request at 1 MiB before decoding. For the replay's short identifiers and compact framing, 786,399 bytes became 1,048,575 wire bytes and succeeded. One extra byte became 1,048,579 and failed with InvalidRequest. The 800,000-byte input failed too. A subsequent two-byte input succeeded. The effective payload varies with the envelope.

## Other bounds from code inspection

These are implementation rules at the audited revision. The replay does not exhaust all of them.

- Packages include pinned source units in their 64-file and 8 MiB totals. Each file is capped at 1 MiB. [Open editor sessions](../Editor/server/PackageSession.cs) also enforce count and size limits. Scoped modules allow 1 MiB of source in total and 64 types. [Registry](../Computation/EntryRegistry.cs) counts definitions and host requirements separately.
- [Contracts](../../Compiler/DataCompiler.Contracts.cs) cap inheritance chains and inherited validator sets at 16 each. [Parser](../../Compiler/Parser.cs) block nesting is capped at 128. [String nesting](../../Compiler/Lexer.Give.cs) is capped at 16.
- [Composition](../Computation/ScalarComposition.cs) caps parts and entries at 256 each and calls per route at 64. [Record pipelines](../Computation/PipelinePlan.cs) allow 32 stages and a 3 MiB plan. [Line streaming](../Runtime/LineReduction.cs) has a 4 GiB invocation budget and 1 MiB maximum block. Streaming and materialized values have different constraints.
- [Existing scalar folds](../Computation/ScalarPlan.cs) allow 16 named steps and 65,536 iterations per fold. [Runtime values](../Runtime/Library.cs) cap bytes or UTF-16 units at 1,048,576 and line arrays at 65,536 entries. [Constant storage](../Computation/TextConstants.cs) counts UTF-8 bytes per occurrence, 1 MiB per body and 8 MiB across definitions.
- **Analysis can stop safely.** [Entry proof](../Computation/EntryProof.cs) budgets 65,536 slots and eight fold specializations. [Product demand](../Computation/ProductDemand.cs) can fall back to a conservative summary. These choices can leave checks in place. They do not justify rejecting a program or truncating execution.

## What to address before a port

1. **Keep helper bodies reusable on the standalone path.** Separate type validity from expansion cost. Show the call path, measured cost and limit when a target cannot represent a valid program. Keep private definitions checked and preserve guard, fault, read and ordering semantics.
2. **Handle large individual bodies and wide records.** Introduce versioned larger or split bodies and project fields on demand while preserving input validation. Keep resource limits for decoders. Review stack allocation in [MapRunner](../MapExecution/MapRunner.cs), fixed-size assumptions in readers and generated backends, and older artifacts before changing 256.
3. **Scale packages by dependency.** Separate lookup and validation of public contracts from loading all private bodies. Give independently selected entry points shared, verifiable references. Measure source, reachable definitions and output bytes separately. Make the model tools work at the same scale as the packages they describe.
4. **Dry-run a representative vertical slice.** Choose a real entry, its widest input, the busiest helper chain and realistic payloads. Check editor binding, plan generation, the deployment reader, actual execution and failure behavior. Hold the public API fixed while adding an unused helper or splitting a file. Those edits should not change the result or disable an unrelated route.

## Replay

Use a clean checkout at the audited revision plus this script, or run against a later checkout to compare results. Run these commands from the repository root with .NET 10 and Python 3.10+.

```sh
for project in Library RequestHost RecordRunner ModelLanguage/Tool; do
    dotnet build "Experiments/$project" -c Release -m:2 -nr:false -p:NuGetAudit=false || exit 1
done
python3 -B Experiments/LanguageBreadth/limits.py > limits.jsonl
```

The replay uses temporary sources, records the first diagnostic and verifies empty stdout on expected command failures. It reports future successes at today's ceilings without requiring them to remain failures. At the audited revision it produced 66 observations. A failed build, unexpected diagnostic, changed result, failed round trip or missing host reply stops the run.
