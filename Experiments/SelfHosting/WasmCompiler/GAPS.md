# Give compiler deployment gaps

These observations apply to the integration baseline `a64249e` and the typed
frontend at `053442d`. All source locations below are relative to the checkout
root unless a file is in this directory. They describe separate experiments.
A successful program image says nothing about deploying the compiler itself.

## Language parity checklist

Use `namespace Sample; ` before the examples and export `public int main`.
[Check.cs](Check.cs) obtains the reference result before Node executes each
generated program. Keep an accepted example and its nearest refusal together.
The following order starts with constructs needed by the compiler itself.

1. [x] Lower bounded direct tail calls on the supported scalars. Use
   `int F(int n,int x){if(n<=0){return x;}return F(n-1,x+n);}` with
   `public int main(int n){return F(n,0);}`. A positive literal stride
   and a fixed bound prove progress. The first guard must establish that
   bound. A second guard can finish early. For `F(n+1,x+n)` or
   `1+F(n-1,x+n)` the reference reports `MS5110` at the call.
   Mutual recursion and non-tail recursion are outside the accepted rule
   in `Compiler/DataCompiler.TailCalls.cs:19-94` and
   `Compiler/DataCompiler.Expansion.cs:64`. Keep those refusals.
2. [x] Resolve finite record layouts in dependency order. The lowerer
   retains the declaration, offset and width of each subrecord. The model
   checks are in `Experiments/Computation/RecordLayout.cs`. Two fields of
   the preceding type per level give 256 leaves at eight levels and 512
   at nine. A chain of 33 one-field records reports `GV2004`. Cycles
   point to the repeated record declaration. See `RecordChain` and
   `nested-leading-cycle` in [Check.cs](Check.cs).
3. [ ] Add the other scalar widths, conversions and checked versus wrapping
   operations. Include bytes, lines, field validators and declared equality.
   Keep entry signatures distinct from private argument and result layouts.
4. [x] Check private helpers that forward or select a single abstract type.
   Both `T Echo<T>(T x){return x;}` and `Echo<Box<int>>(Box<int>(n))`
   use the same helper body. Explicit arguments must match every occurrence.
   Inferred arguments must agree. Check unused bodies as well.
   [x] Close explicit one- and two-parameter data records. Retain the origin
   and type arguments, including in slots, record results and nested
   applications. `Box<int>` and `Box<bool>` are different types.
   [x] Substitute forward references in generic record fields. For
   `record Row<T>{T x;} record Shelf<U>{Row<U>[] rows;}`, the element
   type of `Shelf<int>.rows` is `Row<int>`. Check unused declarations,
   including cycles and invalid forwarding order, against
   `Compiler/GiveGenericRecords.Nested.cs:27-66`. A unary declaration may
   also forward its parameter with a fixed scalar in a pair.
   [x] Substitute open applications in helper signatures.
   For example, follow `record Box<T>{T item;}` with
   `T Unbox<T>(Box<T> x){return x.item;}` and
   `public int main(int n){return Unbox(Box<int>(n));}`. Paired helper inference is covered.
   [ ] Extend array arguments, constraints, operator evidence and methods.
   [x] Type local annotations including `Box<int> b=Box<int>(n);` and
   `Box<Box<int>>[] a=Box<Box<int>>[]();` with the independent parser.
5. [x] Support scalar options and results, plus `Require`, `Recover` and
   `Attempt` on concrete records. Check `Optional(n>0,1/n).hasValue` at zero
   and `Attempt(Require(n>0,n)).error` on both sides of the predicate.
   For `record R{int a;int b;}`, `Attempt(R(1/0,2)).error` is 2, while
   reading `.value.b` from that result fails with status 4. The first
   failing field determines the result. A successful `Require` leaves
   unrelated fields dormant. See `Compiler/DataCompiler.RecordRecovery.cs`.
   [ ] Add outcomes for the remaining owned scalar types and compound
   payloads where the language permits them.
   [x] Check closed union constructors, type tests and exhaustive switches.
   [x] Check the strict `optional/scoped` and `optional/body` cases in
   [Optionals.cs](../../GenericBrowserChecks/Optionals.cs).
   The first captures an optional in a zero-argument lambda. The second
   invokes a lambda that constructs and reads the optional from its parameter.
   Both preserve lexical scope and lazy payloads.
6. [x] Support owned scalar and record arrays, including nested record
   fields, concrete generic elements, typed locals and private signatures.
   Exercise `Count`, `Append`, `ReplaceAt`, `a[i]`, `a[^n]`, snapshot
   iteration, version sharing and page growth across repeated calls.
   `record R{R[] list;} public int main(int n){return n;}` reports
   `GV2087` under `Compiler/DataCompiler.Arrays.cs:267`. Cyclic storage
   has no finite element layout. For an owned array `a`, `a[0..1]`
   reports `GV2031` at the index expression in
   `Compiler/DataCompiler.Index.cs:63`. Keep this separate from text ranges.
   [ ] Add generic element storage, views, borrowing, additional element
   types and operations, plus tests of each layout and storage budget.
   Replace linear history lookup before using the emitter for large scans.
   Keep the reference refusal for a constructed loop variable type.
   `foreach(Box<int> b in a)` gives `GV2033` at `Box`. With an array of
   those records, use `foreach(var b in a)`. Passing an entire array
   as the inferred argument of `T Id<T>(T x)` gives `GV2084` at `Id`.
   `Id<int[]>(a)` gives `GV2030` at the closing bracket.
7. [x] Format signed integers with `FormatInt` for ordinary string consumers.
   [x] Check computed text, scalar ranges, text arrays, byte windows,
   module constants and procedure preconditions.
   [x] Resolve read-only operations by concrete receiver type and keep
   interleaved operations out of the constructor field order.
   [ ] Extend interpolation, block-bodied lambdas, higher-order calls,
   writable members, operators, bounded while loops and remaining contracts.
8. [x] Compare the exact reference location for every shared negative case
   with a source diagnostic, including the StandardLibrary suite.
   `record Box{int item;} public int main(int n){return Box(n).missing;}`
   with the prefix above reports `MS5100` at (1,78), UTF-16 offset 77.
   The old location was the start of `Box(n)` at 70. The fixture also checks
   CRLF, supplementary text, escapes, EOF, assignment and control flow.
   [ ] Expand recovery beyond the first diagnostic, including message codes
   and ordering. The browser contract returns only the first offset.
9. [ ] Extend beyond the pure single-file worker only with the established
   module, import, package, effect and host contracts. Check visibility,
   serial obligations, entry ports, quotas and model verification against
   their respective reference paths. The browser entry returns program
   bytes. Packaging requires a separate host.

## B. Local declarations with applied types

`Experiments/SelfHosting/Parser.gv:521-529` recognizes a local by `var`,
two identifiers or a bare array type. With the sample prefix, try
`record Box<T>{T x;} public int main(int n){Box<int> a=Box<int>(n);return a.x;}`.
The reference accepts it. The shared parser overlooks the declaration
when the second token is `<`. Its type parser already handles the type.
`DeclarationLookahead` in [Compiler.gv](Compiler.gv) supplies a contextual
`var` spelling on a parser-only copy of the leading identifier after
checking the type, local name and `=`. Binding uses the original tokens,
trivia and UTF-16 positions. A wrong argument count or unknown argument
in a type annotation points to the outer type name. For example,
`Box<Missing> a=Box<int>(n);` points to `Box`, while the constructor
`Box<Missing>(n)` points to `Missing`. An incomplete parameter or field
type leaves the parser expecting a name at `<`.
Extend the shared statement lookahead to
recognize these declarations before removing this adapter. Exercise
`if(n<2&&n>0){3}else{1}` as a comparison control.

## H. Program status and diagnostic boundaries

The worker uses status 4 for a failed requirement. It maps to `Contract`
in [playground.mjs](playground.mjs) and to `ContractException` in the
reference runner at `Experiments/MapExecution/ScalarRunner.cs:20`. Use
`public int main(int n){return Require(n>0,42/n);}` at 0 and 2. The first
call returns `[4,0]` from `run` and traps in `main`. The second succeeds
with 21. A consumer that accepts only statuses 0 through 3 needs the
program adapter from the same build. This is independent of the compiler
adapter's UTF-8 transfer status.

In the sample namespace,
`record Box<T>{T x;} BoxResult Get(int n){return Attempt(Box<int>(n));} public int main(int n){return Get(n).ok;}`
reports `GV4002` at `Sample.gv(1,49)`, offset 48. The implicit result of a
closed generic record has no public `BoxResult` name. Validate a helper's
signature before its return expression, including for unused declarations.
Direct projection from `Attempt(Box<int>(n))` works.

## C. Record returns inside loops

An early `return state` in the inner loop of `CloseMembers` produced
`GV2044` at `Compiler.gv(712,9)` during development. The model needed
75 state fields with a limit of 64. In addition to the mutable fields,
`Compiler/DataCompiler.BlockLoops.cs:270-277` counts the return record.
The following smaller case reproduces 65 fields at `Sample.gv(1,141)`.
Keep it on one line to reproduce that location.

```give
namespace Sample; record R{int x;int y;} record A{R x;R y;} record B{A x;A y;} record C{B x;B y;} record D{C x;C y;} D F(D d,int n){var s=d;for(var i=0;i<n;i++){s=d;if(i==2){return s;}}return s;} public int main(int n){var r=R(n,n);var a=A(r,r);var b=B(a,a);var c=C(b,b);var d=D(c,c);return F(d,n).x.x.x.x.x;}
```

Replace `return s;` inside the loop with `break;` to keep a single return
after the loop. The compiler uses this form to preserve the first failure.
The independent emitter still needs to check this model budget when it
compiles user programs with wide loop returns.

## C. Generic signatures in the compiler application

The reference package builder reports failures before the browser target
has a chance to emit a module. Use the standalone command with the original
frontend sources to isolate each change. The first two exceptions have no
Give diagnostic code or source position.

- `Compiler/DataCompiler.Retained.cs:118-119` rejected the loop that closed
  type arguments in place. The message was `Retained target 'Playground.Loop19'
  has 730 activities (limit 256 per plan). No bounded cut preserves the live
  inputs, guards and completion edges.` Inline the per-use lookup, type
  argument loop and instance search in `Specialize` to exercise that shape.
  Inlining member collection into `Declare` also produced this error at
  897 activities. Check arguments and read fields in their own functions.
- `Experiments/Computation/EntryRegistry.cs:70-71` reported
  `Package needs 1235 definitions, target limit 1024.` One connected
  package contained both browser entries. Large functions expand into
  many private regions. Combining declaration checks, counter validation,
  generic argument matching and frame transitions with their callers
  reproduces the growth. A shared `Spelling(tokens,index)` projection
  avoids rebuilding each typed token at every use. To count the definitions
  in a verified package, read
  `JSON.parse(browserJson).bodies.length`. Keep the 1,024-definition limit
  separate from the 256-activity limit on one plan.
- `GV2034` at `Compiler.gv(426,35)` in the original substitution loop was
  `The bound must be fixed before the first update. Save its initial value in
  a local.` A minimal source is
  `int F(int[] a){var b=a;for(var i=0;i<Count(b);i++){b=ReplaceAt(b,i,0);}return Count(b);}`.
  With the prefix above, append `public int main(int n){return F(int[]());}`
  for `Sample.gv(1,62)`. The loop now uses the immutable declaration snapshot.
- `MS5104` also applies to a union pattern variable that reuses a local
  name. A pattern such as `Formal(index)` in a scope containing
  `var index=0;` needs a distinct binding. With the same namespace prefix,
  `union P{Formal(int number); Other();} int F(P p){var index=0;return p switch{Formal(index)=>index,Other()=>0};} public int main(int n){return F(P.Formal(n));}`
  reports the duplicate at `Sample.gv(1,103)`.

## C. Lowering a bounded self-call

A combined helper `Playground.EmitTail` produced
`Invalid operation 'Parameter' at Playground.EmitTail.Continuation.P0 slot 10.`
at `Experiments/Computation/EntryRegistry.cs:205`. This verifier exception
has no diagnostic number or source position. To reproduce, inline the
`TailValues` loop in `EmitTail`, return `Reject(state.error)` on failure
and replace the final `Tail plan` parameter with `int test, int result,
int self, bool truth`. Pass those four values separately from `TailBody`
and run the standalone check. Keeping the plan together and lowering the
three expression regions separately permits verification.

## Browser target handoff

Area F's `EmitStandalone` at `6e8b4c2` compiles both entries into one
import-free module. Run the [standalone check](README.md#compile-the-compiler-to-webassembly).
The compiler has three exports, `memory`, `run` and `errorOffset`. Its
adapter copies UTF-8 across the memory boundary. A successful program
has two independent exports, `run` and `main`. Never use the program ABI
to invoke the compiler. A browser needs Wasm GC and exception handling.

Area F's BrowserWasm backend at `c77f4f3` accepts both compiler exports
from the reopened entry package. Use the [browser target command](README.md#compile-the-compiler-to-webassembly).
`Browser.main` consumes the editor's original text and produces the
program image. `Playground.ErrorOffset` consumes the same text and
reports its UTF-16 position. The compiler modules import functions from
the `give` value host in `BrowserWasm.mjs`. A consumer needs both parts.
The resulting program has no imports.

The Console entry signature error below is specific to that deployment.
Changing `Browser.main` to an integer Console entry would discard the
editor's input or result. Keep the text and bytes boundary and select
BrowserWasm. The test still checks every older refusal separately.

Area K's `int Sum(int a,int b){return a+b;} public int main(){return Sum(7,3);}`
used to emit 10. With `namespace Sample; ` prepended, the reference reports
`MS5103` at (1,23) in `Compiler/DataCompiler.cs:245`. The Give declaration
check now refuses the same token at offset 22. Test a lowercase `sum`
and a field called `Sum` independently of the operation namespace.

## Running the probes

Run `Experiments/SelfHosting/WasmCompiler/check.ps1 -NoBuild` with the Release
Library already built. The driver builds a checked package with one public
entry for each deployment probe. It reopens the compiler model for differential
tests. The compiler uses the actual Stack, Positions, Lexer, Assemble, Parser,
Digit, Wasm and Compiler units and one of the entry files in this folder.
The probes also run the unmodified PlanWasm CLI sources, the Flow emitter and
ConsoleWasm with working controls.

For a small repro, save the Give snippet as `Probe.gv`. Use the following
commands from the checkout root. On Windows, redirect native output to preserve the package bytes.

```powershell
$library = (Resolve-Path 'Experiments/Library/bin/Release/net10.0/Monad.Library.dll').Path
$probe = (Resolve-Path 'Probe.gv').Path
$plan = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString() + '.json')
$process = Start-Process dotnet -ArgumentList @("`"$library`"", 'package', '--entry', 'Probe.main', "`"$probe`"") -RedirectStandardOutput $plan -WindowStyle Hidden -Wait -PassThru
if ($process.ExitCode -eq 0) { dotnet $library compile-plan --target wasm $plan "$plan.wasm-dir" }
```

## F and H. A compiler needs text input and byte output

1. `Browser.gv:4` has the signature the editor needs. `compile-plan --target wasm`
   reports `MS5299`, ending in `Invalid console entry signature.` The first
   refusal is `Experiments/MapExecution/ConsoleHost.cs:34`, called by
   `Experiments/Library/ModelCompiler.cs:142`. The Console contract requires an
   int result. The same error occurs with only the following source.

   ```give
   namespace Probe;
   public bytes main(string s) { return Utf8(s); }
   ```

2. Changing just the result to int gets past the host link. This smaller
   text-input case hits `Experiments/Library/ConsoleTarget.cs:37`.
   The CLI reports `MS5299 Compiled Console does not support this entry signature. No image was published.`

   ```give
   namespace Probe;
   public int main(string text) { return Length(text); }
   ```

3. `SizeProbe.gv:5` computes the size of the emitted image from a dynamic
   integer. `TreeProbe.gv:8` counts the parser nodes without invoking emission.
   Both run in the checked package host. They both reach
   `Experiments/Library/ConsoleTarget.cs:61` with
   `MS5299` naming the rejected entry, followed by
   `Compiled Console does not support type 'bytes'. No image was published.`
   Either example below reproduces this independently. The second uses an
   ordinary owned array. Its lowered representation includes a bytes column.

   ```give
   namespace Probe;
   public int main(int n) { return ByteCount(Byte(n)); }
   ```

   ```give
   namespace Probe;
   public int main(int n) {
       var values = int[]();
       values = Append(values,n);
       return values[0];
   }
   ```

The positive control is `DigitProbe.gv:4`. It calls the same signed LEB128
step as the emitter. ConsoleWasm produces an executable `run(int)` entry.
For Area F, support for byte operations and owned columns can be tested
independently of the text and byte entry contract. For Area H, the editor
needs exact source spelling, supplementary characters, a UTF-16 error offset
and an output byte buffer. The host must keep those values intact.

## C and F. Three different target inputs

- PlanWasm expects a computation document. Passing the compiler's
  `give.entries.v20` to `Experiments/PlanWasm/Program.cs:17` fails during
  deserialization in `Experiments/Computation/PlanDocument.cs:147`.
  The error reads `The JSON value could not be converted to Monad.Computation.PlanDocument+Export. Path: $.exports[0] | LineNumber: 0 | BytePositionInLine: 54.`
  The entries document names its exports with strings. Extracting just the
  verified entry's plan with `PlanDocument.Write` reaches the operation check
  in `Experiments/PlanWasm/Program.cs:26` and fails with
  `Invalid or unsupported operation 'call.Playground.Compile' at Browser.main.2 (text) -> bytes.`
  Both failures exit 1 with no numbered diagnostic or image. To reproduce
  them use the two `Plan(...)` calls for `compiler` and `body` in `Check.cs`.
  The independent add control emits and runs two portable operations.
- `Experiments/Targets/WasmEmitter.cs:6` requires a verified Flow.
  The input route in `Experiments/Targets/Program.cs:13-15` applies
  `new Compilation(SyntaxTree.ParseText(text)).Emit()`. With either
  `Browser.gv` or `Compiler.gv` this returns `MS2002: Expected a type or function declaration.`
  at (1,1), before any Flow exists. A minimal input is
  `namespace Probe; public int main(){return 1;}`. The control passes
  `examples/typed/contacts.msf` through that frontend, verifies the Flow
  and runs the resulting Wasm. Its result is 21.

The package-only page uses a separate JavaScript adapter for this closed package.
It has a Wasm signed-digit function from ConsoleWasm and arithmetic kernels from
PlanWasm. JavaScript handles the remaining operations, including projections,
iteration, Unicode and bytes. It doesn't turn an entry package into a standalone
Wasm compiler.

The CLI wraps deployment refusals in `MS5299` at
`Experiments/Library/Program.cs:528`. These probes do not establish what
other blockers may appear after the first unsupported operation.

## B and C. Source and module boundaries

- An earlier `Wasm.gv(75,21)` declared `public bytes Module(int[] arities, bytes[] bodies, int entry)`.
  The module check at `Compiler/DataCompiler.Arrays.cs:124-126` reported
  `GV4011: An owned array cannot cross this signature.` and suggested a
  public record named `int`. A scalar isn't an owned row. The working
  interface is `Body[]` with the public record declared by the emitter.
  The smaller direct export below hits `Compiler/GiveUnit.cs:389` with the
  same code and the guidance to export a checked operation on its elements.

  ```give
  namespace Probe;
  public int main(int[] values) { return Count(values); }
  ```

- The first combined lowering switch failed at `Compiler.gv(383,18)` with
  `MS2010: Expected at most 64 operators, groups and nested calls.`
  Instruction selection also hit it at (289,50) while constructing union
  variants in the arms. To reproduce, put `x` followed by 65 copies of
  ` + 1` in the return expression of `public int main(int x)`.
  The check in `Compiler/Parser.cs:1254` reports it at (2,291) with
  `namespace Probe;` on line one. Separate statement and expression
  handling and named instruction constants keep the compiler within this
  boundary. The independent parser also accepts a trailing comma in
  `F(2,)` or `int F(int n,)` that the C# parser refuses with `MS2005`
  at `Compiler/Parser.cs:678`. The lowering stage rejects both forms.
- Importing a module that already exports `main` and then declaring another
  `main` failed at `SizeProbe.gv(4,12)` with `MS5103: Duplicate function 'main'.`
  The compiler therefore exports `Compile` and each caller supplies its own
  entry adapter. Reproduce with `namespace A; public int main(){return 1;}`
  and `namespace Probe; import A; public int main(){return 2;}` in separate units.

The following smaller diagnostics are ordinary source rules observed while
building the compiler. They require no extension to the language. Put
`namespace Probe;` on line one and the expression shown on line two.

| Input | Location | Diagnostic |
| --- | --- | --- |
| `public int main(int fn) { return 1; }` | 2,21 | MS2001, expected a parameter name after its type. The keyword `fn` can't name a parameter. |
| `public int main(int n) { for (var i = 0; i <= n; i++) { } return 1; }` | 2,44 | MS2001, expected `<` before the exclusive bound. |
| `public int main(int n) { var main = n; return main; }` | 2,30 | MS5104, reserved or conflicting variable name `main`. |
| `private bytes Widen(bytes b) { return b; } public int main(){return 0;}` | 2,15 | MS5103, reserved function name `Widen`. |

## B and C. Text access in the expression dispatcher

- Adding text, indexing and casts as three more direct arms of
  `Playground.Evaluate` hit `MS2010` at `Compiler.gv(725,71)` in the
  development version. The inline call guard included
  `tokens[node.limit - 2].text != ","`. The 65-addition reproducer
  above exercises the same `Compiler/Parser.cs:1254` limit.
- Extracting the cast and call checks exposed a second limit while
  packaging the compiler. `Compiler/DataCompiler.Retained.cs:118-119`
  reported `Retained target 'Playground.Evaluate' has 534 activities (limit 256 per plan). No bounded cut preserves the live inputs, guards and completion edges.`
  The exception has no diagnostic number or source position.
  To reproduce in this fixture, inline the four cases of `AccessValue`
  into `Evaluate`. Replace the `Access(Access kind)` variant in `Term`
  with `Text(); Cast(); Index(); Group();` and use those variants directly
  in `Expression` and `IsCall`. Run the driver on the compiler sources.
  Keeping the four typed access cases in one sub-dispatcher lets the same
  operations compile without changing a reference compiler limit.

## H. Source fixture registration

The checkout's `Experiments/NumericHost/projects.py:186` rejects new
`*.gv.json` projects without a matching route. This experiment uses source
units like the other self-hosting probes. The test driver supplies the
complete source set to `GivePackage` and selects entries explicitly. No
standalone manifests or shared route edits are required.

The existing standard library supplies byte construction, concatenation,
Unicode scalar access and UTF-16 lengths. No external byte writer is needed.
