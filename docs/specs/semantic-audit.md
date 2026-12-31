# Where Give decides by syntax

[Roadmap](../../ROADMAP.md) · [ADR 0002](../decisions/0002-values.md) · [Composition requirements](composition.md) · [Run the paired programs](semantic-probes.md)

**Start with generic call inference.** Give already knows how to type a
record operation, a declared operator and a recovery expression. A separate
pass tries to reconstruct that information from source before ordinary
binding. It can lose the result, skip the enclosing scope or fail to match
a closed type that the compiler can already construct. Adding another
producer to that pass would leave the other two problems intact.

In the [22 focused pairs](semantic-probes.md), 19 differences first appeared
at binding and one at parsing. Both remaining pairs passed. Treat these as
regressions to check on each build. The sample deliberately concentrates
on likely failures and says nothing about their frequency in user programs.

## P0. Fix inconsistent acceptance first

These decisions reject usable expressions or force changes to equivalent
source. Start S01 through S03 together. S04 is a distinct checker. S05
and S06 can proceed independently. Keep S07 active across all of them.

| ID | Reproduced difference | First place to investigate | Required result |
| --- | --- | --- | --- |
| S01 | `Id(Foo(n).v)` succeeds. `Id(Foo(n).Get())` fails with GV2084 although both give an `int`. `Id<int>` succeeds. | [Call and Field](../../Compiler/GiveGenerics.Inference.cs), [result evidence](../../Compiler/GiveGenerics.Evidence.cs), [ordinary binder](../../Compiler/DataCompiler.cs) | Ask the same resolver for the producer's result under the actual scope and expected type. Keep unresolved, conflicting and ambiguous cases distinct. |
| S02 | `Id(n)` works in an ordinary body. A contract, member or lambda can require `Id<int>(n)` for a known `int`. | [CallInference.Bind, Statements and Expression](../../Compiler/GiveGenerics.Expressions.cs), [local functions](../../Compiler/DataCompiler.Lambda.cs), [operations](../../Compiler/DataCompiler.Operations.cs) | Visit every expression-bearing scope with its own parameters, captures, `self`, `result` and shadowing rules. A type query must never execute the producer. |
| S03 | Given `Box<Box<int>> x`, `Id<Box<Box<int>>>(x).v.v` works. `Id(x).v.v` fails with GV2084 and follow-on member errors. Even `Box<int>` fails. | [Closed, Match and Result](../../Compiler/GiveGenerics.Inference.cs), [pair matching](../../Compiler/GiveGenerics.PairInference.cs), [closed records](../../Compiler/GiveGenericRecords.cs) | Match the resolved type recursively, including owner, constructor and arguments. Reuse it for the next access. Suppress diagnostics caused solely by an earlier failed inference. |
| S04 | A generic `Pick<T>` rejects `n>0 && n<8` with GV2082 until an unused local is added. In another open helper, `Id<T>(x)` succeeds and `Id(x)` fails for a parameter `T x`. | [CheckOpenBody and CheckOpenPairBody](../../Compiler/GiveGenericOperations.cs), UsesGenericStatements (`Compiler/GiveGenerics.Statements.cs`), [guard recognition](../../Compiler/GiveGenerics.cs) | Determine operations from the operands and declared constraints. A statement, the result type or an unrelated flag parameter must not enable Boolean operators elsewhere. Check open bodies even if uncalled. |
| S05 | `while(i < Count(xs))` and `while(i < (Count(xs)))` bind. `Count((xs))` fails with GV2138. The same difference holds for `Length(s)`. | InspectCursor (`Compiler/DataCompiler.Cursors.cs`) | Recognize the same stable binding through grouping. Retain checks on writes, progress along every continuing path and the identity of the length operation. |
| S06 | `return if(n<=0){1}else{Walk(n-1)};` works. Grouping the whole conditional gives MS5110. Grouping only the recursive call works. | Tail.Recognize (`Compiler/DataCompiler.TailCalls.cs`), [expansion](../../Compiler/DataCompiler.Expansion.cs) | Resolve the call normally. Test tail position and progress on the same bound control flow, preserving the source range. Keep `Walk(n)` without a decrease rejected. |
| S07 | 64 groups around a single `n` work. The 65th gives MS2010. A chain of accesses can exhaust the same budget before binding reaches the last field. | [Expression and branch counters](../../Compiler/Parser.cs), [generic lookahead](../../Compiler/Parser.Generics.cs), [inference traversal](../../Compiler/GiveGenerics.Expressions.cs), partitioning (`Compiler/DataCompiler.Partition.cs`) | Use stack-safe traversal and compiler-managed splitting. Preserve cancellation, explicit resource exhaustion and existing reader validation. Run the [size matrix](composition.md#source-size-and-representation) across each boundary. |

### What the generic controls distinguish

Use `private T Id<T>(T x){ return x; }` and the same consumer in each case.
These results narrow down the stage that needs repair.

- **Producer.** A plain function, a record field, indexing, integer addition,
  a cast, `Count`, `Require` and a simple conditional worked. A record method,
  a static method, a local function, a declared `+`, `Recover`, `Fold`,
  `Resolve`, `Attempt(n).value`, an optional payload and a conditional
  containing a method call lost inference. Each had a working explicit form.
  For the method, static call, operator and recovery, saving to `var` kept the
  failure. A declared local supplied enough evidence.
- **Context.** The same inferred call worked in an ordinary condition, constant,
  interpolation, array index, loop bound and loop body. It failed in
  `requires`, `ensures`, a record operation, a static class body and both
  expression and block lambdas. A lambda capturing an outer `int` also failed.
  Inspect the traversal before adding type rules.
- **Type structure.** With a live caller, a declared local and a direct
  constructor both lost inference for `Box<int>`, `Box<Box<int>>`,
  `Pair<int,int>`, `Box<Pair<int,int>>`, `Pair<Box<int>,int>` and
  `Pair<Pair<int,int>,int>`. All six accepted explicit type arguments.
  A helper taking `T[]` inferred its item from a plain array, a grouped
  local, an append and a conditional. A family of records containing arrays,
  direct jagged-array grammar and a recursive type have separate contracts.
- **Generic body.** With ordinary `int n`, a single comparison worked.
  A literal `true`, negation and conjunction depended on an unrelated local.
  The checker derives `booleanExpressions` in part from `UsesGenericStatements`.
  Multiplication of two known integers failed both ways. Preserve the refusal
  of arithmetic on an unconstrained `T` while checking ordinary integer
  expressions by the same rules as elsewhere.
- **Generic iteration control.** The [loop checker](../../Compiler/GiveGenerics.Foreach.cs)
  now infers the source before testing its array type. Six previously failing
  grouped field, nested field and helper variants bound in the newer compiler.
  The live [Last example](composition.md#generic-iteration-control) passed with
  both `xs` and `((xs))`. Keep checking the alias, guarded update, inferred
  item and module classification paths separately. A conditional array source
  with a literal `true` still gave GV2082 in an open helper. Check S04 before
  adding another loop exception.

### S16. Bind ordinary blocks consistently

**P0 architecture review under [ADR 0007](../decisions/0007-frontend.md).**
The [statement parser](../../Compiler/Parser.Blocks.cs), [counted loops](../../Compiler/Parser.Loop.cs),
[block lowering](../../Compiler/DataCompiler.BlockLoops.cs) and
[generic iteration](../../Compiler/GiveGenerics.Foreach.cs) recognize
specific body, assignment and alias patterns. This is a risk to test.

Apply [FE06](frontend.md#acceptance-matrix) to ordinary statements in
every legal block context. Compare a compact update, a nested block and a
guarded form. Vary early return and an unused declaration. Preserve definite
assignment, scope, source stability, accumulator dependence and effect order.
Representations can differ while the same binding rules apply.

## P1. Separate semantic requirements from shortcuts

These cases need a proof, a declaration identity or a representation decision.
For each one, first establish which fact must be true. Keep the current
refusal if the fact cannot be established. Distinguish an unsupported proof
or format from a type error. “Observed” means a direct probe reached the
difference. “Review” names a code path to test, without asserting a bug.

| ID | Evidence and risk | Next check |
| --- | --- | --- |
| S08 | **Observed.** Cursor progress (`Compiler/DataCompiler.Cursors.cs`) accepts `i=i+1` but rejects `i=1+i`, `i=i+(1+0)` and adding an immutable local set to one with GV2139. `Count(xs)+0`, a pure wrapper returning the count and even `1+2` fail as bounds with GV2138. | Prove a stable limit and positive progress on every continuing path from the bound facts. Check zero trips, a changing source, conditional writes, `continue`, overflow and a skipped fault. Never move a possibly failing or effectful calculation earlier just to obtain the bound. |
| S09 | **Observed.** Bounded call recognition (`Compiler/DataCompiler.TailCalls.cs`) misses the reversed base test `0>=n`, a step of `n-(1+0)` and an unused local before the branch. MS5110 also covers a genuinely nondecreasing call. | Compare control flow, argument mapping and decrease after binding. Separate an unproved cycle from a mismatched signature. Keep general recursion and host stack safety as separate decisions. |
| S10 | **Observed.** [Fold and Resolve](../../Compiler/DataCompiler.cs) require bare names. `Fold(n,0,(Step))` gives GV2002 and grouping either `Resolve` handler gives GV2013. [Map and Decode](../../Compiler/DataCompiler.Give.cs) reject grouped `Step` and `Numbers.Int32` with GV2002 and GV2001. Grouping the mapped data works. | Decide whether these positions denote a named declaration or a callable value. If a declaration is required, resolve the same symbol through allowed grouping. Test shadowing, arity, signature, purity and lifetime. Do not admit arbitrary callbacks as a side effect. |
| S11 | **Observed and review.** [Postfix parsing](../../Compiler/Parser.cs) lists receiver node kinds. `"abc".bad` produces MS2001 while `("abc").bad` gets to MS5100. Both are invalid. `f(n)` works for a local function, `(f)(n)` gives MS2011. [Lambdas](../../Compiler/Parser.Lambda.cs) and [callback binding](../../Compiler/DataCompiler.Callbacks.cs) also have position rules. | Keep a complete receiver tree and report the bad member on the member. Check each legal receiver before generalizing invocation grammar. Function values, callback escape and writable targets require separate analysis. |
| S12 | **Review.** [Generic lookahead](../../Compiler/Parser.Generics.cs) consults local and imported names before recognizing angle brackets. [Cast lookahead](../../Compiler/Parser.Primitives.cs) consults visible spellings. [Type aliases](../../Compiler/GiveTypeNames.cs) are resolved again during binding. | Vary file order, missing imports, shadowed `byte` and `string`, comparison versus application, shifts versus nested closing brackets, and `(bit) - 1`. Compare cold and incremental trees after edits. Preserve deliberate ambiguity rules and exact error spans. |
| S13 | **Review.** [Open layouts](../../Compiler/GiveGenericRecords.Nested.cs), [fixed arguments](../../Compiler/GiveGenericArguments.Fixed.cs), [array ownership](../../Compiler/DataCompiler.Arrays.cs) and component boundaries (`Compiler/GivePackage.Components.cs`) interpret different parts of the same type. Some use token text for arity, array suffixes or nesting. | Check recursive substitution and traversal of nominal fields once per resolved type. Compare same-layout different owners, repeated child types, nested empty and unequal lengths, a real cycle, validator faults and direct versus saved intermediate accesses. Isolate failures in storage, export and reload. |
| S14 | **Review.** [Source features](../../Compiler/Syntax.cs) inspect individual operators, a syntactic zero start, declaration shape and generic argument spelling. Module features (`Compiler/GiveModule.Features.cs`), [scoped modules](../../Compiler/GiveModule.Scoped.cs) and [unit rewriting](../../Compiler/GiveUnit.cs) use this evidence to select compatibility paths. | Compare `0`, `(0)` and `1-1` starts, typed and inferred locals, unused helpers and direct versus indirect imports. All three starts bound here. Check old pinned bytes, reloading and required features separately. A dormant declaration can legitimately change a source profile. It cannot grant permission or change an unrelated expression's type. |
| S15 | **Review.** The [operator declaration rules](../../Compiler/DataCompiler.Operators.cs) narrow supported quantities. [Operations](../../Compiler/DataCompiler.Operations.cs), [contracts](../../Compiler/DataCompiler.Contracts.cs) and [record recovery](../../Compiler/DataCompiler.RecordRecovery.cs) carry separate result and receiver requirements. | Pass a record through a field, helper, index, conditional and operator. Preserve nominal identity, shape evidence, interface conformance and constructor checks. Compare sibling faults under ordinary and serial evaluation against the [receiver question](../design/003-receivers.md). Keep operator eligibility separate from S01. |

## P2. Protect intentional restrictions and older paths

A syntax test is appropriate when the question concerns grammar, an explicit
declaration, a restricted proof language, a compatibility format or available
evidence. Escalate any of these to P0 if it changes ordinary value admission.

| ID | Boundary | Regression to retain |
| --- | --- | --- |
| S17 | [Update syntax](../../Compiler/Parser.Updates.cs), [writable targets](../../Compiler/DataCompiler.Updates.cs), [resource names](../../Compiler/DataCompiler.cs) and [Console](../../Compiler/DataCompiler.Console.cs) | A writable binding, literal resource, qualified declaration or complete action has additional requirements. `Console.WriteLine((n))` binds. Grouping the whole action yielded MS2003. Never derive authority or a writable location from the value's type. |
| S18 | [Frozen rows](../../Compiler/DataCompiler.FrozenCollections.cs), [page producers](../../Compiler/DataCompiler.Frozen.cs), [indexing](../../Compiler/DataCompiler.Index.cs) and [constants](../../Compiler/DataCompiler.Constants.cs) | Keep named, closed, checked producers and dependency validation. Frozen name lookup already unwraps groups. The ordinary binder returned GV2081 on all five frozen-source probes, before lookup. Verify those on the dedicated freeze route before claiming parity. |
| S19 | [Theorems](../../Compiler/GiveTheorems.cs), [predicate classification](../../Compiler/GivePredicateProof.cs), [proof search](../../Compiler/GiveProofInference.cs) and [specialization](../../Compiler/GiveSpecialization.Match.cs) | Distinguish a required proposition from an optional optimization. Test grouped predicates, shadowed operations, exhausted search and an invalid witness. Lost optimization must leave checked behavior available. Failed mandatory proof must remain explicit. |
| S20 | [Record pipelines](../../Compiler/RecordProgram.cs), [segments](../../Compiler/SegmentProgram.cs) and [normalization](../../Compiler/CollectionExpressions.cs) | **Observed.** Starting from [Total](../../examples/records/Total.gv) and [Telemetry](../../examples/segments/Telemetry.gv), four record and five segment variants failed in v1 with GV1001 or GV1101 and passed in v2. These included grouping a terminal, helper or input and expressing width four as `2+2`. Preserve both original controls. Keep profile compatibility distinct from current Give. |
| S21 | [Automatic profile selection](../../Compiler/SourceProfile.cs), [integer binder](../../Compiler/Binder.Arithmetic.cs), [conditional binder](../../Compiler/Binder.Choice.cs) and [text compiler](../../Compiler/TextCompiler.cs) | Compare historical profiles under explicit selection, automatic selection and incomplete input. Preserve old diagnostics where required. An editor heuristic cannot override the selected Give project. |
| S22 | [Editor model](../../Compiler/EditorModel.cs), [text argument metadata](../../Compiler/DataCompiler.TextArguments.cs), [call origins](../../Compiler/GiveCallSource.cs) and [host sites](../../Compiler/GivePackage.HostSite.cs) | Literal text, exact spans and verified occurrence identity can justify better tooling. Missing or ambiguous evidence should withhold a location. It must never reject an otherwise well-typed application or fabricate a debugger stop. |

## How to close an item

1. Record the source pair, first differing phase, diagnostic and span.
   Keep the original syntax tree for locations. Resolve each operation using
   its receiver and argument types, type variables, expected type and scope.
   Track obligations such as authority, stability and progress separately.
2. Require a working pair on a user-defined type and an unrelated caller.
   Pair them with a real refusal. Include an unknown name, inconsistent
   generic arguments, an inaccessible field, a wrong owner, an invalid
   update, a non-progressing loop or an unproved cycle as appropriate.
   Preserve [inference controls](../../Experiments/GenericForeachChecks/InferenceChecks.cs).
3. Compare the same binding in the editor, direct compiler and editable
   package, then across pins and warm edits where supported. Check the
   actual model after reloading and the [observable execution](execution.md#observable-execution).
   Requiring equal results does not permit reordering checked arithmetic,
   eager execution, changing failure precedence or duplicating host calls.
4. Add the reduced pair to the owning regression suite. Record the tested
   compiler, status and remaining paths here. Keep a former refusal as a
   positive test when it described an implementation shortcut. Do not
   broaden a historical reader or remove a safety check to turn a test green.

## Evidence and scope

The 2026-12-29 review covered the working checkout based on `533952c`.
It searched all 130 C# files directly under [Compiler](../../Compiler/)
and its three [linked sources](../../Compiler/Monad.Compiler.csproj) for
syntax classes, tokens, raw names, node patterns, traversal and size checks.
The review followed candidate decisions by family and checked syntax use
in the library driver and model and execution projects. Static review can
miss indirect decisions. Treat the observed cases as a lower bound.

- The prebuilt Release compiler had SHA-256
  `f669b2992528469f9230b17e5e90d060e69c010672f7b1da6987dbef02bc9f1f`.
  In 407 distinct generated source samples, 19 failed parsing, 124 more
  gave binding diagnostics and 264 bound. These include deliberately
  invalid controls and route-specific refusals. Among the 398 ordinary
  namespaced samples, 259 also produced a retained model and 139 were
  rejected. The remaining nine used Console or a standalone source form.
- The prebuilt editor compiler had SHA-256
  `f5f80e472c69bdee494ca438c8caafccb455173ec361f9a09dcd89d1f228bce2`.
  Of 218 shared sources sent as in-memory documents, six open generic
  iteration declarations differed from the newer compiler. All six were
  accepted by the newer compiler. Different binaries cannot establish a
  current editor defect.
- The [focused comparison](semantic-probes.md) provides a repeatable check
  with expected answers. The older pipeline comparison separately used
  `ParseText`, `AnalyzeRecords` and `AnalyzeSegments` with both settings
  of `version2`. No target generation, pin migration or performance
  comparison was part of this audit.
