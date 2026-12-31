# Area K semantic replay, round 2

Historical evidence for 2026-12-29, Thread 1. The [original matrix](area-k-semantic-capability-matrix.md)
defines the expected observations, exact diagnostics and status categories.
All comparisons use its unchanged [test harness](../../Experiments/SemanticChecks/Program.cs)
at `6b1077f` and the same 16 MiB worker stack. The host stack is a separate check.

## What changed for the 21 failures

**12 of 21** cleared on the buildable combination of both B predecessors
and both C revisions. **Eight** of those 12 also completed on the ordinary
Windows process stack. The two newer B inputs conflict. Their separate
runs cover 15 distinct fixes, but no single build demonstrated all 15.

The reference is `a64249e`.
C includes model `75f6f35`
and lowering `3c6a1f7`.
Each row below counts exactly 1,115 case IDs. A comparison passes only when
both sides meet the [specified answer](../specs/semantic-probes.md#run-the-comparison).

| Inputs | Verified | Failing | Unsupported | Cleared of 21 | Comparisons verified |
| --- | ---: | ---: | ---: | ---: | ---: |
| Reference | 1,093 | 21 | 1 | 0 | 16/22 |
| C alone | 1,093 | 21 | 1 | 0 | 16/22 |
| C + B inference `46e55a8` | 1,098 | 16 | 1 | 5 | 21/22 |
| C + B depth `8f49d3e` | 1,103 | 11 | 1 | 10 | 17/22 |
| C + B inference `511c8a2` and depth `92524d9` | 1,105 | 9 | 1 | 12 | 19/22 |
| Same predecessors and C, plus A `9158b52` | 1,107 | 7 | 1 | 14 | 19/22 |

The inference run at `46e55a8` includes the integer-width change. Its
results match `e37016e`. The two intervening test-only revisions `72a9849`
and `b7d7e92` were checked on the `e37016e` and C assemblies.
`GenericOperationChecks` passed 740 checks and `PairOpenChecks` passed 47
open pair, 64 representation and 59 public ordering checks. A focused host
called the unchanged `ExpressionChecks` classes `LoopSubstitutionChecks.Run`
and `OrdinaryProjectionInferenceChecks.Run` (294 and 65 passes). The earlier inference
`145158e` and depth `09fee82` runs gave the same respective matrix counts.
Adding A cleared only the two header findings.
In a separate replay, adding just the loop progress change `0c05c50`
to the joint row also yielded 1,105 Verified, 9 Failing and 1 Unsupported.
That change was applied relative to its own parent `edb7f50`, isolating it
from the other changes on that base.

### Per-case results

The columns below include C. The joint column uses the two B predecessors.
The last column includes the A change. Each cell applies to every ID in
its row. All other previously verified IDs stayed Verified. There were
zero unexpected results, including all 25 required refusals and all 949
substitution and execution controls.

| Original failing IDs | Count | Inference | Depth | Joint | Joint + A |
| --- | ---: | --- | --- | --- | --- |
| `pair/{open-call,unused}/B` | 2 | Verified | Failing | Verified | Verified |
| `pair/{count,text,tail}/B` | 3 | Verified | Failing | Failing | Failing |
| `pair/paren/B` | 1 | Failing | Verified | Verified | Verified |
| `deep/{add,group}/{65,320}/direct` | 4 | Failing | Verified | Verified | Verified |
| `deep/call/{66,320}/direct` | 2 | Failing | Verified | Verified | Verified |
| `deep/branch/{17,32}/direct` | 2 | Failing | Verified | Verified | Verified |
| `access/32/direct` | 1 | Failing | Verified | Verified | Verified |
| `header/{source,pin}` | 2 | Failing | Failing | Failing | Verified |
| `deep/arity/{33,64}` | 2 | Failing | Failing | Failing | Failing |
| `layout/fields/{255,256}` | 2 | Failing | Failing | Failing | Failing |

The two [arity probes](../../Experiments/SemanticChecks/Expressions.cs) still
stop at parameter `p32` with `MS5201`. The two [wide layouts](../../Experiments/SemanticChecks/Families.cs)
reach lowering with 261 and 262 activities respectively. The 256-activity
limit has no legal cut for either plan. See [source size and representation](../specs/composition.md#source-size-and-representation).
`layout/depth/33` remains **Unsupported** with `GV2087`. It is outside the 21.

### Integration and host failures

- **Untested as one executable** for inference `46e55a8` with depth `8f49d3e`.
  Applying the two compiler deltas over C leaves conflicts in
  `Compiler/GiveGenericOperations.cs`, `Compiler/GiveGenerics.Expressions.cs`
  and `Compiler/GiveGenerics.cs`. The first pairing (`145158e` and `09fee82`)
  also conflicted in these three files. No conflict resolutions were supplied.
- **Failing build** for `145158e` with `92524d9` and C. These deltas apply,
  but `Compiler/Parser.cs(972,19)` reports `CS4032`. The synchronous
  `InvocationArguments` extracted in `7cc285c` contains `await ParseUpdateArguments(0)`.
  Taking the preceding inference revision `511c8a2` produced the joint row.
- **Failing on the process stack** under [ADR 0002](../decisions/0002-values.md#compilation-scale).
  Start a fresh Windows x64 `dotnet.exe` process for each ID. The 1.5 MiB
  stack overflowed in `DataCompiler.BindGive` before a diagnostic
  (`0xC00000FD`) on the joint and depth runs for `deep/add/320/direct`,
  `deep/group/320/direct` and `deep/call/{66,320}/direct`. The other eight
  joint recoveries and all five inference recoveries passed separately.
  On depth `8f49d3e`, `deep/call/57/direct` completed and `deep/call/58/direct`
  overflowed. The latter already passed on the larger worker at baseline.
  Each termination is a separate host finding outside the matrix totals.

## Independent probes

[SemanticRevisionChecks](../../Experiments/SemanticRevisionChecks/Program.cs)
at `f840c87`
keeps these observations outside the 1,115. Each input has a specified
value or fault. Both checked and prepared execution must produce it after
the model is written, read, written again and linked. Unexpected host
dispatch fails the check. The 141 observations below include the three
required dependency refusals.

| Filter and input | Verified | Independent expectation |
| --- | ---: | --- |
| `projection` on #11 | 16 | [Record recovery](../../Experiments/DeveloperPreview/Language.md#recover-a-record) at 31 and 32 levels. For `Make(x)` with leaves `53+x` and `40/x`, `Attempt(Make(x)).value` projected to the first leaf gives 55 for 2, 50 for -3 and Contract for 0. Direct projection gives 53 for 0. |
| `visits` on #14 | 20 | [Single and multiple carried values](../../Experiments/DeveloperPreview/Language.md#when-a-later-visit-replaces-a-value). Verify `3n(n-1)/2 + 6n`, an empty result, a required division fault and an overwritten dormant fault. Require `4n` visits for the complete nested loops and refuse one less for positive `n`, including 1,025 rows. |
| `profiles` on B inference with C | 39 | [Imported record permissions](../../Experiments/LanguageChecks/Modules.md#imported-record-elements) and [X05](../specs/execution.md#target-selection). Passing an integer field through `Echo` requires `give.module.v32`. Passing the imported record itself requires `give.module.v37` even inside another call. Check three expressions as source and modules at -7, 0 and the largest signed integer. Substituting a changed `Gauge` for each unchanged `Dial` dependency must fail at its original pin. |
| `tokens` with #12 sources | 24 | [FE01](../specs/frontend.md#acceptance-matrix). After a comment with a non-BMP symbol, `let` starts at 7 with CRLF and 6 with LF. End of file moves from 13 to 12. Expect one binary node over tokens [6,9) with two children. The supplied semicolon at token 8 still spells `2` but must report `atom` at 70003, width 1. Check the original stream again. |
| `text` with #16 sources | 42 | [Scalar text](../../Experiments/TypesBcl/ScalarText/README.md) and [binary operations](../../Experiments/TypesBcl/Binary/README.md). Test UTF-16 boundaries, CRLF, a split surrogate, exclusive span ends, a UTF-8 continuation, a truncated scalar, an empty slice, exact and short capacities, and `AB` decoded as U+4241 or U+4142 according to byte order. |

**Failing** on the reference for `projection`. Eight observations at 31
levels passed. At 32 levels the reference stopped before execution with
`Record nesting exceeds 32 levels.` C alone and the joint row also passed all 16.
`visits` and `profiles` passed on the reference too. Those are regression
controls. Unknown filters and missing source arguments returned exit code 2.

## Focused draft checks

All 14 listed drafts were inspected against their base and checked from
isolated exports. **Verified** below is limited to the selected observations.
The selectors after executable names are literal arguments. Each executable
is the corresponding Release DLL under `Experiments`. Whole PRs and other target combinations remain outside the evidence.

| Draft and revision | Check | Observation |
| --- | --- | --- |
| #11 `3c6a1f7` | `projection` and `SemanticChecks --strict --filter pair/ --filter layout/ --filter header/ --filter access/ --filter reject/` | Verified projection. Matrix subset 92 Verified, 11 Failing and 1 Unsupported, including both wide lowering failures. |
| #12 `053442d` | `tokens` against the typed lexer, assembler, parser and token fixtures | Verified the 24 observations above. See the combined failure below. |
| #14 `2d55b8a` | `ScalarActivationChecks --block-state` and `SemanticChecks --strict --filter block/ --filter iterate/ --filter demand/ --filter read/` | Verified 3,680 loop checks, 6 delayed page totals, 21 live-set samples and 77 matrix cases. |
| #15 `9158b52` | `FrontendChecks --filter construction,editing,incremental,semantics,recovery,regression` and `SemanticChecks --strict --filter header/ --filter reject/ --filter pair/ --filter block/` | Verified 15,502 service checks, navigation and recovery groups. Matrix subset 101 Verified and 6 Failing. Both headers were Failing on `25346f1` and Verified on `9158b52` with namespace `Transit`, import `Kit` and 7 giving 8. |
| #16 `321bd37` | `text` with source and binary libraries | Verified 42 observations including the distinct Contract and InvalidValue faults. |
| #17 `b216fe7` | `py -3 -IB Experiments/NumericHost/publish_paths.py` and `Library/Monad.Library.dll test`, then `OfflineKit/target_checks.py` function `console_streams` | Verified 11 simulated SDK path tests, 13,464 three-way CIL checks and 512 concurrent calls. At `99a3675` the emitted CIL sample passed six redirected stream cases and private Windows console checks with code page 437. The `b216fe7` follow-up changed a check and documentation only. Native AOT deployment and missing linker behavior Untested. |
| #18 `ac3c314` | `node Experiments/NumericWasmChecks/typed.cjs` | Verified 83 Wasm modules across records, writers, arrays, transforms, maps and segments. Exclude 72 reference-only map cases from Wasm coverage. |
| #20 `a26d718` | `WorkerChecks --admission` | Verified withdrawal with zero unexpected visits, survivors in order `[Overflow,6858]`, 1 and 2 active lanes and 8 handoff races per mode under [X09 and X10](../specs/execution.md#observable-execution). |
| #21 `0a950b0` | `DictionaryExamples --filter pairs` | Verified 41 ordered pair checks including reversed keys and fallback. |
| #22 `8f991c2` | `PipelineChecks --records` and `PipelineChecks --writers` | Verified generated CIL record and writer exports. Record exports also passed with `DOTNET_EnableHWIntrinsic=0`. |
| #23 `aefd57c` | `py -3 -IB Experiments/SyntaxGeneration/check.py --no-build --filter syntax`, then `optional` and `scale` with fresh output directories | Verified 25 structural cases, 244 visits, 29 required refusals, 20 rejected schemas, 13 token and trivia comparisons, 18 grouping cases and 4 optional slot cases. Checked and prepared depth 1,024 and width 2,048, including quota refusals. |
| #24 `a3c713d` | `node Experiments/ConsolePortable/contracts.mjs`, `node Experiments/PlanWasm/boundaries.cjs` and `Apps test` | Verified signature, memory and startup refusals before effects, graph bounds, invalid edges and unsupported operations. |
| #25 `a0d5c23` | `AcceleratorChecks --filter recovery`, then `placement`, `grouped` and `diagnostics` | Verified 340 recovery, 750 placement, 38 grouped and 50 diagnostic checks under [X16 to X18](../specs/execution.md#hardware-and-recovery). Physical device execution Untested. |
| #26 `c170c16` | `SelfHosting/Binding/BinderChecks --filter controls` | Verified 114 controls alone, including 79 required refusals and 22 checked calls. Earlier `f2d26b0` and `3d30ffb` passed 53 and 95 controls respectively. Candidate execution parity Untested. |

### Combined frontend and binder

**Failing** before the first of the 114 controls at `c170c16`. Start with #12's
`Experiments/SelfHosting`, add #26's `Experiments/SelfHosting/Binding`
and keep `examples/collections/Stack.gv` and
`Experiments/TypesBcl/ScalarText/Positions.gv` from that checkout.
From the export root run the same `BinderChecks --filter controls` as for
#26 alone. `BinderChecks.Bootstrap` fails while creating the component.

```text
Experiments/SelfHosting/Binding/BinderModel.gv(1,1): error GV4011: Import 'Frontend.Lexer' directly for the collection record 'Stream'.
```

For `f2d26b0` the same transition from 53 passes to bootstrap failure occurred with
the reference compiler and with the joint predecessors plus A and C.
At `3d30ffb` and `c170c16` the reference compiler again failed in
bootstrap, now at `ParseWithContext`.
The checked behavior is the [component boundary](../specs/composition.md#comp-04-identify-the-first-failing-boundary).
This isolates an integration issue. No controls reached the combined binder.

### Other combined checks

- **Verified** #20 admission using #14's `Monad.MapExecution`.
  Both runner modes retained zero unexpected visits and the same survivor order.
- Combine the independent `Experiments/Library` changes at #17 `d7c3ee5`,
  #18 `ac3c314`, #22 `8f991c2`, #24 `a3c713d` and #25 `471d762` plus the
  #24 Console resource. Each selected file belongs to one revision. The
  combined library built without warnings. **Verified** its library tests,
  record exports, writers and both accelerator filters.
- **Failing** #18 `NumericWasmChecks --records` with that combined library.
  [VariableWords.cs](../../Experiments/NumericWasmChecks/VariableWords.cs)
  replaces `octet != 0` with `octet != 1` in memory in `Give.Binary.DecodeVar`,
  links `public VarUInt64 main(bytes b) { return ReadVarUInt64(b, 0); }`
  and calls `NumericWasm.EmitRecord`. #18 alone refuses this program.
  The combined library and the smaller #18 + #22 combination each
  returned an image. The original control failed with
  `Expected GV3010 before emission.`

**Verified** for five independent runtime samples on each emitted decoder.
Under [X02 and X03](../specs/execution.md#target-selection), validate the
image, put the bytes at memory offset zero and call `run(0n, length)`.
On #18 + #22 and the five-draft library, the original 238-byte and changed
2,989-byte images both validated. The return tuple is status, value and next
offset. A failed `Require` returns Contract (4) and empty result cells.

| Decimal bytes | Original `octet != 0` | Changed `octet != 1` |
| --- | --- | --- |
| `128, 1` | `0, 128, 2` | `4, 0, 0` |
| `128, 0` | `4, 0, 0` | `0, 0, 2` |
| `1` | `0, 1, 1` | `0, 1, 1` |
| `128` | `4, 0, 0` | `4, 0, 0` |
| `255, 127` | `0, 16383, 2` | `0, 16383, 2` |

The changed condition rejects a second byte of 1 and accepts 0. The first
byte can still finish the word unconditionally. This is a disagreement
about which models must be refused. The sample supplies no evidence of
a wrong decoded value. The failing refusal remains in place.

## Reproduce the checks

Use Windows x64, .NET SDK 10.0.302, runtime 10.0.10, Node 26.7.0,
Python 3.15.3 and Release outputs.
Keep the source inputs at their recorded commits with repository LF endings.
Each draft was compared to the common reference with `git diff` and exported
with `git -c core.autocrlf=false archive`. For combined rows, start with
the lowering commit in an isolated Git index and object directory. Apply
`git diff --binary --full-index` from the reference to each additional
revision with `git apply --cached --3way` in model, inference, depth and
frontend order, omitting absent inputs. Stop at any conflict. The projection
includes `Compiler`, `Contracts.cs`, `Format.cs`, `Frontend.cs`,
`Experiments/{Runtime,MapExecution,Computation,ConsolePortable}` and
`Experiments/RecordRunner/UnixOutput.cs`.

Use the [existing matrix build](area-k-semantic-capability-matrix.md#reproduce-a-result)
and [revision project](../../Experiments/SemanticRevisionChecks/SemanticRevisionChecks.csproj).
The runs reused restored framework assets and built only changed projects
against the selected Release dependencies. Isolated draft test builds used
temporary MSBuild references to those binaries. For each matrix replay,
copy the test output to its own directory, replace the four `Monad.*`
assemblies with the candidate set and check the test DLL is byte-identical
to the reference harness. No expected hashes or fixture pins were replaced.

```powershell
dotnet build $project --artifacts-path $out --no-restore --no-dependencies -c Release -m:1 -nr:false -p:UseSharedCompilation=false -p:ConcurrentBuild=false

dotnet $matrix --strict --filter pair/ --filter layout/ --filter access/ --filter header/ --filter deep/
dotnet $matrix --strict --filter reject/
dotnet $matrix --strict --filter sub/ --filter chain/ --filter demand/ --filter read/ --filter block/ --filter iterate/ --filter import/ --filter product/ --filter family/

dotnet $revision --filter projection
dotnet $revision --filter visits
dotnet $revision --filter profiles
dotnet $revision --filter tokens --source $frontendRoot
dotnet $revision --filter text --source $textRoot
```

`$matrix` and `$revision` are the two test DLL paths for the selected
candidate. `$frontendRoot` and `$textRoot` are the #12 and #16 exports.
The three disjoint matrix filters cover 141, 25 and 949 IDs. The first
command exits 1 when failures or unsupported cases remain. The other two
exit 0 on each candidate. To reproduce a process termination, run
`dotnet $matrix --strict --process-stack --filter deep/call/58/direct`
in a disposable process. Change only the ID to check another host case.
