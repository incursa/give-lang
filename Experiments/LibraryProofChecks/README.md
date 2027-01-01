# Use a library theorem in Give

Suppose a library builds a table whose value at each position is the position itself. A lookup still needs a bounds check. If the library can prove the rule and the caller always supplies an in-range index on that path, the optimizer can use the index directly. In the [FastId decoder](../../examples/fastid/frozen/Alphabet.gv) this saves a 172-byte column. The original code that handles aliases and missing digits stays in the application.

## Reproduce the result

Run these commands at the checkout root with .NET 10, Node.js and a POSIX shell. The [Give declaration](../../examples/collections/predicates/Colocated.gv) leaves out the derivation. The [explicit version](../../examples/collections/Ordinals.gv) supplies it. The [JavaScript example](../PipelineJS/theorems.cjs) builds the same typed proof without invoking Give.

```sh
mkdir -p tmp
d=$(mktemp -d tmp/proof.XXXXXXXX)
./give proofs examples/collections/predicates/Colocated.gv > "$d/inferred.json"
./give proofs examples/collections/Ordinals.gv > "$d/explicit.json"
node Experiments/PipelineJS/theorems.cjs ordinal > "$d/foreign.json"
./give proofs "$d/foreign.json" > "$d/checked.json"
cmp "$d/inferred.json" "$d/explicit.json"
cmp "$d/explicit.json" "$d/foreign.json"
cmp "$d/foreign.json" "$d/checked.json"

digit_package() {
  ./give package --specialize "$@" --entry Incursa.FastDigits.Digit --const-iterations 635 \
    examples/collections/FrozenDictionary.gv examples/fastid/dictionary/Encoding.gv \
    examples/fastid/frozen/Alphabet.gv
}
digit_package > "$d/before.json"
digit_package --proofs examples/collections/predicates/Colocated.gv > "$d/after.json"
digit_package --proofs "$d/foreign.json" > "$d/again.json"
cmp "$d/after.json" "$d/again.json"
./give serve "$d/after.json" --checked --iteration-limit 0 <<'INPUT'
{"id":"last","entry":"Incursa.FastDigits.Digit","args":["Z"]}
{"id":"gap","entry":"Incursa.FastDigits.Digit","args":["U"]}
{"id":"zero","entry":"Incursa.FastDigits.Digit","args":["O"]}
INPUT
dotnet run -c Release --project Experiments/TranslationChecks -- \
  --pair "$d/before.json" "$d/after.json" --out "$d/evidence"
```

Expect 31, −1 and 0 with no loop visits. The two packages both have four retained bodies. Specialization alone keeps 60 activities and 388 bytes of columns. Adding the proof leaves 56 activities and the same 216 bytes of offsets. A hit can debit 432 logical column bytes instead of 776. The separate 992-byte theorem document stays at build time. The retained package runs on the checked and prepared .NET hosts. It still requires a host.

The last command asks a [separate validator](../TranslationChecks/README.md#independently-checking-a-read-replacement) to check the reloaded pair. It validates all 32 cells and the range 0 through 31 at the demanded read, and compares the remaining computation for every valid character. It also runs sample requests. The graph proof and the samples are different forms of evidence. Treat an unknown result as unresolved. A reproduced disagreement blocks any equivalence claim. Changes in work, byte, call or cancellation limits can change outcomes near a quota.

## How the library supplies the law

```csharp
public theorem OrdinalRead(int[] c, int i) proves c[i] == i {
    requires ForAll<int>(c, (int j) => c[j] == j);
    requires InBounds<int>(c, i);
    rewrite forward;
}
```

The same [ordinary generic functions](../../examples/collections/predicates/Predicates.gv) can run in a [constant and a runtime entry](../../examples/collections/predicates/RateChecks.gv). In the traversal, `j` is an index. The predicate sees the caller's captured values, stops at the first false result and never runs on an empty array. This preview supports an inline expression callback of type `bool(int)` for a checked unary generic array helper. The callback cannot escape, become an entry port, be stored or be forwarded as a value. The 32-input limit includes captures.

A single successful execution tells us about those inputs alone. For a symbolic premise the compiler checks the [resolved implementation](../../Compiler/GivePredicateProof.cs) after ordinary binding. It verifies a traversal from zero through each valid index, a direct call of the callback at that index, a first-false exit and a final true result. For membership it checks signed comparisons and Boolean combinations over all three regions below zero, inside the array and at or above its length. The count must refer to the array length operation on the right parameter. Renaming a helper is fine. Returning true unconditionally or admitting the index equal to the length fails verification. Unsupported equivalent implementations can also remain unproved.

Omitting `by` asks for [bounded inference](../../Compiler/GiveProofInference.cs). The search tries additive identity, matching quantification and membership premises in either order, visible earlier lemmas and symmetry. It stops after 512 units of search work. This example produces the same step as `by Instantiate(0, i, 1);`. Premise numbers start at zero. Reordering the premises reverses the citations. An invalid explicit step fails. Inconclusive inference or an unproved helper gives `GV2115`. An unavailable declaration gives `GV2113`. Omitting `rewrite forward;` leaves a lemma available for other proofs.

[Try a separate file with imports](../../examples/collections/predicates/README.md) or [two different fee schedules](../../examples/collections/Theorems.md). The same checker accepts a column described by `j + j` or `j + 7`. A theorem lives in an ordinary namespaced `.gv` file, optionally alongside its helpers. It has no executable entry or provider permissions. The command accepts a single JSON model or an explicit set of Give sources. When using multiple sources with `package --specialize`, repeat `--proofs` for each file. No neighboring proof files load automatically.

## What has to be trusted

* The [neutral reader](../Computation/Proofs/ProofModel.cs) bounds `give.theorems.v1` to 256 KiB, 32 theorems, 8 parameters, 16 premises and 16 steps per theorem, 2,048 term occurrences and depth 16. It rejects duplicate and unknown properties. Writing normalizes property order and whitespace.
* The [proof checker](../Computation/Proofs/ProofChecker.cs) rechecks the complete derivation, including unused lemmas. Its primitives cover typed variables and constants, scalar equality, checked integer addition, subtraction and multiplication, immutable integer-column reads, membership and bounded quantification. Its steps instantiate a quantified formula at a justified index, substitute a proved lemma, establish addition of zero, or apply symmetry, transitivity and congruence. The kernel checks every citation and the final equation. This is the boundary for foreign producers. There is no executable plug-in or theorem-specific trust list.
* The [matcher](../../Compiler/GiveSpecialization.Match.cs) must justify every premise at every relevant use. It validates the complete immutable column and evaluates the quantified predicate on each row with checked arithmetic. Separately it proves the index range when the read is demanded. The retained replacement may reuse one shared producer. Dropped inputs must be safe to omit. A changed cell, a potential failure, conflicting callers or an uncertain guard can prevent a rewrite. Other selected roots may still need the column.
* The [specializer](../../Compiler/GiveSpecialization.Proofs.cs) keeps ordinary specialization as the fallback. It rejects malformed or false evidence before publication. Valid but inapplicable rules leave their sites alone. Failure to converge within eight passes or exhaustion of the two-million-unit or 2 MiB analysis budgets returns the ordinary specialization. These budgets are separate from runtime limits.

A proved expression can take more space than the read it replaces. After dropping dead cells, the compiler checks the encoded package against the available byte buffer or an explicit host budget. If it cannot fit the result, the compiler returns the ordinary specialization for all roots. [Boundary checks](LimitChecks.cs) exercise wide bodies, exact fits and checked failures across continuation calls.

## Regression checks

```sh
dotnet run -c Release --project Experiments/LibraryProofChecks
dotnet run -c Release --project Experiments/TheoremSyntax
python3 -B Experiments/ModelLanguage/proofs.py
python3 -B Experiments/ModelLanguage/inference.py
python3 -B Experiments/TranslationChecks/check.py
python3 -B Experiments/TranslationChecks/ordinals.py
```

The [syntax checks](../TheoremSyntax/README.md) include older programs using contextual words as names. [Application checks](Applications.cs) cover changed values, out-of-range positions, validation, demand, mixed callers, loops, aliases and ordered effects. The [collection scorecard](../../GENERICS_PROGRESS.md#library-proofs) gives package pins, evidence and limits.
