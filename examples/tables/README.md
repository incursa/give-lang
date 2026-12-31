# Build a lookup table once

This page covers a byte reader. For arrays, membership and typed prices see [Publish typed tables from Give](Typed.md).

[Lookup.gv](Lookup.gv) uses 64 checked calls to `Page` to build a 4 MiB table.
Each page contains 65,536 copies of the page number. Only the byte lookup
runs after deployment.

Run this from the repository root in a trusted checkout. Each build needs
a fresh output directory.

```sh
work=$(mktemp -d)
./give check examples/tables/Lookup.gv
pin=$(./give freeze examples/tables/Lookup.gv "$work/lookup") || exit
printf '["0"]\n["65536"]\n["4194303"]\n["4194304"]\n' |
  ./give frozen "$work/lookup" "$pin" --checked
```

The first three rows return `"0"`, `"1"` and `"63"`. The last row returns
`{"ok":false,"error":"Bounds"}`. Omit `--checked` to use verified scalar proofs.
The reader still checks every unproven operation. Input is one JSON array per
line, in parameter order. Give integers and bits use decimal strings. A
character uses a single Unicode scalar. A Boolean uses a JSON Boolean.
A malformed request returns `InvalidRequest`. Frames are bounded to 65,536
UTF-16 units, excluding the line feed.

## What runs at build time

```gv
private const FrozenBytes Codes = FreezePages(64, Page);
```

The first operand is a closed `int` expression. The second names a local
top-level function with the signature `bytes Page(int index)`. Each
nonnegative index below the count is passed to that function once in
ascending order. The result is the concatenation of the pages, which can
differ in length. A zero count still checks the producer and its closure.
The count and every declaration are checked even when `main` ignores them.

A producer can call other checked Give functions, use local loops and return
ordinary owned `bytes`. Every page retains the existing 1 MiB owned value
limit. A producer cannot load tables, invoke a provider, access files or
read a clock. A failed count, page, validator or quota prevents publication.
A table may be referenced repeatedly. Identical producer and count pairs
reuse one build. Distinct producers run independently and identical payloads
share one stored blob.

Each count publishes four bytes. Entering a page consumes one build visit in
addition to the visits made by its loops. All declarations share the
[constant budgets](../../Experiments/DeveloperPreview/Language.md#required-constants).
For example, a version with 256 pages of the same size needs at least
16,777,220 output bytes. Try the complete check, including the one-byte-short
case, with `python3 -B Experiments/FrozenTableChecks/build.py --large`.

## What runs at request time

A reader can take numbers, bits, characters and Booleans. It can use
`ByteCount(Codes)`, `Codes[i]`, `Codes[^1]`, `ByteAt(Codes, i)` and slices.
An invalid direct `ByteAt` reports `InvalidValue`. An invalid bracket or
range reports `Bounds`. A frozen reference cannot be returned or handed
to a mutating operation. `Retain(Codes[start..end])` explicitly produces
an owned copy, subject to the usual 1 MiB limit. No read occurs for a
branch that was skipped.

A single-state byte `foreach` can read the table or capture it in its body.
A read through an ordinary local, helper or closed lambda has the same
bounds and demand rules. Use `--iteration-limit N` on `give frozen` to bound
actual visits per request. The next visit fails with `IterationLimit`.
An earlier break can succeed on a long input. Changing this host quota
does not change compilation budgets or stored data.

## Approve the reader

The builder prints one lowercase SHA-256 value. Keep it with the trusted
build record. Give the deployment operator that value and the output
directory through independently trusted channels. Deriving the approval
from files that arrived with an untrusted deployment would defeat the
check. A digest alone does not identify who made a build.

| File | Contents |
| --- | --- |
| `reader.json` | Canonical scalar plan with one typed input record, including a bytes slot for each table. |
| `table.gtb` | Ordered typed references and unique verified payloads in the [GIVETB01 format](../../Experiments/Computation/Frozen/README.md). |
| `table.sha256` | Directory digest used while loading. The reader pin commits to this digest. |

The reader pin binds the exact canonical plan, the table digest and each
ordered typed reference. A changed page invalidates the approved pair.
Identical restored content reproduces its original pin. Approval covers
the deployed behavior and data. Archive source and build inputs separately
for provenance. The executable contains no source, build callbacks or
page-generation loop. An ordinary scalar runner expects the record as input.
Use the approved binding for deployments that supply frozen tables.

[JavaScript](../../Experiments/PipelineJS/Frozen.md) supports the same
approval and read semantics. In VS Code, [check the current buffer](../../Experiments/Editor/README.md#check-experimental-frozen-tables)
to see verified table sizes without publishing any files.

## Compile a numeric reader

After the trusted build, compile the exact approved reader and its tables.
The commands below use the variables from the first example. A Native AOT
publish also needs the local SDK packs and linker.

```sh
./give explain-frozen "$work/lookup" "$pin"
./give build-frozen "$work/lookup" "$pin" "$work/kernel"
./give publish-frozen "$work/lookup" "$pin" wasm "$work/wasm"
./give publish-frozen "$work/lookup" "$pin" jit "$work/jit"
./give publish-frozen "$work/lookup" "$pin" aot "$work/aot"
printf '2097151\n2097152\n4194304\n' | node "$work/wasm/run.cjs"
printf '2097151\n2097152\n4194304\n' | "$work/jit/GiveApp"
printf '2097151\n2097152\n4194304\n' | "$work/aot/GiveApp"
```

Each host prints `0,31`, `0,32` and `3,0`. The first two rows cross the
2 MiB boundary. The third reports Bounds. The [numeric ABI](../../Experiments/NumericHost/README.md)
takes dynamic arguments in declaration order. The source table never
occupies a caller argument. For an unsigned 64-bit argument, supply the
unsigned decimal representation. Only status zero carries a result.

The compiler checks the original program and table against the independent
reader pin before generating either target. `api.json` includes
`readerSha256`, `tableSha256`, the scalar-plan digest and both image digests.
After publication the executable needs neither the source nor the table
directory. Preserve the manifest alongside the delivered artifacts. Use
the trusted reader pin to rebuild after an edit. A pin read from the
incoming directory cannot establish trust in that same directory.

Both targets support numeric leaves and a numeric result, guarded reads,
ranges, bounded copies and one-state root byte iteration over verified data.
Storage is private. The CLR uses separate fields of at most 2 MiB. Wasm uses
fixed-size memory. Each distinct external window read by the generated code
is stored once, up to 16 MiB per window and 32 MiB in total. Inline byte
constants keep their own limits. `Retain` still checks the 1 MiB owned-value
limit when demanded, even when the lowered operation only needs the length.
Choose `give frozen` if the host must observe individual visits, impose a
per-request visit quota or execute operations outside numeric coverage.
Unsupported lowering reports `GV3010`. Excessive expansion or deployment
storage reports `GV3011`.

## Current experimental scope

This is an explicit single-file Give v3 build with a namespace and public
`main`. The sibling project is optional. When supplied, it must name the
source and use v3. The `FrozenBytes` spelling remains available to ordinary
user-defined types. Imports, table-to-table construction, general nested
reader loops, multiple carried state variables and additional host effects
are outside this path. Use the table commands for this experiment. Normal
source bundles and portable plan formats keep their old meaning. Numeric
deployment uses the explicit frozen commands above.

Default host policy admits 16 MiB per blob, 32 MiB stored, 256 MiB across
references and 64 MiB for staging. These limits are separate from the
compiler budgets and the model's structural limits. Allow extra memory for
producer work, the temporary spool, metadata and overlapping deployments.
Each loaded table keeps one private copy per unique blob.
