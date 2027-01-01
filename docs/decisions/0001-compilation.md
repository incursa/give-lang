# ADR 0001. Separate source compilation from target compilation

**Accepted.** Applies to product compilation. [Origin and alternatives](../design/001-architecture.md)

## Decision

1. **Source to model.** Accept parsed or constructed trees through the
   [shared semantic model](0007-frontend.md). Resolve the selected project, names, accessible declarations,
   library versions and types. Check effects, lifetimes and contracts. Evaluate required
   build inputs. Produce a versioned computational model and source associations.
2. **Model to artifact.** Verify the model at the loading boundary, check the requested
   target's capabilities, apply justified transformations and produce the requested
   artifact. The second stage must be able to operate without the Give syntax tree.

A model can also come from an independent producer. Preserve qualified identities,
data and guard edges, completion obligations, entry points, failure order, calls,
resource claims and borrow scopes. A source map connects an occurrence to its origin.
Stripping optional maps must leave executable meaning intact. A serialized model
cannot confer an I/O capability or certify its own optimization.

A single command may run both stages in memory. The contract does not require
flattening every library, one universal wire format or a temporary file. Existing
scalar, entry and pipeline representations cover different subsets. A transfer
between them must preserve obligations or produce a diagnostic.

## Who chooses the target

The developer selects the artifact in the command, project or build configuration.
An explicit request for several artifacts is a set of independent selections.

| Selection | Required path | Packaging concern |
| --- | --- | --- |
| CIL | Model → CIL assembly | Portable IL, .NET runtime and declared interop dependencies |
| Native AOT | Model → CIL → .NET Native AOT | Machine code for the selected deployment, including its declared CPU baseline |
| WebAssembly | Model → Wasm module | Declared imports, exports, memory requirements and a compatible host |

A missing capability must identify the requested target and unsupported operation
before publishing the artifact. An application using Console cannot select a different
backend by virtue of doing I/O. Keep a checked run, a packaged evaluator and a compiled
application distinguishable in help, errors, tests and reporting.

## Command compatibility

**Accepted migration.** This is the contract for the general compiler commands.
Check [delivery coverage](../design/007-delivery.md) and the version's help for
implemented routes.

| Input | Canonical command |
| --- | --- |
| Give source | `give compile --target TARGET PROGRAM.gv NEW_DIRECTORY` |
| Existing computational model | `give compile-plan --target TARGET PLAN.json NEW_DIRECTORY` |

Require explicit selection on both commands. The single choices are `cil`,
`aot` and `wasm`. Support the existing numeric export pair with
`--target cil,wasm`. This requests two artifacts from one verified model.
Keep the established DLL and Wasm names, public signatures, exports and joint
metadata. Validate the entire request before emission and publish it as a unit.
If either route fails, leave the destination absent or unchanged. Do not infer
other target combinations or silently emit a subset.

The prior checkout commands `build` and `build-plan` chose CIL plus Wasm for
numeric inputs and CIL alone for other supported plans. Retire both bare
forms with a migration diagnostic. Show the corresponding command above and
explain when to select `cil,wasm` to retain both outputs. Never repurpose an
old checkout invocation to produce a different artifact.

The kit's existing `give build` packages a checked player. Keep that contract
explicit and separate. A future rename to `package` needs its own migration.
Specialized exporters may keep their names when each documents a fixed artifact.
The [compatibility checks](../specs/execution.md#compiler-command-migration)
apply to help, examples, clients and the actual output.

### Existing numeric host manifests

For a single selection, `compile` and `compile-plan` invoke only the requested
emission path. AOT includes its CIL input. No single selection needs a sibling
Wasm or managed image to populate metadata.

The [numeric host](../../Experiments/NumericHost/publish.py) and
[local HTTP host](../../Experiments/Web/publish.py) have an existing joint
`give.numeric.v1` or `v2` contract where applicable. Both image digests identify
the same model. Preserve that contract by explicitly requesting the pair in
private staging for these legacy manifests only. Deliver only the selected
deployment. Neither image is a fallback for the other. Failure to prepare the
promised metadata fails publication. Changing this contract requires a versioned
manifest migration with old consumers and reproducible archives checked first.

## Reason and consequences

Choosing a backend by program shape changed deployment dependencies when a caller
added Console. A developer should be able to predict the artifact before writing
the program. The direct C and Clang path is [parked](../design/008-direct-c.md).
A platform linker used internally by Native AOT does not constitute a Give C backend.
JavaScript readers, reference evaluators and accelerator kernels are supporting
tools or execution mechanisms. They do not add choices to this list.

C# interop and the compiler implementation language are independent of this choice.
[Model contract](../../Experiments/Computation/ModelBrief.md) · [Independent authoring](../../Experiments/ModelLanguage/README.md) · [CIL](../../Experiments/Library/Cil.md) · [Wasm](../../Experiments/Library/NumericWasm.cs) · [Target checks](../specs/execution.md#target-selection)
