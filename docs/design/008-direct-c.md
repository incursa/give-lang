# Preserve direct C generation for later

## Status

Parked

## Reason

The experiment showed that a Console application could become a standalone
executable without embedding the checked evaluator. It also introduced a second
native compilation path selected by source shape. That made dependencies and
behavior harder for developers to predict.

[ADR 0001](../decisions/0001-compilation.md) limits active target selection to
CIL, Native AOT through CIL and WebAssembly. Preserve the experimental source
and its historical tests (`Experiments/OfflineKit/Tool/NativeC`).
Keep direct C emission, automatic Clang selection and associated distribution
requirements outside active builds, templates, help and kits.

## Reconsideration

Reopen only with a specific unmet deployment requirement and an architecture
decision on target choice, parity, support and maintenance cost. Ordinary native
linking inside the selected .NET Native AOT toolchain is unaffected.
