# Specialize an entry package

Use `give package --specialize` to build for one set of exported entries. Select them with repeated `--entry` or `--record-entry` options. Without a selection the existing export rules apply. With `--catalog`, each verified family is specialized independently. The compiler API is `GiveSpecialization.Apply(EntryPackage)`. It returns a verified package in the existing model language. It never modifies the input. Omit the option to keep the previous compiler output.

[Validate a translation](../TranslationChecks/README.md) by comparing both reloaded artifacts. The independent checker distinguishes a proof over its supported inputs from a repeated counterexample or an unknown result. It exercises the original and revised Digit programs and the tariff enumeration. It never removes runtime checks or grants host access.

## Reuse a calculation across calls

[Charge several trips with one tariff](../../examples/fares/README.md) uses a runtime snapshot with a checked scalar plan. Run `dotnet run -c Release --project Experiments/SpecializationChecks -- --fare` to see inferred dependencies, actual divisions and reuse counts for source and pinned callers. The binding lives in the application. The package and scalar plan formats stay unchanged.

## Check projection across a library call

[Label Studio](../../examples/learn/LabelStudio/README.md) returns the number of sheets and their price. At 322,122,541 labels, the count fits in an `int` and the price overflows. An ordinary count projection returns 26,843,546. A `serial` statement evaluating the whole quote must preserve the overflow, even when the result only mentions the count. Putting the projection inside an ordinary helper that accepts the count of labels changes what the serial caller must finish.

The [record checks](../ExpressionChecks/RecordDemandChecks.cs) exercise individual and shared exports, including recovery around a projection and around a whole value. In a second source variant, `Require` checks the input on the count itself. Specializing just the count then removes the unused price field and multiplication. The input check must survive, and callers and producers must agree on the new internal layout. Adding a serial caller that demands the quote keeps both fields.

Run `dotnet run -c Release --project Experiments/ExpressionChecks` for this comparison.

## Compare two versions

From the repository root with Python 3 and .NET 10, run the following.

~~~sh
mkdir -p tmp
work=$(mktemp -d tmp/give-fares.XXXXXXXX)
python3 -B Experiments/ModelLanguage/specialize.py "$work/fares"
dotnet run -c Release --project Experiments/SpecializationChecks
~~~

Compare the two listings under `Fare.Fixed-original` and `Fare.Fixed-specialized`. The [fare example](../ModelLanguage/specialize.py) uses a nested record imported from source or a pinned v4 module. The fixed fare drops an obsolete calculation, two dormant divisions and a private helper. Its five bodies and 43 activities become four bodies and 24 activities. The alternative still runs when the caller supplies a dynamic mode. Selecting both entries keeps the alternatives needed by either caller. All six packages round-trip through checked loops profile 7. The tests compare the two runtime modes before and after model conversion.

The [decoder comparison](../FastId/specialize.md) records literal bytes by role. The [tariff application](../DictionaryExamples/HashTariffs.gv) uses different layouts for the same generic key type. Test both with `python3 -B Experiments/FastId/specialize.py` and `dotnet run -c Release --project Experiments/DictionaryExamples`.

## What can change

* [Known inputs](../../Compiler/EntryFacts.cs) follow ordinary calls from every export. A condition must be safe to evaluate and agree at every possible invocation. Unknown guards keep both paths. Loop steps contribute unconstrained inputs to shared callees, even through another helper. An integer column count requires successful validation of the actual literal. Invalid bytes never become a known length.
* [Branch removal](../../Compiler/GiveSpecialization.cs) substitutes the selected input, removes satisfied guards and follows the remaining dependencies from the public roots. An unknown decision leaves its checked test in place. An unused arm can no longer keep a private loop or function alive.
* [Field demand](../../Compiler/EntryDemand.cs) flows back from selected results. Each record field covers a range of leaf offsets in its original layout and owner. All callers of a retained body contribute demand. The [layout rewrite](../../Compiler/GiveSpecialization.Records.cs) keeps nominal names and owners, recomputes offsets and rewrites constructors and projections together. It drops unused private arguments and loop captures. Loop state and item stay in place. A surviving reference to a removed field vetoes pruning.
* Public inputs, record result contracts and their nested layouts keep their signatures. A root with a host requirement, non-pure operation, explicit settlement edge or recovery stays intact together with its dependencies. Packages linked to a scalar composition are returned unchanged. All emitted plans and packages go back through ordinary model validation.

The two analyses have separate work limits of 200,000 units per pass. The call analysis stops beyond 128 levels. Exhaustion discards incomplete facts. Eight passes bound repeated simplification. If convergence is still unconfirmed, the original package wins. A new source revision or a different selection starts from its own verified model.

## What to compare

Check results, checked failure and precedence, record validation, effects and authority, and which potentially failing or effectful inputs are demanded. A surviving loop must still visit the same elements and stop at the same point. The [adversarial controls](Adversary.cs) include a helper called with zero directly and a varying index through a loop. Ignoring the latter used to produce 4 for `Main(3)` instead of 20 and lose a division failure in `Charge(2)`. One permitted visit must still fail on quota before the second division.

Physical slot identities, storage size, discarded total tests, dispatches and meter debits can change. A smaller package may fit a resource limit that rejected the original. Configure deployment quotas for the emitted artifact. Its approval digest covers the new bytes. Build quotas still apply to the original required computations, even when the selected runtime application omits their results.

The [nested](NestedChecks.cs), [capture](CaptureChecks.cs) and [budget](BudgetChecks.cs) controls test both engines, checked arithmetic, depth and work exhaustion, private aliases, enumeration and repeat application. These are executable regressions. See [formal verification ownership](../../PERSISTENT_MODE.md#formal-verification-ownership) for the separate task of validating individual translations.
