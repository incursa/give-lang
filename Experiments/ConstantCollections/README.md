# Building a collection from a constant

**Design experiment.** The proposed API below would let a library author use ordinary Give to derive a lookup from one source of truth. [The runnable experiment](check.py) exercises the two compilation stages separately. The original text comparison used Give `4a29408`. Production Give does not yet accept the proposed generic dictionary declaration.

## Proposed FastId code

```csharp
private const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
private const FrozenDictionary<char, int> Digits = BuildDigits(Alphabet);

private FrozenDictionary<char, int> BuildDigits(string alphabet) {
    var map = IndexByPosition(alphabet);
    map.Add('O', map['0']);
    map.Add('I', map['1']);
    map.Add('L', map['1']);
    return map.Freeze();
}
```

The decoder uppercases ASCII, then asks for `Digits.GetValueOrDefault(c, -1)`. The encoder continues to use `Alphabet[digit]`. Editing the alphabet must rebuild both directions. The FastId library validates the alphabet, including its fixed prefix, allowed letters, size and alias policy. The generic algorithm knows nothing about FastId.

```csharp
public DictionaryBuilder<T, int> IndexByPosition<T>(IEnumerable<T> keys) {
    var map = DictionaryBuilder<T, int>();
    var position = 0;
    foreach (var key in keys) {
        map.Add(key, position);
        position = position + 1;
    }
    return map;
}
```

This sketch assumes a standard deterministic equality contract for `T`. A second overload could take an explicit comparer. A string supplies Unicode scalars in order. The algorithm requires one traversal, no indexing or preliminary count. An immutable map with value-returning updates would serve equally well. The builder example assumes exclusive local writes and transfer of ownership on `Freeze()`. It is an ordinary library type.

## Where the rules belong

| Owner | Responsibility |
| --- | --- |
| Language | Type-check an open body against its stated constraints, resolve closed types, members and comparer, and enforce lifetime and effect rules. A `const` initializer requires evaluation during the build. The same function with runtime input remains an ordinary call. |
| Collections library | Offer traversal, building, immutable snapshots and typed lookup. `Add` rejects duplicate keys. Replacement must be explicit. A missing key differs from a present zero. A shape can describe lookup methods. A shape alone cannot guarantee deep immutability or deterministic equality. |
| Build evaluator | Run the closed, verified computation using checked semantics and no host bindings. Preserve short-circuiting, lazy arguments, validation and fault order. Diagnose a bad initializer at the call with the failing operation and offending key when available. |
| Model and deployment | Encode immutable data plus its access semantics. A dense character range can use an offset and indexed data, with presence encoded separately if all payloads are legal. Sparse keys might use sorted records and a comparator. Keep concrete storage choices independent of the source API. |

Bind and check all source before evaluating any initializer. Reject cycles, external reads, time, randomness, observable writes, suspension and borrowed or mutable results. A local builder is safe only when its writes cannot escape or be observed elsewhere. Require a deterministic key policy. A host hash seed or locale must never affect artifact bytes. Reject duplicate keys under the actual comparer.

Freeze the **published result** completely. A selected integer can ignore an unused failing sibling. Publishing a pair containing that sibling must demand both fields and report the failure. A frozen dictionary cannot smuggle a failed value or deferred host read into another process. An explicit bad constant remains a build error even if final reachability removes its storage.

Use build-specific work and memory budgets with cancellation. On exhaustion, identify the initializer, resource and override. A required constant cannot silently fall back to startup. Optional folding of an ordinary call may decline without affecting program behavior. Cache by the closed dependencies, type arguments, selected implementations, compiler semantics and inputs. Invalidate an edited alphabet even if every signature stays the same. Strip build-only code after validation unless it also has runtime callers or explicit exports.

## Run the experiment

From the repository root with Python 3.10+ and .NET 10, use either command. The second adds a local checkout of the pinned C# reference.

```sh
python3 -B Experiments/ConstantCollections/check.py
python3 -B Experiments/ConstantCollections/check.py --types ../types
```

- [Reverse.gv](Reverse.gv) is ordinary Give. It reads the actual private alphabet in [Codec.gv](../../examples/fastid/library/Codec.gv). The builder validates the keys, constructs a dense range, rejects duplicates, adds the three aliases and takes an owned A–Z slice. This specific layout reserves 255 for absence. Its 107 build visits are 32 for validation, 43 for initialization and 32 for insertion. A budget of 106 stops the build. Swapping A and B changes just those entries. Duplicate, alias, forbidden U, punctuation and short inputs fail.
- [Prices.gvx](Prices.gvx) uses the separate [generic lab](../LanguageLab/README.md). A constrained function maps `Pair<Line>` and `Pair<Fee>` to integer totals. The same generic selection helper also picks a currency string. A division by zero in an unselected line stays dormant. Selecting it fails. A negative quantity fails validation and an overflowing product fails checked arithmetic. The resulting consumer returns `375 USD` or `425 USD` with no pricing code.
- The driver compiles these trusted examples, runs their closed roots through the checked host, and feeds the materialized values to a second compilation. It checks purity and closure of these fixtures. This is an external build step with no general-purpose interpreter for arbitrary build scripts. It never evaluates source in Python.

### What remains

The historical experiment used a separate application for each build step. The [production evaluator](../../Compiler/DataCompiler.Build.cs) now uses the same checked runner for pure loops and whole records. [The current FastId client](../../examples/fastid/scalars/built/Alphabet.gv) derives its table during binding. [Pricing](../../examples/pricing/README.md) uses a nested user-defined record. Generic containers and user-defined comparers remain design work. The original FastId adapter encodes the 26 output bytes as 26 scalar values in one constant string. The final package contains neither the table builder nor `Unhex`. The historical hex initializer is used only for comparison. String indexing can still scan a prefix. This does **not** establish constant-time indexing or a speedup. The second adapter now writes `const bytes` and uses [ordinary byte indexing](../DeveloperPreview/Language.md#immutable-byte-tables). It stores the 26 bytes in one constant, with no runtime builder. The compact full-service package is 7,583 bytes. Both adapters still obtain the lookup by running the builder as a separate application.

With the reference enabled, the generated client matched 4,609 full-service and 3,888 typed requests per mode. It preserved the 77-visit boundary for the largest encoded word. The [comparison driver](../FastId/library.py) checks direct sources against independently pinned modules, both model encodings and the iteration limits. The menu trial also shows that named constants in this retained profile still use calls. Two calls suffice for the base price and currency. The surcharge requires a third. Moving construction to build time and making reads cheap are separate issues. Changing quota accounting for existing packages would need an explicit compatibility decision.
