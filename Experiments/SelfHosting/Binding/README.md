# Typed declaration and binding checks

[ParseWithContext](BinderSyntax.gv) and [Bind](Binder.gv) are separate Give
entries. The first reads the [assembler's typed stream](../Assemble.gv) and returns
[typed syntax](BinderModel.gv) and the file's template headers. The second
consumes a set of those trees. `ParseFile` is the single-file wrapper.
[BinderTokens](BinderTokens.gv) projects the typed lexer kinds and UTF-16
coordinates, including leading trivia and the end token. The binding grammar
and the [checkout parser](../Parser.gv) consume the same token contract.
The binder does not read a printed tree or the reference parser's output.

## Single source buffer

[BindSource](Source.gv) accepts one Give string and returns the same
`Analysis` as parsing and binding one editable document. A host can pass
a source buffer without constructing declaration or expression records.
Keep the input for interpreting UTF-16 offsets. Check `diagnostics` and
`unsupportedBodies` before using the result. Files with dependencies
need the project entry points and their peer headers.

Use `--filter source` to compare the complete typed result of both paths
for every [parser input](../ParserCases.fsx), including refusals. The
single-buffer path uses the reference host's prepared Give component.
It does not emit a module or execute in a browser.

## Standalone browser handoff

[AnalyzeSource](Source.gv) publishes the syntax and analysis together for
Give consumers. [BrowserBinding](BrowserBinding.gv) projects a decision,
source site and counts from that snapshot. It keeps the project symbol
table, type substitutions and diagnostic logic in Give. The browser
emitter accepts source text. [The adapter](binding.mjs) passes the original
unchanged string to it only after an accepted decision. A binder refusal,
a coverage gap and an emitter refusal are distinguishable. A missing or
malformed report is a transport failure.

These are two separately verified, import-free Wasm modules. The adapter
does no parsing, name resolution or lowering. The source is never
concatenated with a host program. The binder can accept constructs the
emitter does not implement. Its report does not guarantee an executable.

Use `--filter report` for direct Give, checked and prepared comparisons
with C# diagnostics. To build and execute both modules, pass a directory
containing the Give browser emitter and a directory containing the
standalone browser backend. Both are read-only inputs. The script uses
the restored Release projects and Node for Wasm execution. The emitter
must execute the generic identity, generic record and scalar option
fixtures. A binder-only acceptance is reported separately for features
outside the emitter's required set.

```powershell
$binding = 'Experiments/SelfHosting/Binding'
& "$binding/CheckBrowser.ps1" -Frontend $emitterDirectory -BrowserBackend $backendDirectory
```

Use `-UseBuiltDependencies` to reuse existing Release dependencies.
The script writes fresh images and test inputs to a new temporary
directory, or to a new directory specified by `-OutputDirectory`. Use
only trusted compiler images and backend sources.

For a browser host, wrap each module with the backend's
`createStandaloneCompiler`, then pass those two functions to
`createBoundCompiler(bind, emit)`. The returned function accepts one
string. Its `stage` indicates which module returned the result. An
accepted program has nonempty `bytes` and `offset == -1`. Inspect
`binding.status` for `accepted`, `refused` or `unsupported`. Source
locations are UTF-16 offsets and widths. The fixture sends only a bounded
summary across the module boundary.

The report starts with bytes `47 56 01` and a decision byte (0 accepted,
1 refused, 2 unsupported). Seven little-endian 32-bit fields give the
start, width, symbol count, type occurrence count, call count, unsupported
body count and diagnostic count. A refusal adds the first six-byte
diagnostic label. The standalone diagnostic export returns the same
start on refusal or incomplete coverage. A successful decision returns
-1. This format is local to the experiment.

## Larger projects

[StartProject](Binder.gv) checks every file's syntax, imports and
signatures before visiting any body. [BindNext](BinderBodies.gv) takes
the resulting immutable state, the next file number and the same ordered
documents. Keep every header, including its original file offsets and
pin status. Include the current file's complete body array and leave
other files' body arrays empty for transport. This keeps an individual
inline column from holding every expression step in the project.
A single file and the shared tables must still fit the component limits.

A batch with a missing body, an unexpected file number or a request after
completion returns `valid == false` with no published facts. For accepted
batches, use the returned `nextFile` until it equals the number of files.
Check `facts.diagnostics` and `facts.unsupportedBodies` separately. A
namespace-level refusal ends the pass in the same place as `Bind`.
Start over if a header or the file order changes.

[Project checks](ProjectChecks.cs) run checked and prepared calls,
including invalid batches. The host moves typed values between requests.
Give performs lookup, advances the symbol range and accumulates the facts.
`--filter components` compares the staged and whole-input snapshots for
the smaller projects and uses staged requests for the full compiler
project. Both paths compare against the C# reference compilation.

## Run from the repository root

Use the .NET SDK and the checkout's compiler projects. Restore
`Experiments/SelfHosting/Binding/BinderChecks.csproj` once on a fresh checkout.
After restore, a focused run is

```powershell
$project = 'Experiments/SelfHosting/Binding/BinderChecks.csproj'
dotnet build $project --no-restore -c Release -m:1
dotnet run --project $project --no-build --no-restore -c Release -- --filter controls
```

Use `--filter batches` to check project transport,
`--filter recovery` for malformed and standalone semantic controls,
`--filter products` for scalar options, results and named handlers,
`--filter generics` for template applications and imported stack calls,
`--filter operators` for precedence, `--filter bodies` for scopes, patterns,
casts and indexing, or `--filter parser` for the
[parser inputs](../ParserCases.fsx). `--filter controls` includes recovery,
operators, products, generics, bodies, signature state, project headers,
visibility, call and snapshot checks. Use `--filter components` for increasing sets of compiler sources,
`--filter self` for the complete project including the source and browser reports,
`--filter corpus` for the example and parser inputs, or `--filter all` to
run all the checks, including the single-buffer entry. A mismatch makes
the process fail. Run the
[checkout fixture](../README.md) separately for lexical and full token
comparisons. Its generated lexer inputs are counted outside binding.

## Who supplies each result

* The reference compiler compiles the two Give components and prepares
  their executable plans. The host provides source buffers, groups library
  files, and passes typed values across the component boundary.
* Give scans and assembles each source. `ParseWithContext` builds declarations,
  generic arguments, field and parameter lists, body ranges and
  [expression steps](BinderExpressions.gv). The host caches the local pass.
  A scoped file with body diagnostics gets a second pass with the other
  files' Give headers. The [recovery pass](BinderRecovery.gv) decides which sibling
  helpers and directly imported templates are in scope. Private record
  templates stay local. An unrelated import cannot turn a comparison into
  an application.
* `Bind` collects all declarations before checking references. A symbol
  identifies its declaring file and occurrence within that snapshot.
  Namespace, enclosing type and source name distinguish unrelated
  declarations with the same spelling.
* [Signature checks](BinderChecks.gv) resolve references against type
  parameters, built-ins, local declarations and visible imports. Callback
  signatures retain separate result and input type occurrences. Editable
  namespaces can expose internal names. Pinned dependencies expose public
  names. [Body checks](BinderBodies.gv) resolve locals, fields, constructors,
  ordinary functions, methods and template applications, including
  a result used as the next receiver and expressions in interpolation holes.
  Calls from a partially understood body are discarded. Diagnostics carry
  a code and a UTF-16 range in a file.
* The [C# check program](BinderChecks.cs) parses the original source again
  with the reference compiler. It uses `GiveCompilation` for editable and
  pinned controls, `GivePackage.BindEditableLibraries` for the project
  checks, and `DataCompiler.BindGive` for standalone examples. It reads the
  compiler's source trees and visibility sets in their template context.
  Test-only reflection reads the package's declaration metadata, the
  header reader for grouping examples, and verified block inputs for
  measuring state width. No reference syntax or resolved names enter Give.
* The pin control round-trips a real module through the reference module
  reader with its expected digest. Give receives the corresponding source
  tree and a pinned flag. It does not decode module bytes. Separate controls
  change only the Give tree, rebind its consumer, reverse file order and
  confirm the old snapshot still behaves the same way.

## Reading the evidence

The [bootstrap criteria](../../../docs/design/005-bootstrap.md#graduation-criteria)
distinguish binding from execution. For criterion 2, compare declaration
identity, signature, visibility, nominal targets and available call facts.
The checks distinguish read and ordered declarations and serial functions.
They do not infer transitive effects or specialize all generic bodies.
A declaration match can include unsupported bodies. The runner reports
those separately, along with unavailable reference facts, unsupported
syntax, missing project contexts and reference refusals. File sets in
the component run overlap. Example counts are per root, even when several
roots use the same dependencies. Libraries without a scalar entry point
can use the independent positions library on both sides. The harness
selects sibling files explicitly where examples use the same namespace
for several implementations.

The body grammar includes local initializers and assignments, returns,
conditional expressions, chained statement branches, counted and foreach
loops, indexing, ranges, casts, interpolation and union switches.
A chain returns on every path only when each arm returns and there is a
final `else`. Each guard sees the parent scope. A loop's bounds are
checked before its read-only index enters scope. A switch arm binds its
payload against the selected variant and releases those locals before the
next arm. Missing alternatives and duplicate arms use the original keyword
or variant span. Failed receivers keep their place in the expression so
independent member diagnostics retain their source order.

[Contract checks](BodyCoverage.cs) bind `requires` before entering the
body. For `ensures`, they restore the parameters and introduce a read-only
`result` with the function's declared result type. Body locals cannot
leak into the postcondition. These checks establish name and predicate
types. Runtime contract evaluation and the effects of called helpers
remain separate.

Array operations check the element and index types. Text and byte
operations check their own argument and result types without manufacturing
a user declaration. An open generic conversion needs the concrete type
before the binder can decide whether the cast is legal. The runner counts
that body as unsupported until specialization. The complete project check
reports unsupported syntax and binding separately for each affected file.

The parser keeps declaration names, key clauses and body ranges as
positions in the token tape during the declaration walk. After a clean
walk it expands the names and keys into source spellings and reads the
bodies. The published declaration has typed key clauses in source order.
The tape and its body ranges are private to parsing. The capacity test
checks the top-level, method, variant and expansion loops individually.

A concrete record can declare equality on its sole visible, comparable
scalar field. An ordinal must name that same field and its full value
range must fit `int`. The [signature checks](BinderChecks.gv) apply even
to an unused record. Operand checks compare nominal identities before
using a key. Only an explicit cast to `int` can use the ordinal.
[Key controls](GenericChecks.cs) compare the original field occurrences,
including ordinal before equality, private fields and imported records.

[Generic applications](BinderGenerics.gv) retain type arguments in
declaration order. Inference matches repeated evidence, array rank and
the arguments of a constructed record. An explicit argument list has its
own span for diagnostics. Substitution applies to parameters, results
and projected fields. An imported template can carry a record from the
caller's namespace. The [stack check](GenericChecks.cs) exercises that
case with the collection implementation and a separate consumer.

During a body walk, a resolved call refers to the target by index in
the immutable symbol table. Publication expands those indices to complete
source and target identities only after the body succeeds. A failed or
unsupported body contributes no calls. The reference package can omit
call facts for open helpers. The comparison reports these separately.

[Scalar products](BinderProducts.gv) bind `Optional` and `Attempt` over
owned scalar payloads, including the fixed-width types. A helper can
receive a product or return one. Signature checks still apply to exposed
products. `Resolve` retains both handler tokens. The binder checks their
visibility, input types and common result. A missing handler or a mismatch
belongs to the full call. A non-product input belongs to the input
expression. A named handler does not create a synthetic invocation fact.
Checking payload types does not evaluate a guarded payload.

[Operator checks](BinderOperators.gv) cover `int` arithmetic, shifts and
bitwise operations, comparisons, Boolean logic and selected text operations.
The parser preserves the operator span and reduces equal precedence left
to right. Callbacks, wider numeric promotions and some intrinsics
can require a larger expression model. Such bodies provide no semantic
parity evidence.

The parser inputs and recovery controls compare the full ordered list of
codes and UTF-16 spans from the two parsers. They then compare the file,
code and span of every reported diagnostic after binding. A malformed
tree retains its parser diagnostics and publishes no bound facts.
A change in order or count fails the comparison. Every clean parser fixture
must also have zero unsupported bodies. The project checks use
the reference package's source error when it stops at the first refusal.

For criterion 3, Give supplies no independent constant evaluation, validator
execution, specialization, lowering or executable comparison. The prepared
and checked runs are two reference execution paths for the same Give
component. They establish no self-rebuild or executable parity claim.

## Loop state and compiler handoff

`BindSignatures` returns type bindings or a diagnostic. A failure in the
last declaration discards the preceding type bindings. The enclosing
`Bind` entry creates the analysis after this phase. The control reads the
input count of each verified `BlockState` and checks the signature loop
and both components against the existing capacity. The single-buffer
check counts the entry and its dependencies in the verified registry and
checks the widest loop in that combined package. See the
[decision request and reduced reproducer](LoopState.md) for wide record
returns and a separate continuation verification failure.
