# Area K integration and browser verification

This is historical evidence from 2026-12-29 for Thread 1. The
[baseline matrix](area-k-semantic-capability-matrix.md) records each
specification rule, source pair, diagnostic and expected result. The
[earlier checks](area-k-semantic-round-2.md) used two separate Area B
predecessors. This replay used the combined revision. The revision IDs identify the original runs. Source links open the corresponding files in this checkout.

## What changed in the 21 failures

| Compiler inputs | Verified | Failing | Unsupported | Original failures resolved | Complete comparisons |
| --- | ---: | ---: | ---: | ---: | ---: |
| Baseline `a64249e` | 1,093 | 21 | 1 | 0 | 16/22 |
| Integration #32 at `2b157b0`, `6d535cc` and `7312c8b` | 1,095 | 19 | 1 | 2 | 16/22 |
| `6d535cc` or `7312c8b` plus Area B `4aad663` | 1,110 | 4 | 1 | 17 | 22/22 |

PR #32 advanced to `ad2ca74` during verification. The compiler, runtime,
map execution, computation and linked source files used by this matrix
are byte-identical to `7312c8b` in Git. I also built and tested the
new browser sources from `ad2ca74` as described below.

The Area B row covers two isolated builds. The 15 additional passes
belong to the combination. Both inputs changed `Compiler/DataCompiler.Blocks.cs`.
The Area B diff through line 159 applied cleanly to a fresh copy of the
integration file, whose changes start at line 257. A reverse applicability
check also passed. The other Area B inputs came from its published tree.
I checked the 143 compiler source paths for `7312c8b` and the 146 paths
in the combined build against the Git trees.
No implementation changes are part of this evidence.

The [comparison protocol](../specs/semantic-probes.md#run-the-comparison)
requires both sides to meet their own expected observations. I replayed
the unchanged [cases](../../Experiments/SemanticChecks/Pairs.cs) and
checked all 44 IDs. These rows use `pair/<name>/A` and `pair/<name>/B`.

| Comparisons | Integration | Integration plus B |
| --- | --- | --- |
| `method`, `recovery`, `static`, `returned-field`, `call-local`, `fold`, `nested`, `contract`, `ensures`, `static-body`, `lambda`, `member`, `operator`, `product`, `field`, `loop` | Verified | Verified |
| `open-call`, `unused` | A Verified, B Failing `GV2082` | Verified |
| `count`, `text` | A Verified, B Failing `GV2138` | Verified |
| `tail` | A Verified, B Failing `MS5110` | Verified |
| `paren` | A Verified, B Failing `MS2010` | Verified |

The [generated cases](area-k-semantic-capability-matrix.md#generated-types-depth-and-width)
exercise [substitution and representation limits](../specs/composition.md).
The two header checks consume an edited source or changed module pin.
All 949 substitution and execution controls and 25 required refusals passed
in each replay. The first strict filter group exits 1 while any failure remains.

| Other original findings | Integration | Integration plus B |
| --- | --- | --- |
| `header/{source,pin}` | Verified | Verified |
| `deep/{add,group}/{65,320}/direct`, `deep/call/{66,320}/direct`, `access/32/direct` | Failing `MS2010` | Verified |
| `deep/branch/{17,32}/direct` | Failing `MS2012` | Verified |
| `deep/arity/{33,64}` | Failing `MS5201` at `p32` | Failing at the same parameter |
| `layout/fields/{255,256}` | Failing at 261 and 262 activities | Failing at the same 256-activity limit |
| `layout/depth/33` | Unsupported `GV2087` | Unsupported `GV2087` |

The array nesting limit is outside the 21. A separate **Failing** host check remains
outside all 1,115 IDs. The matrix uses a 16 MiB worker. On Windows x64
with `6d535cc` plus `4aad663`, `--process-stack` passed at 57 calls and
terminated with stack overflow (`0xC00000FD`) at 58. Run each depth in
its own process. A successful large-stack run cannot certify this host path.

## Typed stream handoff

[COMP-04](../specs/composition.md#comp-04-identify-the-first-failing-boundary)
requires identifying the failing consumer. I used #26 `c170c16` and #12
`053442d`. The combined fixture takes #12's frontend and #26's
`Experiments/SelfHosting/Binding`. I checked the consumed sources against
the published blobs. These results hold with the baseline compiler and
with `2b157b0`, `6d535cc` and `7312c8b`, except where a row names
specific compilers.

| Check | Result |
| --- | --- |
| `BinderChecks --filter controls` on #26 alone | Verified 114 controls, including 79 required refusals and 22 checked calls |
| Same command on the original pair | Failing at bootstrap, zero controls reached. `BinderModel.gv(1,1)` reports `GV4011` requiring a direct import of `Frontend.Lexer` for `Stream` |
| Binder owner's combined `16de54f` | Failing one of 126 controls. Bootstrap succeeds, 125 pass, including 87 expected refusals. `SignatureState` requires parser width below 64 |
| Binder owner's follow-up `5fefb68` | Verified all 164 controls on `a64249e` and `7312c8b`, including 112 expected refusals and 23 checked calls. Maximum parser width is 62, binder width 55 and signature width 35 |
| [Streams](../../Experiments/SemanticRevisionChecks/Program.cs) against #12 | Verified 18 observations on each integration revision. Direct and stored projections agree with hand-counted token totals. Both bad callers fail at the expected source positions |

Use this minimal `Reader.gv` with #12's stack, text positions, lexer and
assembler sources to isolate the import and result shape.

```give
namespace Reader;
import Frontend.Assemble;
public int Size(string s){return Count(Tokens(s).tokens);}
```

The missing import gives `GV4011`. Add `import Frontend.Lexer;` and change
the body to `var rows=Tokens(s);return Count(rows);`. That gives `MS5108`
at `rows` because the value is a record. With both imports, count
`stream.tokens` instead. Empty input and a comment alone each produce one
end token. `a+b` gives four tokens and `let x = 42;` gives six.

For `16de54f` I inspected the retained `BlockState` input counts separately
on the baseline. `Frontend.Binding.ReadDeclarations` step 123, `Methods`
step 77 and `Variants` step 76 each use 64 fields. The binder maximum is
54 and `BindSignatures` uses 35. The model allows 64. The test requires
headroom. The follow-up retained that assertion and passed it. Candidate execution
parity remains **Untested** by this filter.

## Plan and emission boundaries

- **Verified** [IdentifierChecks.Run](../../Experiments/SemanticRevisionChecks/IdentifierChecks.cs)
  made 23 observations against each integration revision. The
  [plan constructor](../../Experiments/Computation/Plan.cs)
  must preserve the identity of ordered resources before execution.
  An unmatched surrogate must fail at the exact UTF-16 index in an
  activity name, type or resource during construction, and in an export
  name during writing. The valid keys U+FFFD, U+1F30D and `?` retain
  separate predecessors after reopening. The baseline fails the first
  malformed name at index zero.
- **Verified** the unmodified `PlanBoundaryTests.Test()` on all three #32 revisions.
  It reported 305 matching graphs, 615 matching rejections, 57 forged
  plans and 267 malformed inputs rejected on each. The five
  [revision filters](area-k-semantic-round-2.md#independent-probes)
  verified 16 projection, 20 visit, 39 profile, 24 token and 42 text
  observations on each.
- **Failing** `NumericWasmChecks --records` on `6d535cc`. The unchanged
  [decoder mutation](../../Experiments/NumericWasmChecks/VariableWords.cs)
  changes `octet != 0` to `octet != 1`. The runner raises
  `Expected GV3010 before emission.` Keep the refusal test intact while
  the target owner distinguishes general lowering from the specialized
  decoder. See the [smaller reproducer](area-k-semantic-round-2.md#other-combined-checks).

  The `--writers` control exited 0. The unchanged `typed.cjs writers`
  validator passed eight writer modules and 425 checked, CIL and Wasm calls,
  including capacity and overlap.

## Browser compiler

The [independent runner](../../Experiments/SemanticRevisionChecks/browser.mjs)
checks actual compiler outputs in Node 26.7.0. It uses fixed examples
and hand-calculated values, status codes, traps and UTF-16 positions.
Neither an expected module digest nor a reference compiler supplies the
answers. Per [ADR 0006](../decisions/0006-evidence.md), the reference
compiler bootstrapped the Give compiler package. The hosted path used two
Wasm entries and a JavaScript value host. The standalone path used one
import-free compiler module with an adapter for text and bytes. Give
source went into each compiler. Node instantiated the resulting programs.

**Verified** every row below in both modes on integration #32 at
[`ad2ca74`](../../Experiments/SelfHosting/WasmCompiler/BrowserTarget.cs)
and separately on Give `8907c4c` with backend `6e8b4c2`. For #32 I
used the compiler from `7312c8b` to bootstrap the nine Give sources and
the target and loaders from `ad2ca74`. The counts are per mode and
revision. Each run covers 18 successful compilations, 13 source refusals
and 63 calls. The import-free program must export
exactly `main` and `run`. On a fault, `main` traps and `run` returns
the expected status and zero. A source refusal must publish no program.
The [execution checks](../specs/execution.md#observable-execution)
and [frontend acceptance matrix](../specs/frontend.md#acceptance-matrix)
supply the observations.

| Filter | Accepted | Refused | Calls | Independent checks |
| --- | ---: | ---: | ---: | --- |
| `core` | 6 | 2 | 26 | X03, X06. Grouping at the signed maximum, division overflow, invalid shifts, demand on one of two fields, nominal record identity and Boolean argument type |
| `edits` | 3 | 6 | 4 | FE01, X03. Missing operand after a non-BMP comment, CRLF versus LF, unresolved name, arity, empty source, edit and reopen. Check the old module again. Reject a truncated program and bad arguments. The standalone adapter must also refuse lone surrogates |
| `records` | 5 | 3 | 15 | COMP-01, X06. Select a returned field directly, via a local or after a swap. A saved value retains its deferred error after an overwrite. Wrong nominal result, wrong assignment and unknown binding must fail |
| `loops` | 4 | 2 | 18 | X06, X08. Explicit and extracted nested sums, no visits, demanded versus overwritten division, index scope and assignment type |

For `loops`, inner iteration `j` adds `i-j` for `0 <= j < i`.
The totals at bounds `-2, 0, 1, 2, 4, 6` are `0, 0, 0, 1, 10, 35`.
The two-loop form and the extracted helper have the same obligation.

**Regression control.** On hosted `403615f` with `c77f4f3` the first two
filters passed, but returning a record was **Unsupported** at the first
`records` producer. On `56840b4` the same producer, saved values, swaps
and refusals passed. Both modes passed all four filters on `961c362`.
On `8907c4c` I used the unchanged
[artifact driver](../../Experiments/SelfHosting/WasmCompiler/BrowserTarget.cs)
with the standalone target enabled. The source inputs were `Stack.gv`,
`Positions.gv`, `Lexer.gv`, `Assemble.gv`, `Parser.gv`, `Digit.gv`,
`Wasm.gv`, `Compiler.gv` and `Browser.gv`. The package was serialized and
read back before emission.

**Untested** here are the browser tab, worker lifecycle, site integration
and a deployed tool. This sample does not establish full language support.

## Replay

I used Windows x64, .NET SDK 10.0.302 and runtime 10.0.10. Use separate
source exports, a restored Release build and one MSBuild worker.
`$matrix` is the unchanged `SemanticChecks.dll` from `6b1077f` next to
the selected compiler, computation, runtime and map execution assemblies.
`$checks` is `SemanticRevisionChecks.dll` from this change with those
dependencies. `$frontend` denotes the #12 export and `$integration`
the `2b157b0` source export for the `text` filter across compiler
revisions. The builds used `--no-restore` and no shared
compiler server. I used `-m:1` for MSBuild and `-parallel-` for direct
SDK test drivers. The evidence uses original compiler sources and unchanged
expected outputs. Only `--show` prints all successful non-pair IDs.

```powershell
dotnet $matrix --strict --show --filter pair/ --filter layout/ --filter access/ --filter header/ --filter deep/
dotnet $matrix --strict --filter reject/
dotnet $matrix --strict --filter sub/ --filter chain/ --filter demand/ --filter read/ --filter block/ --filter iterate/ --filter import/ --filter product/ --filter family/
dotnet $matrix --process-stack --strict --filter deep/call/57/direct
dotnet $matrix --process-stack --strict --filter deep/call/58/direct
dotnet $checks --filter identifiers
dotnet $checks --filter streams --source $frontend
dotnet $checks --filter tokens --source $frontend
dotnet $checks --filter text --source $integration
foreach ($name in 'projection','visits','profiles') { dotnet $checks --filter $name }
```

Run `dotnet $binder --filter controls` from each fixture root, using
the binder driver from the revision being checked. Run
`dotnet $numeric --records` and `dotnet $numeric --writers` from the
integration export. From the same root run
`node Experiments/NumericWasmChecks/typed.cjs writers` against the
Release output. For the plan boundary check call
`Monad.PlanBoundaryTests.Test()` from a driver alongside the original
`CompilerTests/PlanBoundaryTests.cs`.

For the browser checks, use a trusted directory of matching artifacts
built as described in the
[compiler experiment](../../Experiments/SelfHosting/WasmCompiler/README.md#compile-the-compiler-to-webassembly).
The common loader is `playground.mjs`. Hosted checks require
`compiler.wasm`, `offset.wasm`, `compiler.mjs` and `BrowserWasm.mjs`.
Standalone checks require `give-compiler.wasm` and
`BrowserWasm.Standalone.mjs`.

```powershell
$js = 'Experiments/SemanticRevisionChecks/browser.mjs'
foreach ($filter in 'core','edits','records','loops') {
    node $js --filter $filter --artifacts $artifacts
    node $js --filter $filter --artifacts $artifacts --standalone
}
```
