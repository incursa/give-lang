# ADR 0008. Use Give identifiers across tools and saved formats

**Accepted.** [Delivery design](../design/007-delivery.md) · [Compiler command contract](0001-compilation.md#command-compatibility)

## Decision

Use Give for the compiler, runtime and development tools. Project files,
assembly references, namespaces and MSBuild properties use the Give name.
The editor uses the `give` language ID and the `incursa.give-research`
extension ID. The same prefix identifies protocols and saved schemas, for
example `give.computation.v8`.

This is a compatibility break with the older MonadSharp and Monad names.
Keeping compatibility aliases would give one model multiple serialized
identities and would require every reader and host to recognize both.
Version numbers describe the shape of a document within its schema family.
Use the full schema identifier to decide which reader to call.

## Migration

- Rebuild projects with the [Give targets](../../Experiments/BuildIntegration/Give.targets)
  and update assembly references and imports. Regenerate host adapters and
  rebuild the CLI, editor, runtime and offline kits together.
- Install the [Give extension](../../Experiments/Editor/README.md). Update editor
  settings, command bindings and debug configurations to the new IDs.
- Regenerate saved models, modules and packages from their original sources.
  Recalculate pins and review grants against those regenerated files. Changing
  a string inside an existing package invalidates its recorded identity.
  Keep the original toolchain with any artifacts that cannot be regenerated.

The [numeric exports](../specs/execution.md#target-selection) keep their
established file names and signatures. The language semantics, command
target choices and data layouts stay the same. [Captured measurements](../../Benchmarks/History/README.md)
retain the original input bytes, names and hashes for reproducible replay.

## Checks

Check saved document round trips and refusals with the
[column model suite](../../Experiments/ColumnModelChecks/Program.cs) and
[Console suite](../../Experiments/ConsoleChecks/Program.cs).
Verify the [editor manifest](../../Experiments/Editor/tests/grammar.cjs)
and run the [architecture checks](../../Experiments/Architecture/check.sh)
on a clean checkout.
