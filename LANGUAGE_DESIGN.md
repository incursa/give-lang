# Give language design

Use the [decision register](docs/decisions/README.md) to distinguish adopted
rules from the experiments below. Start new proposals in [design notes](docs/design/README.md).
The [composition requirements](docs/specs/composition.md) cover equivalent producers
and nested types through binding, storage, publication and deployment.

**A programmer should be able to predict a program by reading it.** If a developer who knows C# or JavaScript guesses how to write something ordinary, try that spelling first. Keep a difference when it protects a property we can explain with a small example. Never let a limitation of one compiler become the definition of the language by accident.

This is the working design for the next language iteration. The [source reference](Experiments/DeveloperPreview/Language.md) describes the checkout's language rules. The [detailed inventory](Experiments/LanguageBreadth/Surface.md) separates current rules, gaps and proposals. The [executable examples](Experiments/LanguageBreadth/) check a growing subset. See the [roadmap](ROADMAP.md) for priorities, the [north star](docs/north-star.md) for long-term goals and the [extended vision](NORTH_STAR.md) for proposed measures.

**Test the language by writing ordinary programs, including the Give compiler, in Give.** Use the [self-hosting work](GIVE_ROADMAP.md#self-hosting) to find missing language and standard library capabilities. Verify each change in a second application. The [FastId translation](examples/fastid/README.md#where-give-added-work), [typed collections](examples/collections/README.md) and [composable blocks](Experiments/LanguageBreadth/Blocks.md) provide independent checks.

Keep CIL as a primary target. Measure both .NET JIT and Native AOT with
the same source, inputs, failures and result checks. Keep C# interop and
the existing C# reference compiler. Self-hosting means that a compiler
written in Give can build its own next version. A Give compiler that
emits CIL is a valid self-hosting compiler. The [developer selects the target](docs/decisions/0001-compilation.md#who-chooses-the-target)
for source or a saved model. The choices are CIL, Native AOT through CIL
and WebAssembly. A program's shape must never select another target.
Keep the direct C implementation outside the active compiler and kits.

The parallel [scalability workstream](SCALABILITY.md) covers large programs, reusable bodies and which parts of a program ship. Its seven items have a separate order.

## Begin with something you can run

Open [Welcome.gv](examples/learn/Welcome.gv) in the Give 101 workspace. Its adjacent project chooses Give v3. Choose **Give: Run Give** in VS Code or run `./give run examples/learn/Welcome.gv` from this checkout.

```gv
namespace Learn;
import Give.Console;

public int main() {
    Console.WriteLine("Hello, " + Make("Give").Greeting());
    return 0;
}

Label Make(string name) {
    return Label(name);
}

record Label {
    operation string Greeting() {
        return self.name + "!";
    }

    string name;
}
```

This writes `Hello, Give!` once and exits successfully. The name of the file is irrelevant. A later declaration is visible to earlier callers. Try moving the record above `main`, replacing the receiver with a local, or completing the method after the dot. Type `+ 1` on the end of the string expression to see a diagnostic. Use `FormatInt(1)` when that conversion is intentional.

## Decisions we can build on

1. **Ask what value a position needs.** Where an expression of type `T` is legal, accept every producer of `T` with the necessary lifetime and permissions. Literals, constants, variables, fields, readable properties, indexing, function calls, methods, extension members, generic results, conditional expressions and grouped expressions all follow the same rule. Use the same conversion, overload and constraint checks. A name, writable location, type, closed compile-time argument or capability is a different kind of position. The diagnostic must say which one was required and why.
2. **Keep declaration order out of name lookup.** Collect names and signatures for the whole scope first. Bind bodies second. Check cycles as dependencies, independently of the file sequence. Keep lexical local scope, positional argument and field order, short circuiting, ordered effects and explicit sequencing meaningful. A header precedes its declarations. Rearranging validators with dependencies can change their order of evaluation.
3. **Choose familiar spellings.** Prefer `string`, `bool`, `int`, `long`, `var`, braces, ordinary calls, dot access and conventional precedence. The `string` spelling is contextual. A visible record named `string` keeps its meaning. The spelling `text` always names Unicode strings and remains their model label. The next syntax to try is a single colon for conformance, ordinary member declarations without a mandatory `operation` prefix, `this` as the visible receiver and `get` / `init` accessors. Keep old source working during evaluation. These latter forms are design candidates.
4. **Separate running an application from computing a value.** The first console lesson uses `int main()`, writes explicitly and returns an exit status. Try `void main()` as shorthand for successful completion. A pure transform can return any supported value, including a string, with a caller or test harness that consumes it. The current CLI serializes pure results. A string return must never silently acquire stdout permissions. Preserve existing pure `main` projects. Evaluate explicit project entry selection for libraries, transforms, services and apps.
5. **Favor immutable values.** An ordinary value has no observable stack, heap or machine identity. A property read obeys the same rules as reading the corresponding pure helper result. An update of an immutable record makes a new validated value. A mutable cell, ordered resource or external object needs an explicit identity and ownership model. No hidden network read in a getter.
6. **Make failure and permission predictable.** Check integer operations by default, including intermediates. Short-circuit unselected work. Type-check even dormant code. A failed prerequisite blocks every dependent effect. Selecting a faster implementation may remove a proven redundant check, never the observations justified by that check.
7. **Distinguish access from export.** Support `private`, `internal` and `public` access. Give excludes runtime reflection. Compile executable models from declared entries, explicit public exports and all their possible value, validation, effect and completion dependencies. Discard unreachable declarations and unused pure work before expansion. The [linking rules and examples](SCALABILITY.md#what-survives-linking) describe the intended behavior and the current compatibility boundary.

## Carry the value rule through the whole language

The [Give 101 review](Experiments/LanguageBreadth/Give101.md) separates a declaration from the expression that consumes its value. In an ordinary Give block, `int x = 5;` and `var x = 5;` bind the same integer. An annotation fixes the type for later assignments. Check the initializer once in the preceding scope. Accept an exact value, a fitting integer constant or an allowed widening. Keep narrowing explicit and checked. The rule applies in nested blocks, arms, methods, loops and local functions.

**Formatting belongs at a visible conversion.** `Console.WriteLine(x);` and `$"x = {x}"` provide that context for a scalar. For text on the left and an `int` on the right, `"x = " + x` uses the same invariant decimal conversion as `"x = " + FormatInt(x)`. An integer on the left still needs an explicit conversion. The editor can insert the conversion at the diagnosed operand after rechecking the edit. The left-text rule preserves numeric grouping and changes three earlier rejection cases. Published source containers keep their original interpretation.

**Two separate observations of one source.** [Compiler replay](Experiments/Editor/DEBUGGING.md#follow-a-constant-into-the-running-program) observes the checked work that builds a required value, including failed evaluation. A later scalar recording sees only the deployed constant and any work demanded at run time. Keep the two recordings distinct, label reuse and approximate locations, and never rerun a host effect when moving a debugger cursor.

**Application I/O is explicit.** In a [console project](Experiments/ConsoleChecks/README.md), one main argument consumes the complete input. A parameterless main can instead request successive scalars and lines. A single ordered receiver allows a prompt to flush before a read. Hosts explicitly supply their [style, color, interactivity and Unicode behavior](Experiments/ConsolePortable/README.md). They can refuse a program whose requirements they cannot provide.

**Language invariant.** Bind every ordinary expression before deciding what a surrounding construct must capture, validate, keep alive or emit. A value of the required type can appear directly, grouped or through a fresh immutable local in the same scope. Preserve the producer, its demand, permissions, validation and lifetime. Check the actual dependency of a field access, including any validator that needs its owner. Decide target support only after binding. Every new expression form and every new value position must join the [compiler order checks](Experiments/LanguageBreadth/CompilerOrder.md).

A comparison can consume another comparison, a method result or any other suitable Boolean expression. Resolve each operator against a contract. Give owns grouping, short circuiting, iteration and the rules for which work runs. Libraries supply concrete collections, named operations and embedded languages. Distinguish the values captured by a lambda from the changing state of a loop and the authority to update shared storage.

The [expression, collection and closure design](Experiments/LanguageBreadth/ExpressionDesign.md) lays out these proposals and their tests. Share a binding within its invocation. Distinct read expressions can make distinct observations. A closure should capture each iteration's binding without forcing it. Require explicit shared mutable state. Keep equality distinct from conditional demand. A false left side settles `&&` but leaves `==` undecided.

The [generics and collections exercise](Experiments/LanguageBreadth/GenericsAndCollections.md) uses nested pairs to check access, lazy fallbacks and generic constraints in the separate lab. Its order total illustrates how inner loops, scopes and control transfers should compose.

### Approved type-system direction

Keep familiar generic functions, types, inference and multiple constraints. A generic body may pass its argument to another helper when its declared guarantees suffice. Structural shapes express the operations needed. Nominal interfaces preserve deliberate conformance. Check arithmetic modes, visibility, lifetimes and refinements independently. The [forwarding exercise](Experiments/LanguageLab/examples/Forward.gvx) demonstrates the distinction for readable getters.

The checkout supports [closed discriminated unions](Experiments/DeveloperPreview/Language.md#closed-alternatives) with exhaustive handling. A case introduces bindings only in its own arm. Check the subject once, keep payloads demand-driven and check every arm against the same type rules as a conditional. A change to the alternatives invalidates dependent bindings even when all fields still have the same physical types. Use case names at a public component boundary. The compiler owns the private layout. The [typed token example](Experiments/ArrayChecks/alternatives/README.md) carries names and integers. A [bill of parts](examples/collections/assembly/README.md) carries validated references to earlier nodes. Input validation follows the active case through nested products. Generic unions remain an [experiment](Experiments/LanguageLab/README.md#discriminated-unions-and-exhaustive-switches).

Explore typed member selection, finite projections and constrained result inference. Defer arbitrary type-level programs. Library authors choose collection behavior. The language must enforce the declared authority, aliasing and lifetime rules. Keep mutable, persistent and read-only collections possible. Use the same [composable statement rules](Experiments/LanguageBreadth/Blocks.md) inside generic bodies.

Use the [Incursa.Types examples](Experiments/LanguageBreadth/ExpressionDesign.md#which-collection-should-a-parameter-ask-for) to distinguish traversal, indexing, scoped ranges and owned snapshots. Try [raw strings and interpolation](Experiments/LanguageBreadth/ExpressionDesign.md#raw-and-interpolated-strings) with ordinary expressions in holes. Library metadata can suggest an embedded language to optional tools. Keep expression trees and editor protocols out of the language.

## What is a type?

A type specifies the values a program accepts and the operations and obligations associated with them. A record, a primitive and an interface all describe types. There is no reason to require a class just to name an immutable value.

| Concept | What the caller can rely on | What establishes it |
| --- | --- | --- |
| Primitive | Portable value range, representation rules and operators | The language and model define the meaning on every target. |
| Record | A distinct named immutable value with fields, constructors, invariants and members | The declaring module owns identity. Matching fields never equate two records. |
| Shape | An available set of readable or callable members plus any checked refinements | Structural compatibility can supply a view. Demanded predicates must hold. |
| Interface | A deliberate promise to supply operations under a contract | Explicit conformance, including inherited obligations and selected implementations. No shared storage layout is necessary in principle. |
| Generic parameter | Exactly the operations promised by its constraints | Type arguments and conformance evidence supplied at the use site. |
| Static class | A name for a group of operations | No instance or mutable global state. A namespace groups declarations across files. |
| Distinct scalar type | Domain identity such as CustomerId, even with integer storage | Proposed explicit construction and conversion. A spelling alias like `string` and `text` creates no identity. |

The old research `type` declaration for a wrapped scalar belongs to a separate profile. The target design distinguishes an alias from a new domain type. Classes with mutable identity are an open design question. A static helper container does not commit us to an object hierarchy.

## The next experience to evaluate

Try the [runnable invoice](examples/invoice/Invoice.gv) with input `3` first. Today it calls a concrete `Describe(Line)` and the methods `Total()` and `IsFree()`. It uses a named validator and prints `Invoice 375 cents`. Try zero, a negative quantity and a large quantity. A negative quantity violates the constructor contract. Multiplying 2147483647 by 125 overflows. Both errors should prevent output.

The following is a **proposed syntax test** for the nonzero case, deliberately beyond the current parser. Run this exact [Invoice.gvx](Experiments/LanguageLab/examples/Invoice.gvx) in the [separate language lab](Experiments/LanguageLab/) to try it in a console, a service and a disposable development editor. It exercises a checked constructor, computed property, generic function and an extension. Its purpose is to make choices reviewable before we implement a large surface.

```csharp
namespace Store;
import Give.Console;

public int main() {
    var line = Line(3, 125);
    Console.WriteLine("Invoice " + Describe(line));
    return 0;
}

string Describe<T>(T item) where T : Priced {
    return FormatInt(item.Total) + " cents";
}

public record Line : Priced {
    public int Quantity { get; init; }
    public int UnitPrice { get; init; }
    requires Quantity >= 0 && UnitPrice >= 0;

    public int Total { get { return Quantity * UnitPrice; } }
}

public interface Priced {
    int Total { get; }
}

extension (Line item) {
    public bool IsFree { get { return item.Total == 0; } }
}
```

Expected observations are `Invoice 375 cents`, a contract failure for negative quantity and overflow for an out-of-range demanded product. `Line(0, 125).IsFree` is true. An unrelated record with an identical `Total` qualifies for a structural shape with that requirement. It cannot satisfy `Priced` without opting in. An extension cannot silently add that conformance. In this experiment the stored auto-properties, in declaration order, define the positional constructor. A computed property occupies no constructor position. Compare named initializers before freezing this rule.

## What the computation must preserve

### First-class theorems

The [implementation guide](Experiments/LibraryProofChecks/README.md) describes the current boundary. Ordinary `bool(int)` expression callbacks can feed a unary generic array predicate. They capture owned values and stay within the call. The verifier recognizes a checked traversal by its actual loop, call and exits. It proves a signed membership test by checking the expression over three disjoint regions. This small structural proof can reject an equivalent program outside its supported forms. Execution alone establishes facts only for the arguments used.

Give emits `give.theorems.v1` with explicit derivations, including those found by bounded search. Admissible inference covers direct instantiation with either premise order, adding zero, an accessible earlier lemma and reversal of an equation. The [independent kernel](Experiments/Computation/Proofs/ProofChecker.cs) checks every submitted step. Consumers explicitly opt into verified rules at specialization. Predicate helpers can share a file with a law or arrive by ordinary import. No special extension is required. Checked names and law metadata in source modules do not add an executable port. The proof model travels separately from runtime artifacts.

**Ordinary predicates and inferred steps.** A library author should be able to omit the positional proof recipe. Search a bounded space of typed substitutions and citations, then emit an explicit derivation to the same neutral checker. Reordered premises must still work. Where the derivation is unknown, report the obligation and leave execution unchanged.

An ordinary generic Give function can traverse a finite collection with a scoped typed predicate or test an index. Resolve the declaration by normal binding, across private scopes, imports and reviewed pins. The same body must run at runtime, in a constant initializer and as a theorem premise. A successful closed evaluation establishes a fact about those concrete arguments. For symbolic inputs, prove the resolved implementation has the claimed semantics, including stopping, validation and faults. A name, signature, purity or a true return value cannot establish quantification. Recheck implementation changes. Keep the trusted vocabulary small and explain each built-in reasoning step.

Use normal `.gv` files for both colocated and separately imported examples. File organization remains open. Keep theorem declarations and evidence out of executable entry lists and retained runtime closures. See the [inference gates](GENERICS_PROGRESS.md#ordinary-predicates).

Samuel approved contextual theorem declarations alongside Give code on 2026-12-16. A declaration states a typed equation, hypotheses and a checkable derivation. The author may also suggest a forward rewrite. Names follow namespace, import and visibility rules. Keep ordinary uses of `theorem`, `proves`, `by` and `rewrite` valid. A theorem has no runtime entry, host authority or implicit right to optimize a client.

Lower Give and independently authored proofs to one [language-neutral model](Experiments/TranslationChecks/LibraryProofs.md). The bounded checker verifies types, hypotheses, equality, substitution and checked primitive semantics. A quantified formula can be instantiated at a separately justified index. No compiler layer may recognize a specific table law or grant trust to a name, digest or successful sample. Evaluate the actual checked predicate on the complete frozen input. Verify its demand conditions for every use, including hidden callers. Preserve validator obligations, effects, sharing and fault order. Keep exact work and call limits separate from value equivalence.

The [acceptance gate](GENERICS_PROGRESS.md#library-proofs) requires an independently produced model, a different law, real deployments and independent validation of both emitted artifacts. Resume with the [assigned owners](GIVE_PROGRESS.md#library-proofs).

A method call need not observe an entire receiver. Suppose a pair contains `first = 1` and `spare = 1 / 0`. A field read, getter, member and equivalent free function that use only `first` should all yield 1. A mandatory validator that reads `spare` must still fail. Sending the entire pair across a full-value boundary must fail. An invalid receiver cannot skip its validator by calling a constant-returning member.

The current member path can force the entire receiver where a projection stays lazy. Preserve the current meaning of saved models. Test the proposed rule on an independently authored model and a source program, including active validators, effects, failure and publication, before changing new source semantics. Treat receiver validity, field demand, successful completion and whole-value publication as distinct obligations. Try the [two runnable versions](examples/receivers/) and compare them with the [model review and compatibility plan](Experiments/Computation/LanguageCoverage.md).

Changing expression spelling never licenses silently duplicating a call. A binding shares a producer. Two distinct calls are separate occurrences. Completion, permissions, fault precedence, lifetime and cancellation have to survive module boundaries, backend choice and editing. See [application boundaries](Experiments/Computation/ApplicationBoundaries.md) and [the model brief](Experiments/Computation/ModelBrief.md).

### Finite index windows

The current [counted loop](Experiments/DeveloperPreview/Language.md#finite-loops) evaluates two signed endpoints once. At each visit the current index is strictly below the exclusive end. Incrementing it by one cannot overflow. Avoid rewriting a window as an `int` subtraction. The distance may exceed the signed range even when the first visit returns immediately.

[Cursor loops](Compiler/DataCompiler.Cursors.cs) have an independent progress check. An `int` local below a fixed exclusive bound must increase on every path back to the test. A positive literal suffices. A runtime width also works when a dominating condition proves it positive and the step uses the same unmodified binding. Facts surviving a branch must hold on every arm that falls through. An early exit removes that arm. A second invocation receives no evidence from the first. The maximum number of visits is the unsigned distance from the initial position to that bound, or zero for an empty range. Recheck the actual cursor after each update and preserve the user's short-circuit test. A jump can reach the end before the driver exhausts its allowance. An overflowing update is still a checked failure when demanded.

The [proof recognizer](Compiler/GivePredicateProof.cs) uses the original literal zero as part of its evidence for a complete traversal. A suffix can yield a useful answer while proving nothing about earlier elements. An optimizer must independently justify any stronger claim. The same distinction applies to vectorization, splitting and GPU placement. The current grouped reduction analysis admits only the earlier zero-based loop shape.

### Bounded tail calls

[Direct tail calls](Compiler/DataCompiler.TailCalls.cs) use the same finite
visit accounting. First resolve the ordinary call, its arguments and its
result. Only a call to the exact enclosing declaration can qualify. Every
transfer moves a signed cursor strictly toward a stable bound or terminates
with a checked failure. A wider stride may cross the bound in fewer visits.
The [inductive progress check](Experiments/TranslationChecks/Progress/README.md)
covers both directions and short-circuit exit tests.
Evaluate the comparison in source operand order even for a descending
cursor. Never compute the signed difference in the application type.

Each transfer binds the arguments in the preceding environment. Keep
unneeded calculations dormant. The final cursor must settle even when
the result doesn't reference it. This is what preserves progress failures
and cancellation when a function returns a constant. The
[rental program](Experiments/NumericHost/examples/Rental.gv) and
[negative cases](Experiments/ExpressionChecks/TailCallChecks.cs)
exercise this distinction. Mutual recursion and calls with a pending
continuation still require a separate termination and storage argument.

### Coordinates and source lifetime

Keep one scalar index and an immutable source in a [cursor](Experiments/TypesBcl/ScalarText/Cursor.md).
Compute UTF-16 offsets from that source so the two positions cannot drift.
A span holds two checked scalar boundaries. Keeping the span alive also keeps
the original input alive. An explicit slice returns ordinary Give text.

A verified evaluator can reuse boundaries within one invocation. It can
substitute an extent for a slice only if every consumer needs just the
length. Preserve all demands, both endpoint checks, failure order, recorded
values and budget charges. The portable plan stays unchanged.

### Build text without changing when it can fail

An immutable [text expression](examples/text/FieldLog.gv) can share its
operands. Validate the combined length at the original addition. A later
`Length` can read that length directly. A later consumer of the characters
can flatten the pieces into a contiguous string. Neither optimization can
hide an over-limit concatenation from `Recover`, advance an unrelated
failure or invalidate an earlier prefix. The representation is local to the
evaluator. A recorded or metered execution keeps the observable values and
charges for every operation. A host sees normal text.

### Grow a byte buffer without changing earlier versions

In the [label printer](Experiments/TypesBcl/Binary/README.md#print-the-fields-you-need)
one pass selects fields and builds a packet. A final byte replacement records
the field count. The checked and prepared evaluators can share the unchanged
parts of a value. A balanced tree keeps indexing and edits bounded even for
alternating prepends, appends and patches. Check the length at each join
and check the index before narrowing the replacement octet. Preserve that
order under recovery and when only a length is used.

An owned result still detaches when it crosses a host boundary. A contiguous
slice used exclusively for UTF-8, hex or base64 conversion can be read in
place within the same execution. Prove every use from the verified plan.
A returned value, an unknown consumer, a frozen view or an observed evaluation
keeps ordinary `Retain` behavior. The [tests](Experiments/ScalarActivationChecks/ByteBuildChecks.cs)
cover malformed UTF-8, page boundaries, retained snapshots and size limits.

### Demand, specialization and parallel execution

**Design direction.** First avoid unnecessary work, then reuse stable work, then overlap independent work. The programmer describes values, lifetimes, effects and order. The compiler infers dependencies across ordinary calls and libraries. The runtime chooses how to schedule ready work within its resource budget. The [first experiment](GIVE_ROADMAP.md#specialization-and-scheduling) needs only one worker.

**Demand.** A function can use a ready field while another input is pending. A failed eligibility check can settle a decision without parsing an optional body. Preserve any mandatory validation, `serial` completion edges and observable failure order. A caller that already built a complete snapshot has already paid for those fields. Test the producer and consumer together, including a helper moved into a separate library.

**Splitting a function.** A compiler-generated call must preserve which expressions the program needs. For a long `serial` sequence the [retained compiler](Experiments/ScaleChecks/README.md#when-a-function-exceeds-256-activities) can share the completion of an ordered group across calls. The original guard controls the call. An earlier failure still wins, a required record still finishes all fields and an untaken call uses no call budget. The runtime counts each generated call it actually makes.

**Automatic specialization.** Find the widest scope in which a pure calculation's dependencies are provably stable. For example, a fare calculator can bind a tariff once and accept a different quantity on each call.

| What is known | Work that may be shared |
| --- | --- |
| Closed build inputs | [Required constants](#required-build-time-computation) run during compilation. [Package specialization](Experiments/SpecializationChecks/README.md) can prune alternatives for known inputs. |
| An invariant within one invocation | Compute a rate on its first demand and reuse it across loop iterations. An empty loop need never demand it. |
| An immutable snapshot captured by a longer-lived binding | Reuse the rate across calls to that binding. Rebinding a changed tariff must pick up the new rate. An existing binding keeps its original snapshot. |
| A changing input or fresh observation | Evaluate when demanded for that occurrence. A stable object identity alone says nothing about its current fields. |

The latter reuse rules are proposals. Try ordinary immutable bindings and closures before adding syntax. If stability is unclear, recompute. A programmer can make the boundary explicit by supplying an owned snapshot. Preserve snapshot consistency, guards, checked faults and recovery. Never force a dormant division at binding time, merge distinct provider reads or extend a borrow to keep a cached value alive. Bound storage by the binding's lifetime. Leave reuse of failures and coordination of simultaneous first demands open for separate review.

**A shared producer can have separate failures.** If every alternative
starts by reading a field of the same loop, evaluate the selector and then
request that loop once. Keep each field's value and failure separate.
Cross an inner selector only if it can't fail, demand guarded work or spend
visits. If another arm can bypass the loop, leave the original demand
points in place. The [numeric tests](Experiments/PipelineChecks/NumericProjectionChecks.cs)
check this distinction against the interpreter.

**Bounded history.** A long loop need not retain every unevaluated
expression until the caller selects a field. For a pure, repeatable
calculation, keep a [small window of recent visits](Experiments/LinearColumnChecks/README.md#when-a-lookup-waits-until-the-loop-is-over).
Reconstruct an earlier calculation only from the same immutable inputs.
Count logical calls and visits once, preserve the first demanded failure
and keep cancellation active. A stop condition still runs when control
reaches it. An observed execution, provider callback or publication
must never be replayed by this optimization.

**Nested storage.** Follow the [parcel index](examples/collections/receiving/README.md)
from a dock name to a record to its tag list. A read of the list's
length can require a bounds check or a constructor without requiring
all stored fields. Store length and construction obligations alongside
the relevant columns. An update may share unchanged columns. A borrower
of the original snapshot must still see the original tags.

**Scheduling.** One worker can skip work and make progress while a provider waits. Multiple workers can run independent CPU work simultaneously when the work justifies dispatch. Try bounded queues with backpressure across independent streams. Preserve ordering on shared resources, cancellation, cleanup and publication regardless of worker count. A stream need not own a thread.

**Explain the decision.** Let the CLI and VS Code distinguish compiler predictions from observations. Show the source expression, its dependencies, why it was folded, skipped, reused or recomputed, and which constraint held it back. Report eligible parallel work separately from observed overlap and workers used. Inspection must never demand another value. Measure avoided work, elapsed time and scaling [separately](NORTH_STAR.md#5-what-good-performance-means).

### Intrinsics and bulk operations in Give

**Goal.** A developer writes the entire [bitset and binary codec workloads](GIVE_ROADMAP.md#give-only-performance-checks) in Give. Give owns the traversal, buffer handling, reduction and result verification. No C# driver, helper or callback sits between operations. The CIL backend can still target .NET. A benchmark tool outside the program may launch and time it.

An **intrinsic** is an operation the compiler understands directly. Start with [`PopCount64`](Experiments/TypesBcl/Binary/BitOperations.gv), which counts the set bits in an unsigned 64-bit word. Keep the readable Give body as the portable reference. Recognize the semantics during lowering, after checking the portable graph. The backend can choose an instruction, equivalent sequence or fallback according to the target and cost. An ordinary swap of two local values can change register assignments. Atomic exchange requires a shared location and an explicit atomic contract. Require verified semantics for the exact operation and width. A matching function name or a few passing examples never suffice. Compare zero, all ones, every single bit and its complement. Consider leading and trailing zeros, rotation and byte reversal next.

[Wrapping arithmetic](Experiments/TypesBcl/Binary/README.md#schedule-a-pulse-across-counter-rollover) makes the same choice explicit in Give code. Keep normal integer operations checked. In [numeric lowering](Experiments/Library/NumericWords.cs), require the same operand identities, widths, masks, halves, carry or borrow, and all required ordering edges. A replacement may skip only the proven total interior operations. Demand the original operands in order, under the original guard. Leave a different or unproven formula alone. This allows the checked reader and a device to share one plan.

**Working subset.** The [array and scalar checks](Experiments/ArrayFusionChecks/README.md) cover one-worker CIL fusion, scalar CIL and WebAssembly bit reductions, including loops that visit a subset of positions in a different order. The checked package remains the reference. The rules require no source annotation.

**Variable-length records.** The CIL [unsigned varint path](Experiments/NumericHost/README.md#canonical-unsigned-varints) recognizes the linked loop bodies and their contracts. The size of each encoded word follows from its significant bits. Check the selected output prefix before the first store, then emit groups directly. Decoding has a real dependency on the preceding end offset. Keep one scalar cursor, reject overlong or truncated words and publish a complete header only on success. JIT and Native AOT can use the same emitted methods. The [Give batch codec](Experiments/BatchCodec/README.md) owns the outer loops, payloads and checksum. Its experimental CIL path can schedule independent, unconditionally demanded input pages with private outputs. Keep errors attached to the producing operation until the ordered consumer demands it. Each cursor and the final checksum have loop-carried dependencies. For [one fixed-stride input](Experiments/BatchCodec/Single.gv), the compiler can also infer ranges from a single map loop. Prove that the producer reads only its row, the decoder sees only its own encoded record and the carried state consists of a bounded length sum and an order-preserving append. Derive ranges at runtime. Join errors in row order before folding the values. A variable-length stream without known record boundaries needs a separate proof. The extended input bound belongs to the batch deployment and leaves interpreter limits unchanged.

**Temporary storage.** Infer lifetime from the live uses of a value. A private encoded record consumed by a length query and a synchronous scalar decoder can reuse storage after both finish. A caller requesting the bytes extends that lifetime. Preserve the initialized prefix before reuse. Moving an ordered fold ahead of later validations requires proof that the fold cannot mask an earlier-priority failure. A seed derived from encoded size can use a bounded, non-failing width pass while validation stays in the original loop. If the proof fails, retain the ordered values. The [batch measurements](Experiments/BatchCodec/README.md#storage-lifetime) also show why the lowest-allocation schedule can cost more elapsed time.

**Private collections.** A [filter, transformation and sum](Experiments/ArrayFusionChecks/README.md#filter-transform-and-sum) can stream when each consumer reads the same column it counts, in order, and the element calculations are total. Preserve each logical capacity limit even when all storage disappears. A target can evaluate rejected lanes only if their arithmetic cannot fail or cause observable work. A scalar branch may skip these lanes. Treat a second reader, observable completion and earlier failures as independent constraints on each stage.

**CPU scheduling.** Prove that ranges are independent before measuring their cost. In the experimental [fused range reduction](Experiments/ArrayFusionChecks/README.md#when-a-fused-loop-uses-several-cores), the first filter determines global capacity, all contributions are total and the seed enters once. The scheduler can suggest a degree learned on another input size of the same kernel, subject to a fresh comparison against the local single-worker cost. A gap can bypass dispatch and repeat use can justify a later trial. Timings and thresholds are local execution policy. They never enter the portable computation or its proof. [Helper extraction](Experiments/ArrayFusionChecks/README.md#cross-size-learning-and-helper-boundaries) can preserve the entire emitted DLL when expansion preserves demand, sharing, failure order and range bounds. Measure startup, dispatch, join, allocation and actual overlap separately. Short-lived callers can lose time even when steady-state throughput improves. No timing observation can authorize extra effects or change a result.

**Indexed reductions.** Distinct input positions can update the same key. A parallel lowering needs a proven merge rule, private partial state and a bound on every intermediate. In the [byte transform experiment](Experiments/ArrayFusionChecks/Contrast.md), counts merge before dependent scans. A stable pointwise expression can use a per-call lookup table over demanded values. Suppress failures on absent keys, preserve failure order by original position and publish output only after completion. These optimizations require evidence about the actual computation, independent of the helper names.

**Target selection.** The [CPU catalog](Experiments/ArrayFusionChecks/README.md#cpu-catalog) is a build input to the CIL backend. The portable graph and source carry no hardware assumptions. First prove legality, including bounds on regrouped partial sums. Then choose vector width, grouping and minimum input length within the supported target profiles. Keep a scalar tail and a runtime capability check. This lets a JIT select code for the actual processor. An AOT backend must constrain its target or preserve guarded alternatives. The [array publisher](Experiments/ArrayFusionChecks/README.md#publish-an-array-program-for-jit-or-native-aot) passes identical generated CIL to .NET JIT and Native AOT. Verify the retained machine instructions and measure process startup separately from execution.

**Compiler direction.** For two equal-length bitsets, intersect corresponding words, count the set bits and sum the counts. Keep these decisions separate so we can explain and test each one.

- Fuse the traversals when no other consumer needs the intermediate array and interleaving the operations preserves demand and failure order.
- Recognize the reduction. For ten million bits, every partial count and the total fit in a signed 32-bit integer. Recheck that bound for other inputs. Reassociating checked arithmetic can otherwise hide an overflow.
- The array CIL path can now process independent words with 128-bit vectors on one core. Consider bounded chunks across cores if input size, memory traffic, worker availability and dispatch cost justify it. Keep a one-worker path for short inputs.

Preserve validation, bounds, recovery, cancellation, resource lifetime, observable limits, effects and `serial` order. Fall back when equivalence is uncertain. Report vectorization, CPU worker overlap and suspension separately. A faster single-worker result alone establishes none of them.

### One analysis for grouped records

A [grouped calculation](examples/collections/orders/README.md) can provide
the same facts to a CPU or a device. Derive the iteration domain, input
columns, key, initialization and every field update from the verified
plan. Check that the old and new positions agree, each update depends
on just its own prior value and the same input row, and there is no
additional mandatory work. Share equal expressions such as the cost
used for both revenue and peak. A dependence on a different running
field keeps the original order.

Nested rows retain their declared types. Use [the same leaf positions](Experiments/Computation/GroupedRows.Records.cs)
for the checked operation, immutable storage and device inputs. A field
name can occur under several parents. A parent can also contain the same
type twice. Verify validated children in their original order before
using only the columns needed for arithmetic. Publish the complete result
tree after validating its cells.

[The proof](Experiments/Computation/GroupedRows.cs) can be valid for
all inputs, or [depend on one immutable batch](Experiments/Computation/GroupedRows.Bounds.cs).
The second form uses complete column bounds and the current count to
establish legal indexing and total intermediate calculations. If sending
every row to one destination could overflow, an exact count of the
[computed destinations](Experiments/Computation/GroupedRows.Keys.cs)
can still establish safe accumulation. Sampling can inform the choice
of processor only after admission. A failed guard has no Give
failure meaning. Evaluate the original program to find out whether a
result exists and which failure, if any, takes precedence.

Keep source ownership, demand and reduction facts independent of hardware.
Offset calculations, vector width, CPU range count, device choice and
machine history belong outside the application model. Run only the
proved operations on a device. Stage the result privately, drain submitted
work before releasing storage and publish at most once. An explicit
application budget or observer must see the original work.

## Growable value collections

A caller can keep two versions of a collection, pass either to a helper or
demand their fields in either order. A write to one version must preserve
the other, including its validation and any deferred failure. A popped or
reset position is outside the logical range even if its storage survives.
Only a later write can make that position visible again.

[Stacks, lists and buffers](examples/collections/growth/README.md) use
ordinary Give templates. The runner can reuse a private buffer when it proves
a single update path. Otherwise it can share [immutable pages](Experiments/LinearColumnChecks/README.md#when-another-value-still-needs-the-old-contents).
Keep the page size, sharing decisions and storage lifetime out of the language
contract. Byte consumers still see the canonical encoding. A host receives
its own copy. Sharing cannot change a quota decision or require an extra
field, provider call or validation.

A [growing dictionary](examples/collections/IndexedDictionary.gv) is an
ordinary Give library. A key's owner controls equality and the lossless
conversion to an integer. That conversion can guide a bucket lookup.
Only equality decides a hit. The collection owns its insertion order,
index layout and resize policy. Its private generic helpers can access the
index, and their names stay out of a consumer's scope. A pure library can
declare the key and pass arrays of records containing it to another module.

A generic record can own a collection even when it is itself an array
element. [Give.Buckets](examples/collections/buckets/README.md) closes
`Bucket<T>[]` over a ticket type that has its own list of notes. The
consumer can expose ordinary typed queues without exporting the storage
template. Equal shapes from different owners remain distinct. The
compiler checks finite nesting before it lays out any closed rows.

The [text index](examples/collections/words/README.md) separates a
many-to-one bucket code from an ordinal. A private scalar function in
the template library computes the code. The key remains a string, and
lookup checks exact equality. `Aa` and `BB` share a code and keep
distinct values across resizing. This leaves spelling and bucket policy
in ordinary Give. It adds no integer conversion for text.

The [unsigned ID index](examples/collections/ids/README.md) applies the
same rule to `ulong`. A fixed position in a generic signature keeps its
declared type. The remaining positions can still be inferred. Routing a
key through a small remainder never gives the compiler permission to use
that remainder as the key.

A loop can return an index whose keys have been examined and whose
values are still unused. Reading every value to release storage could
expose a dormant failure. In a [pure counted loop](Experiments/MapExecution/LoopCheckpoints.cs),
Give can remember which fields were actually requested at intervals,
discard suspended computations, then reconstruct them on the original
immutable inputs. A conditional exit still runs in visit order. Repeating
pure work costs CPU time and must preserve the program's logical call
and iteration budgets. Recording, host effects, cooperative scheduling
and checked build costs use ordinary execution.

## Values between modules

A call between two Give modules should follow the same value rules as a call
within one module. Binding establishes the original type owner and checks its
public contract. Moving an immutable value across that call should preserve
the validation attached to it, which fields the caller demands, and which
failure wins. Equal layouts alone cannot justify substituting one type for
another. A host requesting a complete value creates a separate obligation to
validate and settle everything it publishes.

Pure retained calls can exchange [record arrays](Experiments/LanguageChecks/Modules.md#record-arrays-between-modules)
and [nested reports](examples/collections/batches/README.md). The producer
owns the public types. A second library can accept the whole report and
return an updated copy. The caller can use either version. Counting readings
leaves their payloads alone. Selecting a time window demands its constructor
check. The compiled call passes the typed result directly.

An array element can also carry [its own collection](examples/collections/trivia/README.md).
For example, each token can have a different amount of trivia. The number
of columns in the element layout is fixed. The length of each child array
is a value. This keeps the same public type for an empty child and a long one.

A pure Give call can pass the entire record directly. The managed runtime
can share an immutable child column across rows, but logical size and work
limits still apply per occurrence. The [storage checks](Experiments/LinearColumnChecks/README.md#collections-inside-other-collections)
distinguish typed access from raw byte publication.

A [.NET component binding](Experiments/ArrayChecks/Components.md) now
provides that separate boundary in the checkout. The source binder supplies
the original declaring owner, public field order and constructor checks.
A host input is a complete value. Snapshot mutable leaves before running
a validator. When a caller requests the whole product, settle every field
before publishing the first result. Keep the original Give call lazy
inside the program. A transport descriptor alone cannot authorize this
binding or turn a private field into a public one.

The checkout [component commands](Experiments/ArrayChecks/Components.md#run-and-test-a-function-from-the-checkout)
select the public declaration from a specified source file. A saved test
may expect a Give validation failure. Wrong input types, a host quota or a
failed output copy cannot satisfy an expected failure. A fresh execution
owns the whole quota, including imported constructors and their checks.
The JSON envelope belongs to the tool. Calls between Give functions keep
their ordinary typed values.

### Generic bodies and live storage

A pure function with one type parameter can use [locals, counted loops and
early returns](Experiments/DeveloperPreview/Language.md#statements-in-a-generic-helper)
while the type is still abstract. Check each path against the same declared
types. An uncalled declaration must meet the same obligations. The source
module records this requirement separately from its storage and dependency
profile. Closed execution continues to use ordinary concrete operations.

`Pop` and `Reset` can reuse capacity. The [collection libraries](examples/collections/growth/README.md#drop-unused-positions)
let the caller explicitly rebuild the live prefix. A trim does not invalidate
existing snapshots. It can change whether a later append fits the column
limit. An optimizer must account for that observable limit before inserting
or deleting a trim. Measure backing storage, logical charges and generated
execution separately.

## Open question about public results

[Move a meeting](examples/periods/Reschedule.md) using one new period and the old one side by side. The exact same `public Period main(long start)` works with `link` and fails with `GV4011` under `package` because a foreign namespace owns `Period`. A local public `Change` works inside the package, including a second namespace. Only built-in owned arguments and results are eligible for request entries today. Support explicit publication of owned public results across the same environments. Preserve field names, types, declaring identity, validation and full completion. Check host eligibility and publication independently. Keep private representations and borrowed inputs behind their boundaries.

## Order of work for the implementation thread

### Required build-time computation

Samuel approved `const` as a build-time guarantee. The following is the language contract to implement. See the [work record](GIVE_PROGRESS.md#required-build-time-computation) and the [separate build experiment](Experiments/ConstantCollections/README.md) for current coverage.

1. An initializer is an ordinary closed, pure Give expression. It can call user functions, execute loops and use a closed instantiation of a generic function. Resolve types, visibility, pins, overloads and constants exactly as in ordinary code. Diagnose cycles, open dependencies, effects, runtime inputs and borrowed values that could escape. A helper may also be called normally at runtime.
2. Apply checked arithmetic, contracts, demand, branch selection, exit targets and failure order. An unused failing intermediate stays dormant. At the boundary require a fully materialized, valid value, including every nested field and validator. A deferred producer or validator cannot leak a borrow, an effect or an unevaluated fault through an apparently owned field.
3. Support arbitrary finite, deeply immutable user-defined records such as `PricingRules`, frozen arrays, maps and sets. Preserve concrete type and field identity, element order for sequences, and explicit stable key equality and ordering rules for maps and sets. Validate shapes, ranges, duplicate keys, lengths and references on import. Reject cycles and unsupported comparers. Return independent snapshots at mutable host boundaries.
4. Store the value deterministically. References to the same frozen data share verified immutable storage, including multi-MiB tables. Separate structural model checks from configurable compilation budgets for work and storage. Report the declaration, reason and applicable limit when computation fails or exhausts a budget. Never defer it to the first request or silently change semantics.
5. A change to an initializer, transitive helper, validator, type, generic argument, source pin or evaluation policy must invalidate any dependent build result. Keep old artifacts readable and pinned builds reproducible. Remove build-only bodies and dependencies from deployed programs. Retain explicitly approved exports and actual runtime obligations. A retained reference must observe the frozen value without invoking its builder.

The [closed pricing experiment](Experiments/LanguageLab/examples/FrozenPrices.gvx) checks generic arguments in the separate language lab. [Ordinary Give](Experiments/DeveloperPreview/Language.md#private-generic-collections) now supports explicitly closed helpers and homogeneous products at build time and runtime. The [same library](examples/collections/README.md) can supply the open declarations to several clients, directly or from a pinned module. Each client checks its actual types and owns its concrete layouts. The [variable-size library](Experiments/ArrayExamples/Series.gv) also uses ordinary Give to build immutable values over typed storage at compile time and runtime. The [dictionary](examples/collections/Dictionary.gv) uses two ordered type parameters, private representation, insertion order and checked scalar equality. The [collection scorecard](GENERICS_PROGRESS.md) distinguishes these values from writable builders, shared read capabilities and ownership transfer.

Use a nested pricing table, the FastId inverse alphabet, unrelated user-defined types and damaged model inputs to exercise the same rules. Check source and compiled artifacts, inspection, hover and navigation, debugger replay, independent portable model restoration, CLR/CIL and Wasm. Include repeated references, invalid dormant declarations, demanded and dormant faults, deep and large values, exhausted budgets, pin changes, old readers and agreement across independently built outputs.

#### Ownership and explicit inputs

**Static collection capabilities.** A writable list and a frozen list are distinct contracts. A frozen value cannot be passed as a writable list. Either may satisfy a read capability, but the capability must never expose a writable alias, including through an element, method return or capture. Keep a type author's optional promise that every instance is immutable distinct from the proof that one result was frozen. Check receiver and argument mutation or escape separately from external effects. Infer local helper summaries where all calls are known. Public and imported contracts need a stable, checkable upper bound. A verified implementation can supply that bound by inference. Verify implementations against those bounds and reject unknown effects during constant evaluation. Writes to an exclusively owned local builder can be safe.

**Deep freeze investigation.** Apply one rule to user collections and library collections. Private backing storage may be mutable during construction if ownership is exclusive and no outstanding writer can survive publication. Prove this through methods, getters, closures, nested elements and foreign calls. Demonstrate an exclusive transfer with no copy. If a caller keeps an alias, construct a validated, owned snapshot or diagnose why that is impossible. Reject a getter that leaks live writable storage, a delayed mutation, and a shallow copy that leaves mutable nested members. A read-only public surface alone is insufficient.

**No ambient authority.** Constant evaluation must never make outbound calls, including telemetry or tracking. Project load and editor queries must never run external build code to discover a missing input. Keep the checked evaluator isolated from the file system, network, host clock and arbitrary callbacks. Preflight dependencies across all reachable helpers, including unselected paths. Passing a function through another library must not widen its permissions.

The [supplied inputs experiment](Experiments/BuildInputs/README.md) exercises country bytes and clock ticks under explicit pins. Its adapter is a test harness.

**Proposed build inputs.** A build could opt into a typed snapshot such as clock ticks, with a declared unit and epoch. Capture once per build, record provenance and actual typed values, and support injecting the same values for a pinned rebuild. Cache keys include the inputs the result depends on. A fresh capture can intentionally change the artifact. This proposal grants no blanket access to host services and does not reinterpret a runtime clock call. A trusted build step could supply the exact contents of a declared local country file to `LoadCountries`. Pin the supplied bytes and identity before evaluation. Reject missing, undeclared, stale or conflicting inputs. Demonstrate that a changed file invalidates the dependent result and a saved snapshot reproduces it offline. Syntax and permission policy remain open. The default initializer still requires a closed pure expression.

#### Effects and inference

**Current implementation.** A [marked statement](Experiments/UpdateChecks/README.md) replaces one caller-owned binding. A concrete record operation may mark the receiver, or a concrete function or operation may mark one parameter. The target is a bare writable binding at both ends. Its old value stays available to aliases, snapshots, delayed arguments and callbacks. There is no shared writable reference, storage escape or permission to update a constant. The compiler checks the source position and exact type before generating ordinary value flow. This covers value replacement. General borrowing of a writable object and exclusive backing-store reuse remain separate design questions.

Samuel supports proceeding with receiver-scoped and parameter-scoped `mut`. A method marker describes writes through that receiver. A parameter marker describes writes through that argument. Preserve private inference and check aliases at the caller. Preserve the authority, demand and ordering rules of existing entries and artifacts.

**Infer effects for concrete bodies, including public functions.** Explicit result types do not require an effect list. Compile a stable machine-readable description, expand it to the concrete operations on request, and verify it again at import and relink. A new dependency must never silently enlarge a grant. A written `uses` clause can optionally restrict the inferred set. Interfaces without implementations need a bound. Check each substituted implementation against it. Neither inference nor a written allowance grants authority.

**Keep policy with the provider.** A named operation identifies a dependency. Approved implementations and immutable host configuration determine the actual resources, destinations and recipients. Give itself has no built-in rules for payment recipients or network targets. The [payment study](Experiments/PaymentEffects/README.md) separates these three layers. A changed provider can require deployment approval even when the public operation set stays identical.

**Study an optional checked `pure` promise.** Test purity separately from termination and guaranteed success. A deterministic checked failure, such as integer overflow, can be compatible with a pure function. A demanded constant still has to finish successfully within the compilation budget. Reject ambient mutable reads, writes to caller storage and external calls. Discharge local writes only with a nonescape proof. Keep a captured log represented by private data distinct from invoking an external logger. General resumable handlers are deferred.

For a callback such as a mapper, let the inferred contract carry an effect variable. Substitute the actual callback's effects at the call site. Keep the effects a pure body introduces separate from the effects of producing its lazy inputs. Compare an unused producer, one captured value read twice, and two producer calls. Verify the effects of fields, validators, captures and changed interface implementations at the caller. These are design tests. The spellings of `pure` and `uses` and the precise treatment of divergence, mutable reads and callbacks remain proposals.

Infer private implementations transitively. Track which receiver or argument each write and escape can reach, even through an alias, validator, deferred computation, closure or specialized generic callback. A write to a confined local builder disappears from the caller's summary only when neither storage nor a writer can escape. A write through the caller's storage remains visible. An external action remains visible even when its result is local. Check inferred behavior against the public upper bound. Reject unverified imports, unknown implementations and widening through helpers for build-time use.

Follow a call to `Add` through helper parameters to the actual list. A `Squares` function can populate a new list and freeze it. If it operates on a caller's list, freezing or copying the answer cannot erase that mutation. Test surviving readers and writers before inferring exclusive ownership.

Avoid requiring the same annotation at every level of a call chain. Test a deep service with 10–20 distinct operations. Compare a named domain contract with a scoped delegation of capabilities. The reader should be able to expand either to the exact host names and their call paths. A newly reachable operation or an expanded imported contract must trigger a check against the approved bound. No notation is settled.

An effect annotation describes what might happen. It cannot acquire a capability, force an unused value, skip a validator or change when an ordered operation runs. Check those distinctions with real entry packages in both execution modes and with an independent inference study before proposing production syntax.

The [retained entry audit](Experiments/RetainedEffects/README.md) compares host requirements with actual checked and guided traces. The [domain experiment](Experiments/ScopedEffects/README.md) exercises a deep chain and a frozen result returned after a caller-visible write. Its drill-down paths come from the fixture. Recovering those paths from arbitrary sources still needs binding information.

The [ownership study](Experiments/FrozenOwnership/README.md), [list checks](Experiments/FrozenContracts/README.md) and [signature study](Experiments/FrozenEffects/README.md) exercise these distinctions on finite typed inputs. The [record verifier](Experiments/FrozenModel/README.md), [manifest](Experiments/FrozenResources/Manifest.md) and [external read study](Experiments/FrozenReads/README.md) test storage and publication separately. These experiments add no production syntax or artifact tags.

### Totality and inferred constraints

**Approved direction.** Infer useful facts about an ordinary program without changing which inputs it accepts or what it evaluates. The [purity study](Experiments/PureEffects/README.md) separates the effect a function introduces from effects of its arguments. Give needs three independent answers.

| Question | Evidence |
| --- | --- |
| Does the computation observe or change outside state? | A checked effect summary, including selected callbacks and escaping storage. Private construction with proven confinement can be pure. |
| Can it fail deterministically? | A proof that each demanded check succeeds, a reproducible failure on valid input, or an unresolved obligation. Checked overflow is possible in a pure function. |
| Does it terminate? | A finite bound or decreasing measure, a witnessed nonterminating path, or an unknown result. Neither a successful sample nor exhausted analysis proves termination. |

**Domain and demand.** A function is total over its declared valid inputs if every permitted invocation finishes with a valid result. Include demanded argument producers under their stated guarantees, validators, preconditions of callees, checked conversions and arithmetic, loop updates, callbacks and every reachable exit. An ignored input does not become required for a proof. Preserve the first failure and any earlier required observations. Do not run a callback, probe a dormant suffix or force a record field to discover a fact.

A callee can assume its own declared requirements inside its body. The caller must still discharge them at the call site or retain their checks. Never infer a stricter public input domain just because the implementation would fail outside it. Record a conditional safety obligation separately. A proven output range or postcondition can flow back to the caller. A caller's convenient assumption is not a guarantee made by its callee.

**Evidence and publication.** Start from declared domains and verified types. Refine incoming facts on each branch, after a successful validator or check and through a local binding. Carry them through verified calls, join all reachable predecessors, and preserve facts at a loop header only when initialization and every incoming edge establish them. Account for zero visits, early returns, break and continue. Distinguish private implementation facts from stable exported promises. Recheck affected proofs when a validator, dependency, selected implementation, callback or public bound changes.

The [executable cases](Experiments/TotalityCases/README.md) separate observed results from mathematical arguments about the source. The [division study](Experiments/TotalityCases/Analysis/README.md) demonstrates a bounded search over verified calls.

**Editor suggestions.** When a check at a particular expression could fail, show the condition that would make it safe, the path that needs it, and the source facts used to derive it. For division, point to both the zero divisor and the signed minimum divided by −1 when relevant. Let the author choose whether to handle the case locally, change a type, or declare a narrower contract. Promotion into a public requirement always needs an explicit edit or an accepted code action. Recheck affected callers after a change. Do not add conditions to the program during binding or completion.

Analyze the requested body in a bounded amount of work. Reuse conditional summaries keyed by the verified callee and dependencies. Retain evidence at the introducing expression and distinguish an assumption from a verified result. Missing evidence or exhausted work means unknown, with the ordinary checked path intact. A useful suggestion should never require proving the entire application.

Expose three outcomes. A proof identifies its assumptions and the checks it discharges. A counterexample names a concrete valid input, the demanded path and its failure. Otherwise report unknown and keep the ordinary runtime checks. A proposed explicit totality promise would require proof. A proof budget bounds analysis only. Exhaustion cannot impose a runtime iteration cap, reject an ordinary call or change its result. Exact notation, diagnostics on existing calls, and which conditional summaries to publish remain open.

**Working advice.** [Explain Entry Safety](Experiments/Editor/README.md#explain-a-package-entry) starts with every input allowed by the exported types. A rejection by a callee shows both the calling expression and the rejected requirement. Each decision has its own calling context. On request, the editor shows successful parts of the original input space, preserving correlations between arguments. Adopting a different precondition is a separate author decision that requires checking callers. This first version offers evidence for pure retained calls on signed integers and booleans. It makes no edits.

| Acceptance example | What the analysis must distinguish |
| --- | --- |
| Signed division | Excluding zero is insufficient for `int`. Exclude `int.MinValue / -1` too, or prove a wider result. Keep a dormant division untouched. |
| [Weekly savings](examples/learn/Savings.gv) | For nonpositive weeks the result is zero. At 429,496,729 positive visits the sum is 2,147,483,645. The next addition overflows. The safe range is an inferred condition, never a new precondition. |
| [FastId generation](examples/fastid/library/Generation.gv) | The 16-byte requirement on `FromGuid` establishes two reads. It says nothing about `limit`. A 16-byte value and −1 satisfy that public requirement but violate `Constrain`. Check its own `0..MaxSeconds` requirement before using it to bound the divisor and the remainder. |
| Callbacks and loops | Separate an ignored producer, a shared capture, repeated calls and a selected callback. Test a failing suffix hidden by an early exit. Show the same checked behavior with analysis disabled. |

### FastId follow-up

These are approved goals. Examples below describe target syntax. Check the [source reference](Experiments/DeveloperPreview/Language.md) for availability. The implementation lead can start the typed host work while the primitive contracts are being tested. The original seven numbers stay stable.

1. **Primitive values.** Add Unicode scalar `char`, distinct `bit`, and signed/unsigned integer pairs `sbyte/byte`, `short/ushort`, `int/uint`, `long/ulong` at 8, 16, 32 and 64 bits. Include bit indexing, immutable updates, literal bounds and checked conversion. Resolve type names contextually. A parameter called `text` or an existing record called `bit` must have a predictable meaning.
2. **Shared library.** Supply signed and unsigned parsing and invariant formatting, explicit ASCII and Unicode policies, lookup and text construction, endian-aware reads and writes. Keep the FastId alphabet, aliases, decimal-first policy and timestamp layout in the application. Distinguish known encoded fields from ambiguous raw input. Preserve the existing C# checkout.
3. **Collections.** Carry the approved generic direction through fixed arrays, indexed sequences, immutable lookup tables, initialization, efficient builders and scoped iteration. Choose a capability because the algorithm needs it. One pass through data must not require random access or an extra scan.
4. **Typed boundaries.** Return an owned public parse result to a service with its field names and precise types. Cover direct, linked and retained forms. Require an explicit approved route. Reject incomplete, hidden and borrowed results, stale signatures and forged layouts. Supply a precise diagnostic when a declaration is callable but cannot be exported.
5. **Borrowing.** Permit safe nonescaping calls on byte ranges, including the same helper called by ordinary and retained consumers. Carry pending computation and validator lifetimes through projections and captures. Require completion or explicit ownership before suspend, escape, or publication.
6. **Projects.** Bind and run a multi-file library consumer in VS Code against the selected sources and pins, with navigation, unsaved edits, diagnostics and recovery. The learner should not need to join files into a second copy just to press Run.
7. **Deployment.** Preserve typed results and exact signed and unsigned behavior in the independent model readers and supported backends. Move beyond the numeric shuffle to parsing and formatting. Keep a target-specific refusal precise until its implementation is available. Compare behavior before measuring speed.

#### Scalar, integer and bit rules

The [binary library](Experiments/TypesBcl/Binary/README.md) exercises bit identity, updates and byte order using the existing compiler. Its validated `Bit` record is a library type. The following rules target native primitives.

- One `char` denotes one Unicode scalar, including `'🎸'`. Accept scalar escapes. Reject lone surrogates, empty literals, out-of-range values and two scalars in one literal, including a base letter plus a combining mark. Never normalize implicitly. Distinguish UTF-8 bytes, UTF-16 offsets, scalar positions and grapheme clusters. Use UTF-16 spans for editor diagnostics.
- Integer types carry width and signedness independently of physical storage. A conversion is implicit only when the full source range fits or a contextually typed constant fits. Require explicit checked conversions elsewhere. Specify bit-preserving reinterpretation separately. Preserve checked arithmetic, including intermediates, and distinguish logical from sign-propagating right shifts. Verify unsigned maximum values through text, bytes and independent readers without floating-point round trips.
- `bit` has values `0` and `1`. In a bit position accept those literals. An ordinary `var n = 1;` keeps its integer type. A computed integer needs a checked conversion. A Boolean never converts implicitly to or from a bit. Bitwise operations on bits produce bits, equality produces a Boolean. A branch on a bit requires a test such as `flag == 1`. No arithmetic promotion from `bit` or `char` by accident.
- Index numeric **values** by significance, independently of memory order. `word[0]` reads the least significant bit. `word[^1]` reads the high bit, including the sign bit on signed words. Return a bit. Check indices against the declared width before shifting. Negative distances, width, `^0` and extreme indices fail with Bounds on demand. Indexing `bytes` continues to read an octet.
- `word.WithBit(i, b)` returns a value of the same width and type. `word[i] = b;` rebinds a writable local to that result. Evaluate the original word, index and replacement once per demanded occurrence. Leave earlier aliases and closures unchanged. Reject writes through a temporary or read-only capture. A shared memory update needs separate explicit authority and atomic semantics.

```gv
// Target syntax for the typed compiler.
uint Mark(uint original, int position) {
    var word = original;
    var old = word[position];
    word[position] = 1;
    return if (old == 1) { original } else { word };
}
```

Test zero, every single bit and its complement, both endpoints, signed minima, unsigned maxima and wrong types. Repeat through fields, methods, parentheses, choices, loops and captures. Include invalid dormant indices, duplicate observations, stale type witnesses, public input and output, editor repair and independent model construction. Reuse an existing representation only when a reader can verify every observable guarantee. Keep the old model tags and original bundle checks intact.

### Composable statements first

Use one recursive statement and block rule wherever a statement block is legal. Bare braces introduce lexical scope. Each construct adds only its own conditions, bindings, control destinations and obligations. Preserve lazy values, mandatory work and the meaning of previously accepted artifacts. A block on its own imposes no wait. See the [contract and executable acceptance cases](Experiments/LanguageBreadth/Blocks.md) for nested state, names, early exits, effects and compatibility.

Treat this as a prerequisite spanning items 1 and 4. Keep their numbers for tracking. Resume lambdas, operators and embedded language tooling on that foundation. Future handlers and block lambdas must use the same block contract.

### Seven language priorities

Samuel approved these seven areas for research and implementation. The implementation lead owns this queue. Keep the numbers stable in [progress reports](GIVE_PROGRESS.md). The [design examples](Experiments/LanguageBreadth/ExpressionDesign.md) explain the choices. Exact syntax and library names remain open where marked as proposals. The identifiers below refer to the [behavior inventory](Experiments/LanguageBreadth/Surface.md).

1. **Universal expression substitution** (E01, F03, F10). Use one recursive rule for every ordinary value position. Begin with the [existing checks](Experiments/ExpressionChecks/Program.cs) and extend beyond Boolean pairs to other types, receivers, arguments, initializers, return values and conditions. Test grouping, equivalent producers and a wrong-type neighbor. Preserve validation and independent effects. A false left operand skips the right side of `&&`. Equality still needs both values. Repeat the substitution checks for every new feature below.
2. **Raw and interpolated strings** (T05, T08). Build on typed Unicode constants. Try matching delimiters of three or more quotes, multiline indentation and configurable brace counts using dollar signs. Accept full expressions in holes, format deterministically and evaluate each demanded occurrence once. Round-trip equivalent escaped and raw strings. Test JSON braces, embedded quotes, CRLF, emoji, a failing hole, and editor diagnostics and repair inside a hole.
3. **Collection contracts, indexing and ranges** (B01–B05, E13). Separate iteration, counting, replay, indexing, lookup, materialization and ownership. Use [Incursa.Types clients](Experiments/LanguageBreadth/ExpressionDesign.md#which-collection-should-a-parameter-ask-for) to choose structural shapes and explicit guarantees. Exercise computed endpoints, half-open ranges, `^1`, empty slices, invalid bounds and nested borrows. Reject a borrowed view escaping its scope. Never consume a stream just to obtain a count.
4. **Ordinary `for` and `foreach` loops** (F07–F08, B08). Start with bounded iteration. Compare adding five a hundred times with the equivalent fold. Check zero iterations, checked overflow, `continue`, early exit, cancellation and ordered effects. Evaluate the source once, release the cursor on every exit and leave unused elements dormant.
5. **Lambdas and closures** (F04, F09, B05). Start with nonescaping functions and immutable captures. Share a producer within its invocation, preserve distinct reads and keep each iteration's binding separate from the accumulator. Compare against [named helpers](Experiments/ExpressionChecks/Capture.gv) and the [zero-step fold](Experiments/ExpressionChecks/FoldCapture.gv). Require zero, one and two reads in the corresponding cases. Test saved loop captures yielding 0, 1, 2 when escapes are supported. Require explicit authority for shared mutation and effectful calls.
6. **Explicit arithmetic operator overloading** (E09, E14, G04). Prototype a checked, explicitly declared arithmetic contract. A method named `Add` alone grants no operator. Preserve built-in Boolean control flow. Check ambiguous candidates, mixed units, checked versus wrapping behavior, and the [penny rounding example](Experiments/LanguageBreadth/ExpressionDesign.md#two-traps-to-avoid). Hover and navigation must identify the selected implementation. Defer custom equality and new operator tokens.
7. **Extensible embedded-language tooling** (T08, D01–D05). Try library metadata and a local JSON editing example. Keep expression trees, particular editor protocols and a fixed dialect list outside Give. Preserve ordinary string behavior with the tool absent. Map diagnostics back through indentation, escapes, Unicode and interpolation. Keep typed query parameters separate from text. Any mandatory build validation must be explicit and reproducible without the editor.

For each number record the current behavior, decision, runnable example, neighboring failure, model observations, editor check and remaining questions in the progress ledger. Distinguish research, an isolated prototype and integrated support. Report each milestone to the coordinator. If a dependency blocks one item, record it and continue independent work. Preserve the meaning of saved artifacts.

### Broader language coverage

Use these checks throughout the seven priorities. Address prerequisites such as generics, receiver validity and visibility as the examples require them.

1. Walk through the inventory with code a developer would write. Start with console apps, units of source, naming, strings and the substitution rule. Record failed guesses and confusing diagnostics. Maintain working examples and intentionally incorrect neighbors.
2. Establish the primitive, conversion, operator and expression rules. Build one reusable expression and member lookup path across files, tools and targets. Test the same programs through the editor and CLI.
3. Settle type identity, construction, accessibility, getters, updates and receiver obligations together. Try the invoice example and refactor Period into an ordinary reusable library. Keep contract failures visible through every access path.
4. Try generic containers, functions, constraints and extensions with independent consumers. Test inference, ambiguity and diagnostic quality. Use real BCL clients to distinguish a missing language feature from a missing library function.
5. Exercise control flow, collections, typed failure, resources, services and interoperability end to end. Require a portable model explanation and a small reference execution before investing in more emitters. Record any unsupported deployment capability separately from a language error.

For each step deliver something Samuel can open, modify and run. A checked interpreter is a sufficient first implementation. Report what became possible, what was awkward, which behavior needs a decision and which test now protects it. Do not declare a proposal implemented on the strength of a grammar or a single successful compilation.

**Benchmark policy for this phase.** Keep correctness checks, existing release evidence and regression smoke tests. Investigate an obvious repeated regression, runaway memory, a severe fallback or incorrect work. Keep the current comparable baseline. Defer leaderboard work, micro-tuning, new performance campaigns and target-specific rewrites until the semantics they exercise are stable. A speed ratio is never the deciding vote on a language rule.
