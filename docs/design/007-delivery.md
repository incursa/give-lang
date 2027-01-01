# Which programs can a developer ship?

## Status

Exploring

## Problem

A checked program can use more of the language than a given emitter. A
developer needs to know whether the same code can be inspected, executed,
debugged and distributed in the environment they chose.

## Direction and options

[ADR 0008](../decisions/0008-give-identifiers.md) defines the identifiers
that connect a checkout, editor, runtime and saved packages.

The [compiler command contract](../decisions/0001-compilation.md#command-compatibility)
is settled. The open question is which programs and capabilities each selected
deployment can deliver. Keep [migration checks](../specs/execution.md#compiler-command-migration)
separate from expanding target coverage.

Use a capability check over the verified model. Compare one portable subset
with explicit host extensions against independent feature checks on each target.
A common subset simplifies teaching. Explicit extensions preserve useful
capabilities without requiring every host to supply identical I/O.
The [portable BCL proposal](011-portable-bcl.md) uses Console to separate
what a target can compile from what a particular device can do.
The [duplex comparison](../../Experiments/PendingWasm/README.md#run-one-model-on-three-targets)
uses the checkout compiler with an explicit profile and a named HTTP
grant. Compare the compiled source with the independently reopened model
and check that ordinary Console callers retain their existing artifacts.

Start with an empty folder. Create an application, import a pure library, run
saved cases and inspect an actual failure. Compare [live HTTP](../../Experiments/Editor/LocalHttp.md)
with [recorded execution](../../Experiments/Editor/DEBUGGING.md). Compile the same
calculation for each selected target. Record any required host, runtime and
architecture. Repeat with a Console caller, a nested result and a provider call.

### Browser compiler and playground

Start with a source edit that changes the result. A bundled example alone can
run successfully even if the compiler never starts. Compare the checked result
with the program emitted by each [browser compiler](../../Experiments/BrowserWasm/README.md#verify).
Run a failing input and a valid input on the same instance. Check both the
numeric status and the explanation shown in the playground.

For a refused edit, compare the diagnostic span after a supplementary
character and a line break. Separate a language error from a valid program
that this compiler or host cannot accept. Then correct the source and verify
that the next run uses the new program. Repeat the [playground checks](../../Experiments/DeveloperPreview/Release.md#browser-compiler-and-playground)
against the revision packaged with the site. Track differences in that bundle
separately from differences in a development compiler.

## Questions

Which capabilities belong in the minimum portable set? How should a build expose
the first unsupported operation with its declaration and call site? Which debugger
features are available in a particular package? What can the recipient run
without a checkout, a compiler, internet access or an installed runtime?

## Graduation criteria

Publish separate evidence for source, model, checked execution, CIL, Native AOT,
Wasm, typed host calls and the tested editor package. Document reproduction from
a clean folder, supported platforms, version constraints and exact refusals.
Keep compatibility checks for an older artifact and a mismatched library.
Apply the [target checks](../specs/execution.md#target-selection) and
[release requirements](../../Experiments/DeveloperPreview/Release.md).
