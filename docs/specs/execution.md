# Execution and deployment requirements

[Compilation](../decisions/0001-compilation.md) · [Ordering](../decisions/0003-execution.md) · [Verification](../decisions/0004-verification.md) · [Placement](../decisions/0005-placement.md)

Use these checks when changing an affected path. Report the actual program,
target, inputs and observed coverage. Existing examples are starting points.
They do not certify untested combinations.

## Target selection

| ID | Test | Required result |
| --- | --- | --- |
| X01 | Compile a pure calculation, then an interactive caller of the same library, with each explicit selection | Preserve that selection. Identify unsupported capabilities before output. No implicit alternative or embedded evaluator |
| X02 | Give the target compiler an independently verified model without source | Honor the same obligations. Reject malformed types, dependencies or unsupported versions before execution |
| X03 | Inspect artifact identity and dependencies | CIL has the promised signatures. Native AOT consumes the matching CIL. Wasm exposes the declared imports and exports. Record required runtime, machine baseline and host separately |
| X04 | Ask for a missing or unsupported target, or direct C output | Explain the refusal. No compiler for another target starts. Existing output is untouched |
| X05 | Change a private library constant and rebuild | Revalidate exact inputs. Reject a stale pin. Old output keeps its old behavior. A fresh build uses the new value |

Print shop (`Experiments/OfflineKit/Native.md`) is the small common control.
The application checks (`Experiments/OfflineKit/application_checks.py`) cover
target selection, refusals and comparison with the checked runner.
Use the same `Rates.gv` and `Kiosk.gv` with `compile --target cil`,
`compile --target aot` and `compile --target wasm`. For 13 labels expect
160 cents. A negative count must yield Contract, 322122541 must yield Overflow
and malformed input must yield InvalidValue. Check the exact prompt prefix,
status and remaining input. The checked player is a separate comparison.
Repeat with a numeric program and [independently authored model](../../Experiments/ModelLanguage/README.md).
Report a missing workload separately from an incorrect result.

### Compiler command migration

Apply X01 to X05 to both [compiler entry points](../decisions/0001-compilation.md#command-compatibility).
These are acceptance cases for the migration.

| Case | Expected observation |
| --- | --- |
| Compile a price calculation from source and then from its exported model without source files | The same verified model identity, advertised API, results and faults for each supported selection. Compare a separately authored equivalent model by behavior. Different model bytes can have different digests |
| Select `cil,wasm` on the numeric example | One model digest. Preserve `GiveNumeric.dll`, `GiveNumeric.wasm`, the managed `Run` signature, `run` export and both image digests in the existing metadata. Exercise both artifacts |
| Select the pair on a CIL-only pipeline or induce a failure after staging one output | Refuse the unsupported selection before emission or discard the failed staged build. Publish neither output. Preserve a preexisting destination |
| Omit the selection, request an unknown option, or use bare checkout `build` or `build-plan` | Nonzero exit and actionable usage for the correct input kind. Include the dual-export migration. No artifact or implicit target |
| Use the kit's checked `build`, a specialized exporter and an explicit compilation | Help and contents identify exactly which operation ran. No checked player can substitute for a requested compilation |
| Observe emitter invocations for each single-target general compilation | CIL starts no Wasm emitter, Wasm starts no CIL emitter, and AOT uses the corresponding CIL without generating Wasm |
| Compare the [existing numeric host manifests](../../Experiments/NumericHost/check.py) and [HTTP package](../../Experiments/Web/check.py) for the same eligible model | Preserve both historical digests in the joint API, deploy only the selected artifact and required host files. A missing artifact or failed preparation must stop publication |

Run the cases through documented wrappers and their underlying drivers.
Verify the old numeric API with an existing consumer. Update examples and
automation in the same change that retires the old checkout spelling.

## Observable execution

| ID | Change | Required evidence |
| --- | --- | --- |
| X06 | Extract a helper, inline it or move it into a pinned library | Compare results, required checks, skipped fields, eligible starts, attempts, effects and faults. An early value may pass a call boundary while unrelated work waits |
| X07 | Place a failed check before an already-ready forwarded value in a serial region | No dependent write. Demonstrate the test catches a missing success edge |
| X08 | Select an empty loop or a rejected request with a zero divisor | No division. When demanded it fails at the original operation. A required failing constant instead fails the build |
| X09 | Hold both supplier reads, then reverse their replies | No dependence on reply speed for the winning fault or ledger order. Check distinct and shared occurrences separately |
| X10 | Cancel before admission, while queued, during a read and after dispatching a write | No queued dispatch after withdrawal. Drain admitted work, keep the original cancellation identity, distinguish acknowledgment from unknown outcome |
| X11 | Change serial boundaries or insert a competing fault | Compare the declared statement obligations and visible output prefix. Do not assume that a write in an expression can be undone |
| X12 | Cross an execution quota or truncate a recording | Signal exhaustion explicitly. A clipped history cannot fabricate a result, replay or source location. Preserve the actual terminal outcome separately |

For [Dispatch.Place](../../Experiments/WorkerChecks/Dispatch.gv), use the
[controlled schedule](../../Experiments/WorkerChecks/Dispatch.md).
One stored zero skips a read. A missing bin supplied with zero still asks once.
For bins 2 and 8 the controlled provider returns 5 and 3. The ledger receives
1279 then 773, each with total 2052, even when the second reply arrives first.
Two fresh reads of the same missing bin remain two occurrences.

Measure these independently on identical inputs.

- **Avoidance** counts dormant branches, provider calls and skipped visits.
- **Reuse** counts demanded occurrences versus computations actually run. The
  scheduled example uses three traversals for four requests and nine visits
  instead of twelve.
- **Suspension** counts unfinished I/O. Two reads can wait with one CPU worker.
- **CPU parallelism** records simultaneous evaluations with one, two and three
  workers. A worker limit is a ceiling. To claim throughput, measure elapsed
  time and process CPU separately.
- **Publication** compares attempted and confirmed operations in resource
  order, including partial success on cancellation.

Use [loop admission checks](../../Experiments/TranslationChecks/LoopAdmission/README.md)
to catch illegal early starts even when the final result happens to agree.
A shared budget admits overlap only when a justified bound preserves spending
order. Otherwise retain the dependency. Start a ready successor without waiting
for unrelated work. Preserve an empty path and a zero divisor.

## Hardware and recovery

| ID | Challenge | Required result |
| --- | --- | --- |
| X13 | Proved bit counting, duplicate bit positions, partial vector and hardware disabled | Match the portable result. Refuse the unsound shortcut. Never execute an instruction unavailable on the deployment machine |
| X14 | Compile on a different machine from the destination | Honor the declared CPU baseline. Verify guarded dispatch or an explicit feature requirement and compare AOT with the same CIL |
| X15 | Give a reduction negative inputs, a cross-field dependency or an unsafe intermediate | Require a valid order-independent proof before regrouping. Otherwise preserve ordinary execution |
| X16 | Change size, input distribution and available devices between invocations | Compare CPU-only, device-only and mixed runs where available. Retain one model identity and record placement and transfer costs separately |
| X17 | Lose a device after a partial batch | Drain, preserve only verified complete independent partitions, recompute missing pure work at most once within budget, publish once |
| X18 | Inject bad status, disagreement, cancellation, an exhausted budget or a failed output stream | Fail without replaying an effect, reissuing visible output or masking a disagreement with a CPU answer |

The typed row checks (`Experiments/ArrayChecks/BatchBounds.cs`),
CPU fusion examples (`Experiments/ArrayFusionChecks/CpuFusion.md`),
Metal experiments (`Experiments/MetalHost/Grouped.md`) and
signed arithmetic obligations (`Experiments/TranslationChecks/Grouped/README.md`)
exercise distinct parts of this policy. Require a matching independent calculation,
a deliberate negative control and a known failure boundary for each new rule.

## Evidence to retain

For a changed rule, record the original and transformed model, applicable proof
premises, build and tool versions, execution mode, input and expected observation,
actual result, rejection or counterexample. Link the relevant requirement ID.
Preserve a small regression. Compare source and pinned inputs and rerun the
independent control. Keep measured speed, structural work reduction, memory and
proof scope separate. See the [verification record](../../GIVE_PROGRESS.md).
