# Comparing legacy Give projects with v3

Use this report when deciding whether a legacy project can keep its source
unchanged on v3. The report never edits a project, writes a migration, or
executes a generated program. From the checkout root with .NET 10 and
Python 3.10 or newer, run

```sh
dotnet build Experiments/Library -c Release -m:2
python3 -B Experiments/LanguageChecks/test_migrate.py
python3 -B Experiments/LanguageChecks/migrate.py \
    Benchmarks/LogScan/LogScan.gv \
    Benchmarks/Jq/Case.gv.json \
    Benchmarks/Discovery/Frames.gv
```

The example intentionally exits 1. All three existing v1 manifests need
review. LogScan's map and all four Jq stages use wrapping arithmetic in their
legacy plans. On v3 the same source emits checked arithmetic. In Frames the
predicate and filter also change to checked, while `CheckedMap` stays checked.
These are differences in permitted behavior, even if a particular benchmark
input never overflows.

## Reading the report

Supply one or more legacy `.gv` or `.gv.json` paths. Older `.give` spellings
are accepted too. Use `--compiler PATH` for a separately built
`Monad.Library.dll`. The report reads a sibling source and its manifest once,
captures their SHA-256 digests and creates two isolated temporary projects.
One gets the exact legacy manifest and the other a v3 manifest. Both use the
same source bytes and the same compiler's `project-plan` command. When no plan
is available, `project-check` distinguishes rejected input from a successful
binding without executable output.

The JSON document uses `give.migration.v1` and returns one entry per project
in argument order. The `legacy` and `give` entries include acceptance plus
the wire schema, stage modes and SHA-256 of complete compiler stdout when
available. This includes the final newline. A failed emission shows its first
diagnostic line. The comparison uses the actual bytes. Digest equality,
similar-looking code and agreeing sample results do not prove equivalence.

| Status | Meaning |
| --- | --- |
| `equivalent` | Both emitted byte-identical plans for a recognized records or segments format. |
| `changed` | Both produced plans and any bytes differ, including a wire-format change alone. |
| `unsupported` | A valid legacy program lacks a comparable plan, the v3 target rejected it, or an unknown identical format needs review. |
| `invalid` | The legacy compiler rejected the input. |
| `error` | An input, file or tool problem prevented comparison. |

Exit 0 means every comparison is equivalent. Exit 1 means a manual decision
is required. Exit 2 means at least one comparison was invalid or errored.
Other projects still receive their own rows. Equality holds for this compiler
and plan boundary only. Runtime bindings, host revisions and external effects
can still differ.

Legacy integer, Text and Data entry points can bind without a portable
`project-plan` result. The report marks these unsupported even when the v3
side emits a plan. A first v3 diagnostic identifying a host read or write
flags an effect for review. It is a hint, not an exhaustive inventory of
effects. Review the original permissions and host contract separately.

For collection projects, inspect each `stageModes` entry in order. A v1
project can emit several wire versions, including an explicit checked map.
If wrapping was deliberate, v3 supports `WrappingMap`, `WrappingFilter` and
`WrappingCountWhere`. Choosing checked behavior or making wrapping explicit
requires a separate source review. Record and test that decision before
changing the original manifest.
