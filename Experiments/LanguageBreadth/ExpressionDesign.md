# What can go here?

Design notes for [Give](../../LANGUAGE_DESIGN.md). The examples labeled **proposal** are syntax to evaluate. The [source reference](../DeveloperPreview/Language.md) and the [executable checks](../ExpressionChecks/Program.cs) describe today's behavior. No new syntax or model version is required to run the checks.

## One rule for a whole expression

Ask two questions at each position. What kind of thing belongs here? When does this use need it? For an ordinary value of type T, any expression supplying T with the required lifetime and permissions should work. Apply the rule recursively. Parentheses can change grouping. They should never change which types can be used.

This complete program works today.

```gv
bool main(int n) {
    return ((2 + Triple(n - 1)) * (4 - (n + 1)) < 5) == (n > 0 && n <= 3);
}

int Triple(int x) {
    return 3 * x;
}
```

For `n = 2` the left side asks whether 5 is less than 5. The right side is true. The final comparison yields false. Neither side needs a temporary variable to participate in equality. A compiler must check the whole tree, including any branch that execution skips.

| Position | What it asks for | Example to preserve |
|---|---|---|
| Operand, argument, result, condition | A value with an applicable conversion | A call returning a Boolean can replace a comparison or literal on either side of equality. |
| Target of an update | A writable place or explicit replacement of an immutable value | A computed `int` works in arithmetic. It cannot receive an assignment. Evaluate an indexed receiver and index once. |
| Function argument | A callable with compatible inputs, output, effects and capture lifetime | A lambda and the equivalent named helper should agree. |
| Type argument, closed bound, capability | A type, compile-time value or authority respectively | A runtime integer cannot fix a static layout. A resource name cannot grant access. |

Use one set of operator and conversion rules in the compiler, editor and libraries. On failure, identify the operand, what it produced and the required kind. Keep depth and resource diagnostics distinct from type errors. A valid expression beyond one target's support should get a target diagnostic.

### Demand follows the consumer

Think of pulling on the result. A use pulls its prerequisites, including the facts that make it safe to use them. A result can have siblings that also need to finish, such as a promised write. Follow those roots and their ordering edges too. Merely mentioning a value, passing an argument, creating a closure or crossing a method boundary should never by itself force the value.

| Demanded expression | If `x` is false | If `x` is true | If producing `x` fails |
|---|---|---|---|
| `false && x` | false | false | skipped, false |
| `true \|\| x` | true | true | skipped, true |
| `false == x` | true | false | failure |
| `true != x` | true | false | failure |

These examples assume no other obligation demands `x`. For equality, simplifying `false == x` to `!x` still needs `x`. The [read fixture](../ExpressionChecks/Capture.gv) passes a potentially failing comparison to a named `Both` helper. `Gated(0)` succeeds without calling the provider. `Agree(0)` with the same provider observes the failure. Parenthesizing an argument or extracting it to a shared immutable local must preserve that difference.

For every new value producer, try it in an argument on either side of a call, a constructor, an operation receiver where applicable, an operator, a return, a guard and a nested branch. Include an asymmetric consumer such as `allowed && !blocked` to detect reversed arguments. Repeat with a dormant failing producer, wrong type, repeated use and an independently required effect. Check results, observed calls, failures and editor diagnostics. A condition needs a Boolean just as a Boolean parameter does.

## Operators are contracts

**Checked prototype.** [Penny](../../examples/learn/Penny.gv) uses explicit record declarations with the familiar tokens, precedence and associativity. [The operator checks](../ExpressionChecks/Arithmetic.md) cover exact ordered types, two independent payload requirements, signed ties and guarded failure. Interface association and generic evidence below remain proposals. Start with pure, checked, same-type addition. The existing [Amounts example](../../examples/give/Amounts.gv) has an explicit `Self Plus(Self)` contract. Try allowing a contract to associate that operation with `+`. A type can also declare a local operator. The following is a spelling trial for the latter.

```csharp
record Cents {
    long units;

    public static Cents operator +(Cents left, Cents right) {
        return Cents(left.units + right.units);
    }
}
```

A method named `Add` can mean appending to a collection. Its name alone must never change the meaning of `+`. A structural shape can require an explicitly declared operator. An interface can additionally require deliberate conformance. A constrained generic body sees just its promised operations. Resolve the signature statically, preserve the selected implementation and enforce the same preconditions and postconditions as a direct call. A wrapping-only implementation cannot satisfy a checked contract.

- Keep each operand occurrence distinct. Two uses of the same binding share its result. Spelling the call twice creates two calls. Demand each required operand once and preserve ordered obligations. A user-defined arithmetic body that ignores its second parameter must not silently suppress the checked operand or its faults.
- Test `Cents + Cents`, reject `Cents + Millis` absent an explicit mixed signature or conversion, and diagnose ambiguity rather than picking by import order. Reject implicit operand reversal. Keep extension lookup from silently changing operator meaning.
- Specify evaluation separately from the operation body. `&&`, `||` and conditional choice select work. Assignment needs a location. Equality and hashing need a common definition before user keys participate in dictionaries. Even checked integer addition cannot be freely regrouped. Adding 1 to the maximum signed integer faults before a subsequent subtraction of 1.
- Defer new operator tokens and user precedence. They affect parsing, formatting and tools before names are resolved. Ordinary named methods remain the escape hatch.

### Which operands are demanded?

The [operator checks](../ExpressionChecks/OperatorChecks.cs) deliberately use a body that returns its first operand. At `n = int.MaxValue`, let `a = Cents(1)` and `b = Cents(n + 1)`. The second value will overflow if demanded. All of the following are observations from today's checked and proof-guided scalar plans.

| Expression | Observed result |
|---|---|
| `Left(a, b).units` | 1 |
| `a.Plus(b).units` with an ordinary receiver method forwarding to Left | 1 |
| `a.Plus(b).units` through an interface declaring `Self Plus(Self)` with Left as its implementation | Overflow |
| `Strict(a, b).units` with both arguments explicitly bound in a serial function | Overflow |
| The same strict call in an unselected arm | Dormant |
| `(a + b).units` under either declaration | Rejected. Neither explicitly defines an operator. |

Replacing a call with a differently bound implementation can change which faults a developer observes. For an explicit arithmetic operator, keep the same operand obligations when a provider changes. The [provider substitution tests](../ExpressionChecks/ArithmeticChecks.cs) require the same two payloads even with a constant implementation. The serial variant is a comparison case. It does not require serial scheduling of independent operands.

### Two traps to avoid

In C#, [custom truth tests](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/true-false-operators) can both report false. A custom `&&` can therefore demand its right side even when `if (left)` takes the false branch. [A null pattern](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/operators/patterns) can also disagree with overloaded equality. Both differences reproduced in a .NET 10 probe. Reserve Boolean control flow, absence tests and short circuiting to the language. Defer custom equality until its relationship to hashing, identity and generic collections is specified. For permitted arithmetic operators, hover and go-to-definition should show the resolved method, conversions and checked behavior.

An apparently reasonable arithmetic rewrite can change a price. In Incursa.Types, `Money` rounds each construction to cents using ties to even. With `penny = new Money(0.01m)`, I measured `penny / 2 + penny / 2` as 0.00 and `(penny + penny) / 2` as 0.01. Also, `Money / Money` returns a decimal while `Money / int` returns money. Preserve the selected signature, rounding points, grouping and possible failures. Purity alone never proves an algebraic rewrite valid.

## Collections and loops

**Proposal.** Supply common expression syntax and iteration rules in Give. Define representations, algorithms and storage policies in libraries. Compose small capabilities rather than treating every sequence as a list.

| Capability | Promise | Does not imply |
|---|---|---|
| Iterate | Advance a cursor, read the current element, release the cursor on every exit | Known size, another pass or a fixed order across runs |
| Count | Obtain the exact size without consuming the sequence | Indexing |
| Index | Read an element by a declared index type with defined bounds behavior | Assignment, a contiguous representation or replay |
| Lookup | Find a value by key and distinguish absence from a present default | Positional access or insertion order |
| Slice | Select a bounded subrange relative to the current view | Ownership of the backing storage |
| Update | Produce a validated replacement or explicitly operate on owned mutable storage | Permission to mutate every readable sequence |

Provide `items[i]`, half-open `items[lo..hi]`, `for` and `foreach` as familiar syntax. Choose the applicable operation by receiver and argument types. Specify units for string access explicitly. A UTF-8 byte, UTF-16 code unit, Unicode scalar and user-perceived character can have different indices.

For `foreach`, evaluate the source once. Acquire one cursor, bind a fresh iteration value on each successful advance and release the cursor on exhaustion, break, return, failure or cancellation. An early exit must skip subsequent logical elements. A provider may read ahead bytes under its buffering contract. A replay needs a replayable source or explicit materialization. Never infer a second traversal just to compute a count.

For `for`, initialize once, test before the body and run the increment after normal completion or `continue`. Skip the increment on `break` and `return`. Start with a bounded range and an explicit accumulator. Preserve checked intermediate failures and ordered effects. Introduce unknown duration loops separately with cancellation and resource rules. A parallel traversal requires an explicit contract or proof of equivalent observations. In particular, do not change which failure is reported just because a later element finished first.

### Which collection should a parameter ask for?

An Incursa.Types source review at `d6ce1c8` suggests these first library clients. The examples describe the C# library, followed by proposed Give choices.

| Client | What the code actually does | Contract worth trying in Give |
|---|---|---|
| `MoneyExtensions.Sum` | Projects each item through a selector and sums the amounts. | One traversal and a typed callable. Requiring a list would exclude streams for no gain. |
| `VirtualPath` | Accepts a sequence and copies its segments. Exposes positional access through a read-only list. | Allow one pass at construction. Retain an owned, immutable, ordered snapshot for later indexing, equality and slicing. |
| `BvFile` | Its span constructor copies bytes before storing them. | Borrow a subrange for parsing. Retain only that range if the file outlives the borrow. |
| `CurrencyCode.Metadata`, `UsaState.AllValues` | Keyed retrieval and set membership. | Ask for lookup or membership. Keep ordering and positional indexing independent. |
| `Maybe<T>.Match` and `Select` | Invoke only the selected branch or the present value's transform. | Use typed optional results for missing keys. An absent key, a stored zero and a failing lookup must remain distinguishable. |

One useful C# counterexample was `Enumerable.Range(0, 10_000_000) is ICollection<int>`. It returned true in the .NET 10 test. The [range implementation](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/libraries/System.Linq/src/System/Linq/Range.cs) represents the sequence with bounds and its [list implementation](https://raw.githubusercontent.com/dotnet/runtime/v10.0.0/src/libraries/System.Linq/src/System/Linq/Range.SpeedOpt.cs) supplies indexing. A read-only wrapper over a list also changed its count when the owner appended an item. Knowing the count, having stored elements, being able to replay them and observing a stable version are separate promises.

**Proposal.** Use structural shapes for the available operations, such as iteration, count, indexing and lookup. Combine them into familiar interfaces for common cases. Give a stable snapshot a stronger promise through an explicit type and controlled construction. A `Count` property cannot prove it. A materialization operation should finish traversal, validate the required values, release the cursor and publish only on success. Define what is stored for nested or deferred elements. A shallow copy cannot freeze a mutable referent. Preserve ordinary lazy traversal where this stronger guarantee is unnecessary.

### Ranges and lifetimes

**Integrated for `bytes` and `view`.** Use the [familiar index and range notation](https://learn.microsoft.com/en-us/dotnet/csharp/tutorials/ranges-indexes). For four elements A, B, C, D, `xs[1..^1]` selects B and C, `xs[^1]` is D, `xs[^0..]` is empty and `xs[^0]` faults. Resolve `^k` against the current view's length. Accept computed bounds like `xs[Start()..^(skip + 1)]`. Bind the receiver and each endpoint once. Require `0 <= start <= end <= length`. Never clamp, wrap or consume a one-shot stream to discover its end. Give streaming prefixes a separate operation.

Run the [byte window study and retained checks](../ExpressionChecks/Ranges.md) to try both endpoint directions, including a nested range and the difference between a bad distance and arithmetic overflow.

Slicing a scoped span borrows a shorter view with the same lifetime. Slicing an owned immutable value can share immutable storage. Explicit retention obtains an independent value. The existing [byte runtime](../Runtime/BorrowedBytes.cs) implements the scoped case. Require a lifetime diagnostic for an escaping slice, including capture by a returned lambda. Test empty and nested slices, invalid bounds, release on failure and the retained bytes after the owner reuses the original buffer. Spans should eventually support elements beyond bytes. Leave the unit of a plain string index open until it agrees with the Unicode design.

## A closure can preserve sharing

**Integrated for local calls.** [Local functions](../ExpressionChecks/Lambdas.md) are nonescaping lambdas over immutable lexical bindings. Passing a function to `Map` below remains a proposal. Keep an environment of the producer references needed by the body. Capture the binding once, evaluate its value when demanded and respect any independent validation, serial or completion obligations. A body can receive these references as extra arguments in known calls. Inlining is optional.

```csharp
var fee = Fee();
var adjusted = prices.Map(price => price + fee);
var separate = prices.Map(price => price + Fee());
```

The first body can reuse one fee across all demanded items. The second asks for a read per demanded item and needs an operation that permits that effect. A pure map must reject such a body. Capturing an effectful producer retains its dependency and permission requirements, even if the lambda's own arithmetic is pure. Capturing a binding must not transfer authority to arbitrary later callers.

The [runnable equivalent](../ExpressionChecks/Capture.gv) uses named calls and one manually supplied extra argument. Both execution modes leave a failing read dormant if no call needs it, including when two calls both take a branch that ignores the fee. An invocation that needs the read observes its failure. Two uses of a bound fee read once. Two fresh expressions read twice. The next request gets a new environment.

The unit of sharing is one binding in one invocation. Two reads may return the same amount. Distinct demand alone promises neither different values nor a particular order. If the requirement is “read again after publishing”, declare that ordering on the same resource. If both calls must happen even when no value is used, give them explicit completion obligations and specify failure behavior.

`TwoItems(10)` calls `Twice(10, Fee())` twice. With successive fees of 1 and 2, four uses produce 46 and exactly two reads. At zero the same code makes no reads. An attempted refactoring to `Discount(price) + Discount(price)` hits a current limit. [Retained callees](../Computation/EntryRegistry.cs) must have pure requirements. Passing the two read expressions into a pure helper works. An effectful local function now keeps these operations in the owner’s body and still requires explicit permission. See [LocalFees](../ExpressionChecks/LocalFees.gv). A call that would exceed its host plan reports `GV2039`.

The [scanner exercise](../ExpressionChecks/Batch.md) distinguishes skipping the rest of a loop body from terminating iteration. It also checks the first use of a captured calculation, including when its result is zero.

### Which loop binding survives?

On .NET 10, invoking three C# lambdas after the loop produced the following results. The [C# capture rules](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/language-specification/expressions#122262-captured-outer-variables) describe variables, and [foreach](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/language-specification/statements#1395-the-foreach-statement) binds its element inside the loop. The generated delegates in this test referred to compiler-generated objects. That representation is an implementation choice.

| Capture created on iterations 0, 1, 2 | C# observed later | Give proposal |
|---|---|---|
| `for` counter declared in the initializer | 3, 3, 3 | 0, 1, 2 |
| A local copy declared in the body | 0, 1, 2 | 0, 1, 2 |
| `foreach` element | 0, 1, 2 | 0, 1, 2 |

Give should bind the current iteration's immutable version on entry to the body. Advancing creates the next version. Capturing that version need not compute it. A binding declared outside the loop is still shared. Invoking saved functions in reverse order should return 2, 1, 0. Failure in a skipped iteration should stay dormant unless an independently required effect demands it. Escaping functions are a future acceptance case.

**A counterexample.** [FoldCapture.gv](../ExpressionChecks/FoldCapture.gv) puts a read-only coefficient into the loop's initial record. For `n = 0`, the coefficient `60 / n` fails while constructing the seed. A loop that only needs the coefficient in the body should return zero. An explicit guard fixes this specific example. In general even a nonempty loop can ignore a capture on every iteration. Keep the initial accumulator and the lazy environment separate.

Before allowing escapes, specify these cases.

- A returned closure may retain owned immutable values. A scoped byte view cannot outlive its owner. Require an explicit copy when ownership must change. Do not implicitly complete all fields just to retain one projection.
- A lambda inside a loop captures that iteration's binding. A changeable accumulator is a separate value carried from one step to the next. Shared mutable capture requires an explicit cell with identity, lifetime and ordering.
- Sending executable behavior to another process requires a known body, portable environment and verified bindings. An ordinary closure is local by default. A closure need not expose source syntax to its caller.

## Embedded languages

**Proposal.** A query is data. A lambda is executable behavior. Omit expression trees. Keep any editor protocol, plugin registry and list of recognized languages outside the language and computational model.

### Raw and interpolated strings

Try the [C# delimiter rules](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/tokens/raw-string). A raw literal opens and closes with the same number of quotes, at least three and more than the longest embedded run. Backslashes and ordinary quotes are data. In multiline form, remove the closing line's indentation from content lines, diagnose inconsistent indentation and preserve interior line endings. Keep literal escaping independent of interpolation. These examples now run in [Give v3](../DeveloperPreview/Language.md#raw-strings-and-interpolation).

```csharp
var example = """"She typed """three quotes""" here."""";
var count = 3;
var title = $"Boxes: {count + 1}";
var document = $$"""
    {
      "title": "Boxes",
      "count": {{count + 1}}
    }
    """;
```

The last value contains ordinary JSON braces and the number 4. The dollar count sets the number of braces that open a hole. With no dollars there are no holes. Treat a hole as an ordinary full expression with its own source span, including nested calls, quoted strings and grouped operations. Require a defined, deterministic formatting operation. Make cultural formatting explicit. A demanded string needs its holes once each with ordered obligations preserved. An unused string alone should trigger no reads. A raw literal without holes should produce the same typed string as the equivalent escaped literal. Test both against the same Unicode, size and validation rules.

Interpolation renders text. It cannot guarantee valid JSON escaping or SQL parameter binding. Use a serializer for arbitrary JSON values. Any future structured template API should retain typed values separately from literal segments until a library encodes them.

### Optional language services

The [Cards trial](../EmbeddedLanguages/) implements optional parameter comments, binding by resolved function and formal slot, advisory JSON syntax, typed opaque holes and exact source fixes. The following query design remains a proposal. The offline test uses a fixed query and a local schema fixture.

An open-ended syntax identifier on a parameter or a library type, analogous to [StringSyntaxAttribute](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.codeanalysis.stringsyntaxattribute?view=net-10.0), is enough for editor discovery. An unknown identifier leaves an ordinary string. Keep spans for indentation removal, escapes and holes in the editor. An optional tool must never affect whether the same build succeeds.

Let a library annotate a parameter with an embedded language and dialect. For example, a PostgreSQL library can mark the first argument to its query builder as SQL. The following is illustrative caller syntax. The provider and parameter API are proposed.

```csharp
var command = Orders.Query("SELECT total FROM orders WHERE id = $1", orderId);
```

The normal Give parser owns the literal, escapes and source spans. The editor can offer completion and diagnostics through a local language service for the decoded string. Remap positions through escapes, supplementary characters and edits. Return only fixes that can be mapped accurately. Preserve normal string behavior in the absence of a plugin.

Pass values as typed parameters, separately from query text. Never splice data into the SQL grammar. Syntax checking can be optional for static text. A library can require a pinned, deterministic validator with an explicit schema for stronger build checks. Dynamic strings still need runtime validation. Creating or editing a query does not open a database connection. Execution requires a separately declared provider. Do not send source to a remote service implicitly.

Test a syntax error after an escaped quote and emoji, an invalidated schema, a parameter mismatch, an editor without the plugin and dynamically supplied input. Highlight the error in the original Give document.

## Bits and shared updates

Give already supports signed fixed-width bitwise operations, shifts, rotations and checked byte access. Keep a pure calculation like `word | mask` separate from changing a shared word.

**Proposal.** Prefer an immutable result, private buffers or a local mask per worker followed by an OR reduction when no intermediate value is observed. If two workers read zero then write 1 and 2 independently, the final word can be 1 or 2. Two atomic OR operations on the same word must leave 3. Distinct bit indices do not establish exclusive ownership of the physical word.

Make atomic operations explicit library capabilities backed by model operations with defined location identity, width, alignment, ordering and returned value. Start with sequentially consistent word operations and a single shared location. A target may use native support or an equivalent serialized implementation. Two atomic operations do not make a multiword update transactional. Publication, cancellation after an update and durable storage each need their own rules. A private value's stack or heap placement stays an implementation decision.

## Reproduce the evidence

From the repository root with .NET 10, run `dotnet run -c Release --project Experiments/ExpressionChecks`.

The [test program](../ExpressionChecks/Program.cs) compiles 13 Boolean-producing forms in both positions across four operators, a free function, a static method, an instance method and a record constructor. Four input patterns give 5,408 evaluations per execution mode. It round-trips checked scalar and entry models and checks nested arithmetic, short circuiting, invalid operands, shifts, capture observations and the fold counterexample. These are bounded examples using named functions. They do not implement lambdas, new operators, general collections, embedded editing or shared atomics. The C# comparisons and Incursa.Types observations above are separate design evidence. The Give suite has no dependency on that library.
