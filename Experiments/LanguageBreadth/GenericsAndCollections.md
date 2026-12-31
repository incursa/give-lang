# Generics and collections in Give

**Working proposal for discussion.** The [language reference](../DeveloperPreview/Language.md) describes ordinary Give. The [Pairs](../LanguageLab/examples/Pairs.gvx) and [Cart](../LanguageLab/examples/Cart.gvx) exercise below runs in the separate language lab. The broader collection APIs and block rules on this page are design proposals.

## Start with ordinary code

Suppose a customer can have several orders, each with several lines. We want the total for billable lines. Try this as the design test for collections, generic constraints and nested statements together.

```csharp
int Total<T>(IEnumerable<IEnumerable<T>> orders) where T : Priced {
    var cents = 0;
    foreach (var order in orders) {
        foreach (var line in order) {
            var amount = line.Total;
            if (amount == 0) {
                continue;
            }
            cents = cents + amount;
        }
    }
    return cents;
}
```

Each source is visited once. An empty order contributes zero. The inner `continue` advances the inner loop. A failed addition releases both cursors, innermost first. The final sum is checked in traversal order. No collection has to expose a count, index, second traversal or contiguous storage. Both uses of `amount` share one computation of `line.Total`.

### Why this currently fails

At `3334ea0`, [the loop parser](../../Compiler/Parser.Loop.cs) recognizes a special list of locals, conditional exits and calls followed by one assignment. [The binder](../../Compiler/DataCompiler.Iteration.cs) also follows helper calls and rejects loops inside a step. The [loop model](../ModelLanguage/Loops.md) carries one scalar and a stop bit. Merely teaching the parser to accept a loop in this position leaves later stages unable to verify it.

| Test on that revision | Observed |
|---|---|
| An if inside an else, with both arms returning | Accepted |
| An if expression in the loop's final update | Accepted |
| An ordinary if/else choosing which assignment to execute | GV2033, expects break or continue |
| A second update to another local | MS2001, expects the closing brace |
| A loop directly inside the loop | MS2001, expects an assignment |
| A call to a helper that performs the inner loop | GV2035, nested iteration forbidden |

Use a single recursive block grammar in function bodies, branches, loops, block lambdas and future handlers. A block holds statements. An if has two blocks, a loop has one, and applicable constructs carry a lexical context. Check individual operations against that context. A bare `break` requires an enclosing loop in the same function. An inner lambda cannot return from its caller. Each write must address a writable binding. Adding an enclosing block must never grant permissions.

Lower blocks with explicit incoming bindings, changed bindings and outcomes. A normal exit continues with the changed bindings. A loop consumes `break` or `continue` targeted at itself. A function consumes its own `return`. Unhandled exits pass outward with their cleanup obligations. A handler can intercept a matching failure. Preserve ordering, cancellation and mandatory completion even when a value is discarded. The model can encode these with branches and dependencies. No runtime object per statement is required.

**A Give-specific question for future handlers.** A lazy calculation created inside a protected block may first be demanded outside it. Decide whether a handler protects the producer or the demand. Test both directions with an unused division by zero, one value shared inside and outside, and an acknowledged write. Keep the original fault on a shared producer distinct from the value a particular handler returns. Leave `try` spelling and the exact rule open until those observations are agreed.

## Run the first generic collection

Run this from the repository root with .NET 10 and Python 3.10 or newer.

```sh
python3 -B Experiments/LanguageLab/pairs.py
```

The [exercise](../LanguageLab/pairs.py) runs the same three files in every order. It rebuilds generated Give, round-trips the executable through readable and compact models and replays checked and proof-guided requests. To try requests yourself after that check, run the following commands from the same directory.

```sh
lab=Experiments/LanguageLab
folder=$(mktemp -d)
"$lab/lab" plan Cart "$lab/examples/Cart.gvx" "$lab/examples/Pairs.gvx" "$lab/examples/Pricing.gvx" > "$folder/cart.json"
./give serve "$folder/cart.json" --checked <<'END'
{"id":"price","entry":"Cart.Cost","args":["3"]}
{"id":"grid","entry":"Cart.Grid","args":["1","0"]}
{"id":"size","entry":"Cart.CountOnly","args":["0"]}
{"id":"zero","entry":"Cart.Pick","args":["0"]}
{"id":"bad","entry":"Cart.Pick","args":["1"]}
{"id":"miss","entry":"Cart.Pick","args":["2"]}
END
```

Expect 425 cents, 30, 2, 0, DivisionByZero and 99 respectively. The third example counts a pair whose two elements would both fail. The last three distinguish a present zero, a failing element and an absent index. `AtOr` takes an ordinary lazy fallback. `Cart.Fallback` shows that even a failing fallback stays dormant on a hit.

The [Pricing library](../LanguageLab/examples/Pricing.gvx) supplies two records that explicitly implement `Priced` and an estimate with a structurally identical getter. `Sum<T>` accepts lines and fees separately. Replacing both fees with estimates fails the nominal constraint. Changing the sum to use `Quantity` fails at the generic definition because `Priced` promises only `Total`. The structural `Counted` shape requires only a readable `Count`. The lab specializes known uses. It does not yet implement arbitrary-length collections or separately compiled open generics.

## Proposed generics

1. Use familiar `Name<T>`, nested applications and `where T : Contract`. Support ordinary records, functions, methods, shapes and interfaces. Begin with invariant parameters. A conversion from `int` to `long` never retroactively changes a `Pair<int>` to a `Pair<long>`.
2. Infer from argument types, including a callback's inputs and result when known. Resolve explicit type arguments the same way. Reject conflicting answers with both spans. An empty literal such as `[]` needs a context like `List<Line>`. Diagnose an empty literal without a target type. Keep `Option<T>`, `Result<T,E>` and `Func<T,R>` ordinary generic library types.
3. Check the body once against its declared operations. Use structural shapes for a needed capability and explicit interfaces for intentional conformance. Preserve checked arithmetic requirements, implementation identity, validation, ownership and effect permissions through generic calls. A constraint cannot grant access to a private member.
4. Keep one reusable definition plus the type arguments and selected implementations in the library model. A target can specialize or share code. At final linking retain reachable closed uses and explicit exports. Tooling should show inferred types, constraints and the chosen implementation. Runtime reflection is unnecessary.

## How far should the type system go?

**Research direction, with no commitment to final syntax.** Use the familiar [C# constraint model](https://learn.microsoft.com/en-us/dotnet/csharp/programming-guide/generics/constraints-on-type-parameters) for generic declarations, then allow structural shape requirements alongside explicit interface claims. In particular, a reusable function should be able to pass a constrained argument to another function that asks for less. Require evidence from the calling signature even for uncalled functions. The types of current callers cannot justify an operation in an open body.

### A working experiment

The [Pricing](../LanguageLab/examples/Pricing.gvx) and [Forward](../LanguageLab/examples/Forward.gvx) files are complete, independent compilation units in the language lab. Run `python3 -B Experiments/LanguageLab/forwarding.py`. This is the essential rule in those files.

```csharp
public shape HasTotal {
    int Total { get; }
}

public interface Priced {
    int Total { get; }
}

public int Preview<T>(T item) where T : HasTotal {
    return item.Total;
}

int FinalAmount<T>(T item) where T : Priced {
    return Preview(item);
}
```

| What the caller knows | What the callee needs | Decision |
|---|---|---|
| An explicit `Priced` promise | `HasTotal` | Accept, the getter is guaranteed |
| A shape with `int Total` and `int Quantity` | `HasTotal` | Accept the subset, preserve the actual type |
| `HasTotal` | `Priced` | Reject, a matching estimate has no billing claim |
| A different interface with the same getter | `Priced` | Reject, the interface identities differ |
| A shape with `long Total` | `HasTotal` | Reject, the promised result type differs |

The experiment checks public getter signatures exactly and preserves the selected concrete getter or stored property through lowering. It covers a single invariant type parameter and constraint. Future refinements, lifetimes, permissions and operator modes need independent evidence. A matching getter alone can never establish a predicate about its value.

### What to take from TypeScript

| Capability | Give experiment | Boundary |
|---|---|---|
| [Narrowing by a discriminant](https://www.typescriptlang.org/docs/handbook/2/narrowing.html#discriminated-unions) | Closed alternatives for success, absence and typed failure. Reveal the payload inside its matching branch and report missing cases. | A branch can refine a particular immutable binding. Reassignment creates a new binding version. |
| [Keys](https://www.typescriptlang.org/docs/handbook/2/keyof-types.html) and [indexed access](https://www.typescriptlang.org/docs/handbook/2/indexed-access-types.html) | Preserve the value type selected by a public member. Try a typed selector first. For a reusable column descriptor, compare a compile-time member reference such as `Column<Invoice,int>` against the selector. | Restrict selection to the visible contract. Never look up a runtime string in the object's private layout. |
| [Mapped types](https://www.typescriptlang.org/docs/handbook/2/mapped-types.html) and [utility types](https://www.typescriptlang.org/docs/handbook/utility-types.html) | Compare a named result record with an explicit projection of a finite list of public members. Try a typed update with separate keep, set and clear cases. | An actual projection must omit unselected payloads on the wire. A patch must preserve invariants by validating the final value. Avoid automatically publishing future fields via exclusion lists. |
| [Conditional types and inference](https://www.typescriptlang.org/docs/handbook/2/conditional-types.html) | First try ordinary result inference, then an associated element type if several arguments must agree. | Defer arbitrary recursive type computation, union distribution and generated member names until real clients demonstrate a need. |

For example, a proposed generic `Select<T,R>` can infer `R` as `int` for `invoices.Select(x => x.Total)` and `string` for `invoices.Select(x => x.Number)`. A plain selector can calculate a value. A column descriptor could additionally identify a specific declared member for storage mapping. Keep the stronger form explicit if a client needs it. Neither choice requires exposing arbitrary expression trees or runtime reflection.

### Combining types in the lab

The [receipt experiment](../LanguageLab/README.md#composing-requirements-and-deriving-values) tests three different meanings of combining types. A shape intersection combines requirements, a record projection chooses actual data, and a discriminated union preserves which alternative supplied a value. The first two now work together in [Receipts.gvx](../LanguageLab/examples/Receipts.gvx). [PaymentViews.gvx](../LanguageLab/examples/PaymentViews.gvx) demonstrates why selecting a union-valued field must preserve its case.

For external payloads start with positive selection. Explicitly adding an invoice property should never silently add it to a receipt. Reject colliding output names. A new record gets its own identity. Selecting every property of a validated source cannot by itself give an unrelated constructor the same guarantee. Further questions include explicit renames, typed patches and versioning a public projection when a selected property changes type.

#### Library-defined type operations

The [projection trial](../LanguageLab/README.md#where-the-language-ends-and-the-library-starts) separates three kinds of name.

| Name | Meaning | Who defines it |
|---|---|---|
| A primitive spelling such as `int` | An alias, if provided, denotes exactly the same type as its full name. It must have the same arithmetic, conversions and model representation. | The language fixes identity. A fully qualified `Int32` spelling remains a design option. |
| `Pick`, `Omit`, `PickV2` | A rule over a finite set of declared public properties. Users can change the name or the rule. | An imported library or the application uses the same `projection` syntax. |
| `Ticket` | A new record with its own name, checked field types and a generated conversion. | The consuming application declares it explicitly. |

Reserve requirement intersections for structural shapes. Allow an interface to inherit a shape's requirements and add a nominal promise. An implementation must opt in. Structural compatibility alone cannot supply this promise. The `&` between two projection applications has a separate meaning in a record declaration. It joins fields from two input values and rejects collisions.

Keep the frontend responsible for applying the rules, diagnosing missing names, preserving identity and resolving the concrete reads. The executable retains selected field types, validator dependencies, demanded computations, case tags and payloads wherever needed. It has no operation named after a library rule. Tooling can retain declaration locations separately.

**Further design for optional members.** Keep `Partial` and `Required` as potential library definitions. They need a way to map *presence* across members. Selecting fields alone cannot express that. Distinguish an absent field, a present field containing the value zero, and a present field whose type is itself optional. Requiring presence must preserve the original value type. Converting incomplete data needs a checked path or a supplied default. Never invent a value. For an update use explicit keep, set and clear choices where permitted, then validate the complete replacement once. These transformations are outside the current trial.

### Packet metadata and borrowed storage

The [shape selection trial](../LanguageLab/README.md#select-by-shape) takes a single type parameter. A shape already identifies the fields and their exact types. The earlier member-list rule remains useful when callers choose the fields. Both produce ordinary derived record layouts and use the same checked conversion. No model instruction knows the name of either rule. This establishes a common result for two kinds of input. Arbitrary projection programs, transformations of presence and lifetime checking remain open.

#### What a real port needs to preserve

The motivating source is Incursa's sibling `quic-dotnet` checkout at `0c18bccb140448ae98102033468aa667e6397b7f`. Paths below are relative to that repository. These are Give design cases, independent of changes to that library or its protocol requirements.

| Source under `src/Incursa.Quic/` | Give language and model question |
|---|---|
| `QuicVariableLengthInteger.cs`, `QuicStreamParser.cs` | Can a helper read a bounded region and return typed success with a value and consumed length? Preserve cursor position, field presence and checked bounds. Demand the checks needed to accept a frame even when the caller drops its contents. |
| `QuicStreamFrame.cs` | Can a record carry a borrowed region back to a caller that still owns the input? Preserve the distinction between the encoded length field being absent and the data length being zero. Keep a stream identifier distinct from a byte count. |
| `QuicBufferLease.cs` | Can ownership move once or end once on success, early exit, failure or cancellation? Reject use after transfer. An explicit copy may outlive the lease. |
| `QuicStream.cs` | Can the same operation complete immediately or suspend while respecting ownership and cancellation? Define when the caller may reuse memory, including on failure. |
| `QuicConnectionRuntimeEventModels.cs` | Which observations require order per connection? Preserve required effects independently of the returned value. Check independence across connections before scheduling work in parallel. |

**A result type alone cannot establish a lifetime.** Suppose an integer getter reads a byte from a leased packet. Returning the integer as a lazy field might retain that read until after the pool has reused the buffer. A validator or a closure can carry the same dependency. Track the source lifetime through the graph. Allow a borrow within the owner's lifetime. Crossing that lifetime needs an owned result with all borrowed dependencies resolved, explicit ownership transfer or a diagnostic. Eager materialization can expose a dormant fault. Make that boundary visible to the author. The lab uses owned input, so its selected layout alone gives no evidence about release timing, allocation or copies.

#### When to start

Start the language trial with an in-memory input and a separately checked output. A natural first vertical slice is the existing variable-length integer helper followed by STREAM metadata and a borrowed data view. Keep transport I/O in the existing host. Include a valid empty result, a nonempty remainder, truncation, and ignoring the payload while validating the frame. For the lifetime tests, include a deferred getter, a validator, a captured read, explicit retention, cancellation and releasing the buffer before a late read. Compare typed results, consumed lengths, observed effects and buffer returns. Follow the QUIC repository's trace and verification workflow before any protocol implementation.

At Give revision `92570d8`, local byte ranges and explicit retention work. A standalone helper taking a view can compile by inlining. The same call fails with GV4002 in a package that retains the call boundary. A borrowed field fails with GV2004 in a standalone record and GV4004 in a package. A retained view result fails with GV4002. The same program should have the same lifetime rules across compilation paths, regardless of inlining. The [numeric deployment profile](../NumericHost/README.md) also lacks byte-view I/O. A checked simulation using owned byte arrays can test logic but cannot establish transport performance.

For the first matched performance trial require equivalent buffer lifetimes, work, validation, deployment and completion behavior. Begin with the existing `benchmarks/QuicStreamParsingBenchmarks.cs` input families and their allocation checks. Count bytes copied and retained as well as throughput. Test end-to-end latency, memory, loss, cancellation and concurrency separately under agreed load. Report the specific implementation revisions and their limits. A scalar kernel result cannot establish network throughput.

### Numeric code

The [.NET generic math interfaces](https://learn.microsoft.com/en-us/dotnet/standard/generics/math) offer fine-grained contracts. Start a sum with a supplied seed and a checked addition operation. A default empty sum additionally needs an additive identity. Money does not need to support division, roots or every other numeric operation to participate. A currency agreement or rounding policy is a separate rule.

On .NET SDK 10.0.302 the same generic `checked(a + b)` under `IAdditionOperators<T,T,T>` failed on `int.MaxValue + 1` and wrapped to the signed minimum on a test record that supplied only wrapping addition. The [default checked operator](https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/Numerics/IAdditionOperators.cs) delegates to ordinary addition. In Give, require an explicit checked implementation where the signature promises one. A declaration alone cannot prove arbitrary arithmetic laws. Keep boundary vectors and check the selected implementation in the model.

### Which choices belong to a library?

Two libraries may offer different kinds of lists. A library chooses the operations, storage, persistence, snapshot behavior, equality and iteration order. The language must make declared effects, aliasing, borrowing, ownership, lifetime and invalidation enforceable at generic boundaries. Leave the meaning of the short name `List<T>` open. Do not infer purity, safe replay or permission to reorder from a type name.

A read-only consumer can still observe changes made by the owner. A C# [record](https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/builtin-types/record) may hold a mutable list. In a local .NET test, appending through the original list changed the count visible through a record's read-only view from 1 to 2. An [immutable snapshot](https://learn.microsoft.com/en-us/dotnet/standard/collections/when-to-use-generic-collections#immutable-builders) retained count 1. These guarantees concern the container. Elements can have their own lifetime and mutability.

In a strict TypeScript 5.9.3 probe, a structural estimate satisfied an identically shaped billing interface. A `Pick` limited static access to the total, yet enumerating the same object still returned its memo. The checker rejected a missing key, a wrong result type and access to a receipt on the estimate branch. With `exactOptionalPropertyTypes` it also distinguished an absent patch member from assigning undefined. These are distinct design choices. Give should permit structural previews, require explicit billing conformance and test the actual bytes at a projection boundary.

## Which collection should I accept?

Use familiar names for the common combinations and let narrow structural shapes describe single operations. In this proposal `IEnumerable<T>` grants one traversal. A one-shot producer passed by ownership is consumed once. A second use needs explicit replay evidence or materialization. Keep the ownership rule visible across calls and closures.

| Need | Suggested contract | Example |
|---|---|---|
| One pass, possibly streaming | `IEnumerable<T>` | Sum prices through a selector |
| Count only | `Counted` shape | Reserve space without pulling items |
| Iterate and know the exact count | `IReadOnlyCollection<T>` | Emit a count before a payload |
| Ordered positional access and count | `IReadOnlyList<T>` | Read element `[^1]` after checking nonempty |
| Key lookup | `Lookup<K,V>` shape returning `Option<V>` | Distinguish a missing price from zero |
| Membership | `Membership<T>` shape | Validate a state code |
| Stable owned snapshot | `Array<T>` | Retain path segments for equality and replay |
| Borrowed contiguous range | `ReadOnlySpan<T>` | Parse a field and explicitly retain it if needed |

Use structural matching for operations that can be checked from their signatures. A property called `Count` by itself cannot guarantee constant cost or consistency with traversal. Require an explicit contract for those promises and test implementations against it.

A range described by a start and length can be counted, replayed and indexed without storing a million elements. A read-only view of a changing owner may reflect changes. Neither example establishes an immutable snapshot.

### Deriving a collection at build time

The [constant collections experiment](../ConstantCollections/README.md) constructs FastId's reverse index from the encoder alphabet and evaluates the same constrained generic pricing function for lines and fees. Use ordinary functions and loops for both stages. Let the initializer require a build-time result, the library define the collection and the model carry its frozen data. The external driver demonstrates the boundary before introducing production dictionary syntax.

### Proposed first library

- **Storage.** Compare a persistent list returning a new value from `Append` with a mutable list offering `Add` through exclusive access. Also try a local builder with `Freeze()`. Test `Dictionary<K,V>`, `Set<T>`, `Queue<T>` and `Stack<T>` under the same distinction. The public names and defaults remain open.
- **Keys and order.** Require an explicit equality and hash contract or a standard one for the key type. Dictionary insertion rejects duplicates. `SetItem` explicitly replaces. Try insertion order for dictionary and set enumeration, preserving position on replacement and appending on reinsertion. A map's key lookup never interprets an integer as an ordinal. Missing, present and failed lookups are distinct.
- **Indexing.** Integer indices and half-open ranges use the current receiver. `[^1]` selects the last item, `[^0..]` is empty and `[^0]` fails. From-end syntax requires a cheap exact length. `Take` and `Skip` are the streaming alternatives. An escaping slice of borrowed storage requires an explicit copy. Leave plain string indexing open until the unit is explicit.
- **Algorithms.** Try ordinary generic `Where`, `Select`, `Take`, `Skip`, `Any`, `All`, `First`, `Aggregate`, `ToArray` and `ToDictionary` functions with extension syntax. Define `First` as requiring a value and try `FirstOrNone` for optional access. A prefix requests only enough survivors. Sorting, grouping and snapshotting have explicit storage costs. A terminal must never guess a count by consuming a one-shot input.
- **Language boundary.** Give supplies type parameters, constraints, typed callbacks, normal block composition, indexing syntax, lifetime rules and a well-defined cursor protocol. The library supplies the types, algorithms, comparers and storage policies. Every acquired cursor must be released on exhaustion, early exit, return, failure or cancellation.

### Clients and next experiments

Use the [Incursa.Types client study](ExpressionDesign.md#which-collection-should-a-parameter-ask-for). Port a selector-based Money sum over a one-shot input, then a VirtualPath constructor that retains and indexes a snapshot. Try a failing third item after two matches, duplicate dictionary keys, a present zero, a captured span that outlives its owner and an inner-only break. Check both successful results and the elements, effects and faults actually observed. Compare the loop version with a generic library call and a direct model. No special compiler instruction for a shopping cart, path or currency should be necessary.
