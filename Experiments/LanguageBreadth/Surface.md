# Give language inventory

Keep these identifiers stable. The [decision register](../../docs/decisions/README.md#language-decisions-and-gaps)
maps each group to its governing rules and remaining questions. Check the
[current reference](../DeveloperPreview/Language.md) and the affected execution
path before treating an older status as current support.

Use this with the [design](../../LANGUAGE_DESIGN.md) and [current reference](../DeveloperPreview/Language.md). Read each row as a user expectation and an acceptance question. The example column deliberately includes future syntax and invalid programs. A language decision belongs here before an implementation chooses it by accident.

**Now** describes a current v3 rule in its documented scope. **Part** identifies a concrete limitation or inconsistent context. **Required** identifies an approved, pending feature. **Try** is the preferred next experiment. **Open** is a choice that needs contrasting examples. Only the [checks](README.md) claim specific automated coverage. Nothing here promises every deployment backend.

## 1 · Source and everyday editing

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| S01 | Part | A new .gv file offers a first runnable program without guessing a profile. | Start empty, type `console`, accept the snippet, save and run. Today a sibling manifest or explicit open package supplies context. |
| S02 | Now | File names and folders supply locations, never symbol identity. | Move `Label` to `Other.gv` within the same unit set. References still bind. |
| S03 | Now | UTF-8 source, case-sensitive names, precise diagnostic spans. | Put an emoji before an error. The CLI and LSP should underline the same offending token. |
| S04 | Open | ASCII identifiers today. Decide Unicode normalization and collision rules before widening. | Distinguish or consistently reject two spellings of an accented identifier. |
| S05 | Part | Preserve comments, blank lines, mixed line endings and final newline on editing. | Format around a quoted `//` without dropping trivia. Decide documentation comments and nested block comments. |
| S06 | Part | [Multiline parameter and argument lists](../DeveloperPreview/Language.md#multiline-lists) can end in one comma, including constructor calls. | Missing interior arguments and a trailing comma on a single line are errors. Type arguments and hook signatures retain their existing rules. |
| S07 | Now | Header first, declarations collected before bodies in each scope. | Entry, helper, static container, record and factory in any order. Reject cycles at the dependency, never require a manual sort. |
| S08 | Now | Interleave stored fields, operations and named validators. | Moving a method changes no constructor position. The relative order of stored fields still matters. |
| S09 | Part | Primitive type spellings are [contextual in parameters and locals](../ExpressionChecks/contextual.py). | `string text` binds a parameter. Reject duplicate bindings. Check new type names against pre-existing declarations and pinned modules. |
| S10 | Part | Invalid or unfinished input still has an editable tree. | Complete after a dot before the closing parenthesis, then after repair. Keep the next declaration after a [damaged loop](../../CompilerTests/GiveForeachRecoveryTests.cs) or [unfinished quote](../ExpressionChecks/UnterminatedTextChecks.cs). Withdraw stale package results. |

## 2 · Names, scope and packaging

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| N01 | Now | A namespace is a logical grouping spanning files. | Reorder the two [meter files](../../examples/collections/readings/README.md). Imported names and private generic calls still resolve. A private generic record signature stays file-local. |
| N02 | Part | A [pure library](../TypesBcl/ScalarText/README.md) can import other libraries by exact digest, including [generic dependencies](../GenericForeachChecks/README.md#link-through-a-wrapper). Only direct imports expose names. | A shared pin works across two wrappers. Stale, conflicting and missing dependencies fail. Ordinary partner types still belong to their defining namespace. |
| N03 | Try | Support qualified access and import aliases, without polluting every file. | `import Billing = Store.Billing;` then `Billing.Period`. Decide migration from today's shared namespace imports. |
| N04 | Now | [Nested blocks](Blocks.md) see outer locals, never later bindings or sibling locals. Named scheduling regions keep their enclosing scope. | `var a = b; var b = 1;` fails at `b`. Moving a function declaration is different. |
| N05 | Try | Reject duplicate declarations, unintentional shadowing and leaking inaccessible types. | A parameter hiding a field should require `this.name` for the field. A public method cannot return a private record. |
| N06 | Part | Public API is explicit. Namespace declarations currently default private. | A library's helper stays hidden across imports. [The same Period result](../../examples/periods/Reschedule.md#why-an-imported-result-behaves-differently) works in a linked CLI and fails with GV4011 in a package. Unify public source type access separately from host eligibility. |
| N07 | Part | `private` on a type member means that enclosing type only. `internal` means one compilation package. `public` reaches importers. | [Private operations and package imports](../../examples/access/README.md) work across source files. A pinned library grants no internal access. Field-specific and constructor access remain open. |
| N08 | Open | Choose whether file-local helpers need `file`. No `protected` without a concrete inheritance model. | Two files with identically named local helpers can coexist only under explicit file scope. |
| N09 | Part | Static types group helpers and constants without implicit global state. | `Math.Abs(x)` should work through imports and completion. Today's static helpers are local. |
| N10 | Part | Publish a stable public contract, private bodies and a versioned implementation identity separately. | Changing a private fee formula invalidates affected summaries, preserves unrelated ones and cannot silently bind an old pin. |
| N11 | Part | Lexical scope, accessibility, imports and overloads must agree among editor, packer and runner. | Private members never show as callable completions from a consumer. Rename respects unrelated equal names. |

## 3 · Primitive values and representation

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| V01 | Now | `bool` has exactly two values and its own type. | `true + 1` fails. Logical composition produces a Boolean. |
| V02 | Now | `int` and `long` are signed 32- and 64-bit. Widen preserving value, narrow explicitly and checked. | `Widen(intMax + 1)` faults before widening. Widen the operand to compute a long sum. |
| V03 | Now | `string` defaults to `text` in type positions. A visible type named `string` takes precedence. The Unicode model label stays `text`. | Mix parameter spellings across modules, declarations, hooks and results. Retain original editor spans. |
| V04 | Part | Owned `bytes` are immutable. A `view` borrows a subrange. | `ByteAt` returns 0 through 255. Check bounds before reading. `Retain` copies only the selected range. |
| V05 | Now | [Fixed widths](../DeveloperPreview/Language.md#integers-bits-and-characters) cover `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long` and `ulong`. Two operands of the same integer type keep that type. | [Check](completeness.py) that adding 1 to a byte at 255 overflows even on return to `int`. Widen first. Computed `uint` and `int` promote to `long`. Mixing computed `long` and `ulong` requires an explicit cast. |
| V06 | Try | `float` and `double` need explicit binary precision and observable rounding rules. | Test negative zero, NaN ordering and equality, infinities, conversions, subnormals and fused operations across targets before enabling. |
| V07 | Now | A `char` holds one Unicode scalar. Literal `'🎸'` and escape `'\U0001F3B8'` agree. | [Check](completeness.py) that a lone surrogate escape and `'e\u0301'` fail compilation. Converting a computed surrogate or out-of-range integer raises `InvalidValue`. |
| V08 | Try | `void` denotes a completed statement with no payload. A generic unit value, if needed, has one inhabitant. | Cannot concatenate a logging call. Returning early from `void main` succeeds. |
| V09 | Try | No implicit null default. Reference absence is explicit and narrowed under a guard. | Distinguish no name, an empty name, and failure reading a name. Interop null needs a declared mapping. |
| V10 | Part | Decimal, UUID, calendar types, durations and money belong in libraries with explicit policies. | Caller supplies entropy and time. Choosing a rounding mode changes a contract. No hard-coded currency instruction. |
| V11 | Open | Aliases preserve identity. A distinct scalar wrapper enforces construction. | `CustomerId` and `InvoiceId` may both store longs. Passing one as the other should fail. Decide syntax separately from legacy `type`. |
| V12 | Try | Enumerations and flags have a declared integer representation when needed. | Reject unknown discriminants at decode or explicitly preserve an unknown case. Zero is not an automatic valid member. |
| V13 | Try | Provide tuples for local grouping and destructuring. Use named record types for public contracts. | `(x,y)` evaluates each source once. Discarding a field cannot discard a required effect. |
| V14 | Now | [A bit](../../LANGUAGE_DESIGN.md#scalar-integer-and-bit-rules) has exactly two values, 0 and 1. Use an explicit checked cast for a computed integer. | [Check](completeness.py) that `b ^ 1` gives a bit and `b == 1` gives a `bool`. Neither type converts implicitly to the other. |

## 4 · Expressions, operators and conversions

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| E01 | Part | Same type in an ordinary value position means the same binding rights. | Replace a literal by a parameter, constant, getter, method, generic result or nested expression. Apply the [substitution test](README.md) in both operand orders. |
| E02 | Now | Inferred local types come from the initializer. No implicit dynamic type. | `var n = MakeCount();` can flow to the same call as `3`. Detect a missing return even in unused code. |
| E03 | Now | [Explicit initialized locals](Give101.md) use ordinary checked conversion in Give blocks. | `long n = 3;` widens. A runtime long needs a checked cast to become int. Reject missing initializers and invalid dormant declarations. |
| E04 | Part | Group, call, select and project any suitable expression once. | `Make(x).Name`, `(a).Name`, selected receiver and chained members. Hidden validity demand is still under review. |
| E05 | Now | Boolean short circuit and conditional expressions select one arm. Both type-check. | `false && Dangerous()` never runs the right side. An unknown name there is still an error. |
| E06 | Open | Prefer Boolean tests for new programs. Integer truth is accepted today. | Compare `if (n)` and `if (n != 0)` and give a migration path before tightening. Avoid JavaScript-style truthiness for objects. |
| E07 | Part | Familiar precedence from postfix and unary through arithmetic, shifts, comparisons, equality, bitwise and logical operations. | Parse `a + b * c` and `a << b + 1` predictably. Require parentheses when combining incompatible comparison results. |
| E08 | Now | Checked integer arithmetic includes intermediate multiply, negation and narrowing. | Division truncates toward zero. Minimum divided by −1 faults. Its remainder is zero. Zero divisor is a separate failure. |
| E09 | Part | Wrapping must be explicit and local. Preserve the operation choice through generic dispatch. | A wrapping implementation cannot satisfy a checked addition requirement merely by returning an in-range number. |
| E10 | Part | Fixed-width bitwise operators, typed shifts and rotations are portable. | Count outside 0 through width minus one fails. Keep `>>>` for logical right shift. Test negative operands. |
| E11 | Try | Define literal bases, separators, suffixes, contextual bounds and the most-negative signed literal. | `0xff`, `1_000`, `12L` and `-2147483648`. Reject separators at an edge and a positive out-of-range literal. |
| E12 | Part | Equality is type-directed. Cross-domain equality needs explicit conversion. | Numeric equality widens safely. Specify ordinal string equality, structural immutable record equality and hashing together. |
| E13 | Part | [Postfix brackets](../ExpressionChecks/Ranges.md) support byte and scalar string ranges, element reads on arrays and bit selection. | With `s = "a🎸b"`, `s[1..^1]` gives `"🎸"`. Byte slicing borrows a view. Typed array slices remain open. |
| E14 | Part | [Checked operator trial](../ExpressionChecks/Arithmetic.md) with exact types, explicit addition and division, one scalar payload and no implicit reversal. | `Cents + Millis` requires an explicit mixed signature. A method named `Add` has no special status. |
| E15 | Part | A true compile-time position accepts any permitted closed expression. | `Take(xs, Twice(5))` and a named constant agree. Report a runtime dependency as such. Ordinary runtime arguments do not inherit this restriction. |
| E16 | Try | Distinguish runtime selection from compile-time validation. | `const` declarations require a value at bind time. An ordinary ignored pure local may stay dormant. Check inlining and extraction against this rule. |
| E17 | Now | `word[0]` reads the low bit and `word[^1]` the high bit, including the sign. `word[i] = b;` rebinds a writable local and leaves earlier aliases unchanged. | [Check all eight integer types](completeness.py) against `WithBit`. An invalid index faults with `Bounds` on demand. Parameters and captures stay [read-only](../TypesBcl/Binary/README.md). |

## 5 · Strings and everyday data

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| T01 | Now | `+` concatenates two strings in source order across producer forms. | `"Hi " + Make().Name` and `Label().Read() + "!"` use the same operator as two literals. Empty strings are identities. |
| T02 | Now | Text followed by `int` uses invariant decimal conversion. Grouping and earlier text and scalar cases are unchanged. | `"n=" + 3` gives `n=3`. Reverse order offers `FormatInt`. See the [Give 101 assessment](Give101.md#t02-and-t05--assess-text-plus-int). |
| T03 | Now | Quoted strings support JSON escapes and valid Unicode. | Each [literal](../ModelLanguage/Text.md) has one slot and bounded UTF-8 storage. Exercise empty text, quotes, backslash, newline, NUL, a supplementary scalar and a bad escape. |
| T04 | Now | String constants follow the same purity and cycle checks as numeric constants. | Use `public const string Prefix = "Hi ";` across files. [Test](../LanguageChecks/TextConstantChecks.cs) both module orders and the limits on closed initializers. |
| T05 | Now | Interpolate string, int, long or bool with deterministic formatting. | [Demand checks](../ExpressionChecks/StringTemplates.cs) cover shared and distinct calls. Reject byte values and format suffixes. |
| T06 | Part | Use [named unit conversions](../TypesBcl/ScalarText/Units.md) for Unicode scalar positions, UTF-8 bytes and UTF-16 code units. | [Slice by byte or code-unit offsets](../TypesBcl/ScalarText/EncodedSlices.md). Interior byte and surrogate offsets fail. Grapheme segmentation remains open. |
| T07 | Part | [Ordinal helpers](../TypesBcl/ScalarText/README.md) now include [substring search](../TypesBcl/ScalarText/Substring.md) with a start offset, overlap and last occurrence. | Empty matches and supplementary characters use scalar positions. Normalization and culture-specific operations remain open. |
| T08 | Now | Choose the quote width, closing margin and number of dollar signs. | Edit [Packing](../../examples/learn/Packing.gv) and check CRLF, nested quotes, invalid margins and repair in the editor. |

## 6 · Functions, members and control flow

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| F01 | Part | Use ordinary typed functions with inferred local variables. Member declarations live within their owner. | Remove ceremony around `operation` experimentally. Keep explicit effect declarations where authority changes. |
| F02 | Try | Named arguments and trailing defaults bind by signature. | Reject a repeated, missing or unknown parameter. Define which published version owns a default before allowing changes. |
| F03 | Try | Prefer exact overloads, then safe widening. Ambiguity is an error with candidates. | An `int` from a getter chooses the same overload as an `int` variable. Return context alone cannot select an otherwise ambiguous call. |
| F04 | Part | A [local lambda](../ExpressionChecks/Lambdas.md) takes typed parameters, infers its result and preserves host obligations. Passing functions as data and method groups remain proposals. | `var add = (int x) => x + offset;` captures the current offset. Borrowed captures fail even for an unused function. |
| F05 | Now | A single `return` arm can omit braces. A single generic guard followed by a fallback is also legal. | [Guard checks](../ExpressionChecks/GenericGuardChecks.cs) cover fault order and imported templates. [Return checks](../ExpressionChecks/ReturnArmChecks.cs) cover nested loops and branches. |
| F06 | Try | Pattern matching supports enum, tagged alternatives, record deconstruction, type tests and guarded cases. | Require exhaustive expression matches. Reveal unreachable cases. Only a selected case may run its body. |
| F07 | Part | [Finite loops](../DeveloperPreview/Language.md#finite-loops) carry owned scalar and concrete record state. Iterate over bytes, views, text and typed arrays. | Validate a [record element](../ExpressionChecks/ArrayEachChecks.cs) and replace its array during traversal. Borrowed loop state remains restricted. |
| F08 | Part | Guarded exits and cancellation work on finite loops. Define `while`, recursion and cancellation for unknown iteration counts. | A stream stops when a target is found. Avoid mandatory compile-time unrolling. Give deep recursion a defined resource failure. |
| F09 | Part | [Tickets](../../examples/learn/Tickets.gv) binds functions to immutable lexical captures. A block body can use its own assigned locals and nested functions. | A capture keeps the old price through reassignment. Host permission is still mandatory. |
| F10 | Part | [Writable locals](../DeveloperPreview/Language.md#blocks-and-assignment) allow compound assignment and standalone increment or decrement. Indexed bits can be written. | Test `total += price;` with a saved earlier total and reject updates to read-only parameters. General indexed assignment is open. |

## 7 · Records, properties and mutation

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| R01 | Now | A concrete record is an immutable nominal product. | Two equal layouts with different names stay distinct across arguments, branches and exports. |
| R02 | Part | Constructor order follows stored fields. Construction validates a complete candidate. | Invalid values cannot enter via a factory, projection, update, generic helper or external record input. |
| R03 | Try | Named initialization, explicit constructors and private factories. | Reject a missing required member, repeated assignment or use of an inaccessible constructor. Never expose a half-built value. |
| R04 | Try | [Stored read-only properties](../LanguageLab/) and computed getters share one read syntax. | `line.Total` behaves as a pure helper. Calling a provider requires an explicit method and permission. A property with no getter cannot be read. |
| R05 | Try | `get; init;` permits writes during construction or a functional update. | Reject `line.Quantity = 2` after construction. A private initializer is unavailable to external callers. |
| R06 | Try | `with` constructs a new value, validates after all changes and preserves the old value. | [Move a meeting](../../examples/periods/Reschedule.md) in one construction. A valid pair must survive even if changing just the start would violate the contract. The example uses ordinary functions today. |
| R07 | Open | Setters require an explicit mutable owner. Compare local rebinding of a value with ordered mutation of shared state. | `a = b` followed by `a.Count++` must have a predictable effect on `b`. Do not add silent shared identity to records. |
| R08 | Part | Validity of a receiver is distinct from demand for unrelated fields. | `Pair(1,1/0).first` succeeds today where an equivalent member can fault. Validate the receiver even for a constant getter. |
| R09 | Try | Encapsulate private storage behind public properties. Distinguish public contract from serialized layout. | Adding a cached private field must not silently change equality, deconstruction or an existing wire format. |
| R10 | Open | Prefer records, modules and resources before introducing general classes or inheritance. | Evaluate a clock, a connection and a mutable collection. Require a clear identity, aliasing and disposal story for each. |

## 8 · Contracts, shapes and interfaces

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| C01 | Part | A shape describes structural access. A matching record can provide the required fields or operations. | A shape needing readable `Total` should accept stored or computed implementations. Do not demand unrelated storage. |
| C02 | Part | An interface requires deliberate conformance. | A hash and UUID may have the same byte layout. Accept an unrelated hash only after an explicit conversion and validation. |
| C03 | Try | Prefer `record R : ShapeA, InterfaceB`. Resolve each name by declaration kind. | A listed shape asks the compiler to verify a claim. Structural matches remain available. Detect duplicate parents, cycles and conflicting inherited members. |
| C04 | Part | A refinement adds a pure predicate. Establish inherited requirements before dependent checks. | A length check precedes indexing UUID byte 8. Short input fails validation without reading outside the array. |
| C05 | Part | A type or refinement test yields a positive fact tied to that immutable value and path. | Use the refined view in the then arm. No evidence flows to a replacement value, another instance or the else arm. |
| C06 | Now | A false predicate and a predicate that faults are different observations. | A failed range requirement reports Contract. Division by zero in that predicate retains its cause. |
| C07 | Part | Preconditions gate work. Postconditions gate exposure of the result, including projections. | Requesting only a decimal's scale cannot bypass a required coefficient check. An unselected alternative stays dormant. |
| C08 | Part | Allow centrally defined operations, defaults and separately supplied implementations. | A selected override must honor common preconditions and postconditions. No unselected provider runs. Test two providers with equal and deliberately different rounding. |
| C09 | Part | `Self` means the same concrete representation, including provider identity where relevant. | Reject implicit addition of cents and mills through a common erased view. Require a shared witness or explicit conversion. |
| C10 | Try | Substitutability includes permissions. A provider must not require stronger input conditions, weaken promised results or introduce new effects. | Reject an implementation that needs a write to satisfy a pure interface. Preserve checks when implications cannot be established. |
| C11 | Part | Prove only checkable facts. The runtime remains authoritative for unknown facts. | A valid version bit pattern cannot prove randomness or generation history. Test algebraic laws and rounding with examples rather than assuming them. |
| C12 | Open | Decide explicit conversion, conditional cast and failure behavior at module boundaries. | Recheck a value with a weaker producer contract. Model validation and provider pinning are distinct. |

## 9 · Generics and extensions

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| G01 | Part | [`Series<T>`](../ArrayExamples/Series.gv) and [`Dictionary<K, V>`](../../examples/collections/Dictionary.gv) are ordinary Give data records with one and two type parameters. Functions close over the caller's concrete types. | [Nested records](../GenericRecordChecks/) keep their type identity. Generic shapes and interfaces remain design work. |
| G02 | Part | Infer one or two exact type arguments from ordinary inputs. [Transit](../CollectionContracts/Stops.gv) closes a Series over a local record. [Parcels](../CollectionContracts/ParcelInvoice.gv) reads prices inside a loop. | `Identity(0)` selects `int`. A factory such as `Start<int>()` still needs its type. Conflicting or missing evidence gives `GV2084`. [Inventory](../CollectionContracts/Reservations.gv) uses a private helper in a sibling file. [Open bodies and record constructors](../DeveloperPreview/Language.md#when-type-arguments-can-be-omitted) still need explicit types. |
| G03 | Part | Check each open body, including unused helpers. [The pair checker](../GenericPairModules/Program.cs) propagates the need for equality on a key. | An unsupported key fails at specialization with `GV2089`. A helper cannot assume that every caller supplies a field named `Total`. User-declared constraints such as `where T : Priced` remain a proposal. |
| G04 | Part | The compiler can check specific operations for a closed type. [Ordinal conversion](../PairOpenChecks/OrdinalChecks.cs) must be lossless for the whole input type. | A narrow sample of a wide type still fails with `GV2091`. Choosing an arbitrary library implementation as explicit evidence for a generic constraint remains unimplemented. |
| G05 | Part | Use [typed collections](../CollectionContracts/LabelBatch.gv), [index predicates](../../examples/collections/predicates/Predicates.gv) and [typed outcomes](../LanguageChecks/RecordPublication.md). | [Optional](../ExpressionChecks/RecoveryChecks.cs) can skip an absent scalar. [Attempt and Recover](../ExpressionChecks/RecordRecoveryChecks.cs) preserve a whole record. General public generic outcomes and arbitrary callbacks still need a design. |
| G06 | Part | A visible record member wins over a free operation. A [local shape operation](../ExpressionChecks/OperationResolutionChecks.cs) can take the receiver as its first argument. | With the same `Tag`, changing `Total` from private to public changes which operation a consumer calls. Explicit extension imports, conflict resolution and a qualified escape remain proposals. |
| G07 | Try | Apply access, lifetime and effect checks to future extension methods and computed properties. | Today [private operation calls](../ExpressionChecks/OperationResolutionChecks.cs) can fail with `GV4014` and [inaccessible shape operations](../ExpressionChecks/PrivateShapeChecks.cs) with `GV2011`. A computed getter such as `line.IsFree` is still a [language lab](../LanguageLab/examples/Pricing.gvx) exercise. |
| G08 | Open | Decide generic defaults, static abstract operations, variance and higher-order constraints after the basic examples work. | Test a read-only producer and writable consumer separately before permitting variance. Keep specialization a deployment choice. |

## 10 · Collections, iteration and ownership

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| B01 | Try | Provide typed array, list, dictionary and set APIs with literals and deterministic enumeration contracts. | Empty literals need contextual type. Specify duplicate key behavior and when ordering is guaranteed. |
| B02 | Part | A sequence separates source, demand, order and termination. | Map, filter and take preserve survivor order. A completed prefix must not decode a malformed suffix. Distinguish read-ahead from decode. |
| B03 | Part | Prefer ordinary typed calls over special stage grammar. | Extract an intermediate stage into a local or helper without changing accepted input or work. Today's collection subset requires named stages and closed bounds. |
| B04 | Part | Keep streaming and materialization explicit, including replay and multiple consumers. | A one-shot input cannot silently run twice. Document fan-out buffering, backpressure, cancel and early exit. |
| B05 | Part | A byte slice is parent-relative and scoped in scalar programs and [retained bodies](../ModelLanguage/Format.md#local-byte-views). Owned retention copies the requested range. | A nested range cannot escape via a result, field, callback, capture or suspension. Zero-length at the boundary is valid. |
| B06 | Try | Define safe read and construction of binary data with explicit endianness. | Round-trip signed amounts, empty packets, truncated headers and invalid lengths independently of host architecture. |
| B07 | Open | Storage placement is ordinarily an implementation choice. Make bounded scratch, pinning and native ownership explicit if exposed. | Running out of stack cannot change the meaning of a valid value. Opaque handles require release and cannot be serialized as ordinary values. |
| B08 | Try | Collection reductions declare order, empty case and overflow policy. | Checked addition with cancellation of opposite signs cannot be freely reassociated. Report which input failed. |

## 11 · Failure, effects and long-running applications

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| A01 | Part | An application explicitly imports [Give.Console](../ConsoleChecks/README.md) and returns a status. | Flush the prompt before reading. Keep EOF distinct from a blank line. Check scalar output and [portable styles](../ConsolePortable/README.md). A pure string result grants no output permission. Stderr and environment access remain separate design questions. |
| A02 | Now | Reusing a local shares one occurrence. Repeating a call spells two. | A repeated effect must not be merged. Two consumers of a single read must see the same result. |
| A03 | Part | Readiness, selected demand, permission, successful completion and publication have separate meanings. | No header parsing for an endpoint that never asks for it. Required authorization still precedes a write. |
| A04 | Part | [Ordinary ordered helpers](../OrderedHelperChecks/README.md) preserve the declared operation and its resource across local and imported calls. | Reject hidden reads and effects in private recovery. Keep two writes on one resource in order. Reusing a receipt cannot repeat its write. |
| A05 | Part | Distinguish missing values, typed failures, cancellation, bad input at a boundary and invalid programs. | Recover only the intended failure. Do not turn cancellation into a successful default. A fault in a dormant arm remains unobserved. |
| A06 | Try | Define early return, structured cleanup, disposal and multiple-fault precedence together. | A reader closes exactly once after the last user, including failure during suspension. Specify what happens if close also fails. |
| A07 | Open | Prefer direct data dependencies for independent asynchronous work. Evaluate explicit `async` and `await` when crossing a host boundary. | A held read must not block independent reads. Test cancellation before admission, during work and after commit. |
| A08 | Part | Bound parallelism without changing permitted results. | One and many workers agree on outputs and legal traces. Scheduling policy and resource identity must be visible separately. |
| A09 | Part | Services have independent request roots and explicit shared state. | Route one request through a reused library summary. Never reuse a previous request's authorization or mutable slots. |
| A10 | Part | Completion is distinct from durable publication. | A committed write can survive a later failure. Retrying an acknowledged request needs a provider contract and idempotency key. |
| A11 | Try | Define interop signatures for nullability, ownership, numeric widths, provider failures and async adapters. | Reject incompatible provider signatures before admitting work, even for a dormant path. No machine-specific rules in an ordinary value. |

## 12 · Tooling, model and delivery

| ID | State | Rule to design or preserve | Deciding example or failure |
|---|---|---|---|
| D01 | Part | One source meaning across check, build, run, inspect, package, editor and debugger. | A backend limitation identifies an unsupported capability after binding. No silently different type rules. |
| D02 | Part | [Completion](../Editor/DEBUGGING.md#inspect-a-template-caller) supports open array loops and verified generic or indexed receivers. | A trailing dot can trigger one bounded check. Failed checks never publish temporary plans. |
| D03 | Part | Hover, definition and references use the original declaration for checked [generic aliases](../Editor/tests/genericAliases.cjs) and [public pair fields](../Editor/tests/templatePairs.cjs). | Changing the pin or invalidating a constructor must withdraw stale references. A local with the same name is a different symbol. |
| D04 | Part | A [local JSON fix](../EmbeddedLanguages/) removes one mapped comma in a versioned document. General formatting, rename and import edits remain open. | Preview the diff. Avoid changing strings, comments, shadowed locals, execution order or unrelated sources. |
| D05 | Part | Diagnostics explain the violated rule, location and repair. | Wrong type, visibility, unsatisfied constraint, unsupported backend, invalid manifest and missing host binding have distinct messages. |
| D06 | Part | Test and debug show values, skipped work, pending permissions and faults at source locations. | Reverse inspection never replays an external write. A breakpoint on an unused producer explains its absence. |
| D07 | Part | The model can be written and read independently of Give. | Compare source, hand-built and round-tripped models for values, required effects and failures. Human-readable and compact forms must agree. |
| D08 | Part | Model boundaries retain contracts, type identity and versioned provider obligations. | Inspect a standalone library before linking. Summarize per entry. Recheck only dependents when a private body changes. |
| D09 | Part | Reference execution comes first. A target either preserves that meaning or rejects it explicitly. | Run the same fixture in checked and guided modes, then each target claiming support. Preserve existing model readers. |
| D10 | Try | The everyday development loop must work on a fresh checkout. | Create a console app, add a record in another file, import a library, fix a diagnostic, set a breakpoint, test, package and run elsewhere. |
