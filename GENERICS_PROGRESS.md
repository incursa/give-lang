# Can I build my own generic collection in Give?

**Yes.** [Specialize a frozen lookup](#selected-roots-and-sparse-keys), [build a direct lookup from the alphabet](#direct-lookup-work) or [try general keys](#dictionary-work). Signed main gained variable lengths in `2148299199437f21da46cef552d80e1dfad8b3fc`. [Series.gv](Experiments/ArrayExamples/Series.gv) defines an immutable collection with `Start<T>`, `Push<T>`, `Change<T>` and `Read<T>`. [Growth.gv](Experiments/ArrayExamples/Growth.gv) calls the same builder in three constants and with a runtime length. Try [the two calls](Experiments/DeveloperPreview/Language.md#grow-an-immutable-collection) or run `dotnet run -c Release --project Experiments/ArrayExamples`.

[FastId](examples/fastid/array/README.md), [delivery tariffs](Experiments/ArrayExamples/Tariffs.gv) and [train labels](Experiments/ArrayExamples/Legend.gv) import the same file. The decoder creates 43 signed positions in 75 build visits. Looking up Z takes zero loop visits and returns `"31"`. The [array verification record](GIVE_PROGRESS.md#variable-size-generic-collections) tracks this revision separately from the clean release.

## Select a payload by integer key

The [bin label library](Experiments/CollectionContracts/LabelBatch.gv) stores its integer keys and payloads in private columns. The constructor checks their lengths. One guarded pass keeps the last match. A Boolean in the public result distinguishes a missing item from a stored zero. [Run the callers](Experiments/CollectionContracts/README.md#find-and-filter-rows) to compare source with pinned libraries, ordinary execution with checked execution, and exact budgets with one fewer visit.

Use one assignment to the same accumulator in each arm. The [supported loop shapes](Experiments/GenericForeachChecks/README.md) still require a known array source. This example needs neither an implicit equality operation on an unknown payload nor a callback supplied at run time. General constraints and inferred type arguments remain separate work.

## Compose generic results

The [bin card](Experiments/CollectionContracts/BinCard.gv) passes a `Batch<T>` through one record and returns the library’s `Lookup<T>` inside another. The [stock history](Experiments/CollectionContracts/StockHistory.gv) keeps a snapshot before an edit and another after it. These two applications exercise nested concrete and open records, matching labels, stored zero, blank labels and missing values through source, pinned packages and linked scalar calls. The [checks and ownership rules](Experiments/GenericForeachChecks/README.md#store-a-record-in-a-field) cover both levels of private data.

The [station directory](Experiments/CollectionContracts/Platforms.gv) uses `Directory<V>` with a private `Dictionary<string,V>`. Its two payloads are platform numbers and display names. A short call like `Register(numbers, "B", 2)` infers `V` from the directory and the new value. Inside `Register`, pass both slots explicitly as `Add<string,V>`. The [caller checks](Experiments/CollectionContracts/platforms.py) cover ordinal Unicode keys, the difference between a missing label and a stored blank, and the exact visit budgets. The open checker also accepts `Dictionary<K,int>`. A forwarded lookup then requires equality on `K`.

## Ordinary predicates

**Outside-library exercise.** The [local trial kit](GIVE_PROGRESS.md#current-preview) includes a five-band tariff under `Flight/`. Its `Rows.gv` defines ordinary `Each<A>` and `ContainsIndex<A>`. Both run in a constant, a runtime billing check and a separate theorem with the membership premise first. From the kit root, run `python3 -B verify.py --run`. The signed compiler accepts the inferred proof and keeps the runtime loop in the billing check. At the guarded quote it replaces the 64-byte price column with `seat * (seat + 1)`. Changing the last charge from 20 to 21 or admitting index 5 keeps the original read. An inclusive length test and an unconditional success in the traversal both fail proof checking with GV2115. The independent checker proved the reloaded pair over signed inputs and compared 39 sample cases. The sealed v19 helper pin is `b8d3a9640a4d6262095d78abb4792e80a2a0258df9443f435bd7d305d107fbd1`. With the inclusive bound the old pin fails. Repinning admits the changed code, changes `Built()` from true to false and still fails the theorem. The read has to be justified at each use.

**Signed `2ee5a4485c429e76a2f42aa2a7af01733cb7d56a`.** A [proved expression can exceed the storage limit](GIVE_PROGRESS.md#plan-and-package-limits). Run `dotnet run -c Release --project Experiments/LibraryProofChecks` for 918 checks of the 256-activity and 16 MiB boundaries alongside the earlier 1,512 checks. Oversized candidates keep the ordinary specialization byte for byte. Guarded arms stay inside their selection when the compiler divides a large function. The [independent checker](Experiments/TranslationChecks/README.md) returned unknown on the exact 255- and 256-activity examples. The sampled outcomes and visit traces agreed.

Signed `c765a6005dd71c1c5317089639645d52cec758e6`. The [independent translation checker](Experiments/TranslationChecks/README.md#independently-checking-a-read-replacement) also checks the two actual `Shipping.Quote` artifacts over all signed inputs. Both retain the validated length test. The proved replacements use the original row index once or twice. See [the replay log locations](GIVE_PROGRESS.md#ordinary-predicates).

The [ordinary generic helpers](examples/collections/predicates/Predicates.gv) now work in runtime, constant and proof calls. See the [assignment record](GIVE_PROGRESS.md#ordinary-predicates), [source example](examples/collections/predicates/README.md) and [proof guide](Experiments/LibraryProofChecks/README.md). Both file arrangements use ordinary `.gv` source. The callback accepts an integer index and returns a Boolean, captures owned values, and stays within the call.

| Reproduction from the checkout root | Checked result |
| --- | --- |
| `./give proofs examples/collections/predicates/Colocated.gv` | 992 bytes, SHA-256 `89020f0eef0b4ee3fb3116c4bb09b2421b74630fb606cd8cd61d35d9bae4b65c` |
| `./give proofs examples/collections/Ordinals.gv` and `node Experiments/PipelineJS/theorems.cjs ordinal` | Identical explicit Give and independently authored JavaScript models |
| `./give proofs examples/collections/predicates/Predicates.gv examples/collections/predicates/ImportedOrdinals.gv` | 988 bytes, separate namespace, SHA-256 `8fd20884a07401273f8911f3350a11c5b2c5b630d53dc744922defcade18c9b6` |
| `./give proofs examples/collections/predicates/Predicates.gv examples/collections/predicates/RateLaws.gv` | Doubled and shifted rows, 2,315 bytes, SHA-256 `f6a4effdab9682937b02bda17bc866182cfa7a750c6b7d5eadf8dad6d912cc80` |
| `python3 -B Experiments/ModelLanguage/inference.py` | The renamed helpers, checked model reader and both runtime modes agree on the current and reloaded packages. Changed bodies can change results and invalidate a proof. |
| `dotnet run -c Release --project Experiments/LibraryProofChecks` | Premise reordering, visible and shadowed names, unused declarations, changed cells, loops, validation, short-circuiting, aliases, checked failures and ordered effects |

The v19 module for `Give.Predicates` has pin `9743193dce700cedf9f4228941617b9bf1d801a7fe3ac1a52b10a657f17c59e7`. The [rates consumer](examples/collections/predicates/RateChecks.gv) uses three build visits and gives the same package from source or the reviewed module, SHA-256 `80b2f9dfd578edbd1b9d3cceee192410ce5eada46934ada5ad05ddfefffae127`. The [second build](examples/collections/predicates/BuildChecks.gv) takes six visits. Returning true from a helper or accepting an index equal to the length cannot establish the corresponding predicate. An opaque body or unproved equation gives `GV2115`. A missing helper gives `GV2113`. Execution of one finite input supplies no general proof.

## Library proofs

[Use the Give theorem or an independent proof producer](Experiments/LibraryProofChecks/README.md#reproduce-the-result) on either library version. The pinned offsets and the ordinary specialization below are unchanged. Four bodies remain because callers still use the original index, conditions and fallback.

| Digit, both library versions | Bodies | Activities | Stored bytes | JSON | Compact GML | Logical bytes on a hit |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Ordinary specialization | 4 | 60 | 388 | 12,130 | 1,137 | 776 |
| With checked library evidence | 4 | 56 | 216 | 10,991 | 930 | 432 |

The proved package has SHA-256 `e0719abeed5bcb9a598291085f5937e88a20cbab47c0d2f3d1b62f75cb4b8b52`. Its only column has SHA-256 `0500777e710f5120f70a6bcd118d973a30fbbef60a3e4ccf07377b2440f3f5de`. The [translation validator](Experiments/TranslationChecks/README.md) independently checks the demanded index over the entire character domain on reloaded artifacts. The [reference replay](Experiments/FastId/proofs.py) separately compares 4,609 full and 3,888 record requests in each mode on the original, specialized and proved packages with C# revision `d6ce1c8392aa76149374b08d9cdb97c66d5f2084`. Run `python3 -B Experiments/FastId/proofs.py --types ../types --evidence tmp/digit-proof` with that checkout and a new evidence directory. The exact retained entry requires a host. Logical work and calls can change. Neither the proof nor these finite comparisons assert equivalence at every quota.

**Baseline control.** The signed baseline `3615cf86f1b1cb535d2eebdc8fc48d210c41246a` retains 388 column bytes after ordinary specialization. Reproduce the baseline in a new directory.

```sh
mkdir proof-baseline
./give package --specialize --entry Incursa.FastDigits.Digit --const-iterations 635 \
  examples/collections/FrozenDictionary.gv examples/fastid/dictionary/Encoding.gv \
  examples/fastid/frozen/Alphabet.gv > proof-baseline/ordinary.json
shasum -a 256 proof-baseline/ordinary.json
```

Expected SHA-256 `89ce69f0d6c99cb1158e3801d31e46060dbec1ccfbf2ad2d9db10f90b66b9bfb`. The result with checked library evidence is **216 bytes**, exactly the original offsets. The other 172 bytes encode values 0 through 31. Prove the row relation from the immutable data and guard each demanded read against both bounds before replacing it with its index. The zero sentinel still denotes a gap. Aliases and input policy belong to the application.

Scale owns the library statement, proof and oriented rule. Worker 03 owns the bounded evidence checker. The lead owns propagation, index bounds, optimization and the CLI. Formal verification independently checks both deployed models. Worker 08 covers negative cases and unrelated libraries, 31 checks the retained FastId ports against C#, and the JavaScript and Wasm owner checks GML and service execution. See the [restart instructions](PERSISTENT_MODE.md#library-proofs-and-model-rewrites).

The acceptance gate includes changed values and offsets, stale or missing evidence, invalid derivations, alternate callers and roots, validators, effects and lazy faults. Keep bounds failures, aliases, holes and position zero observable. Preserve the original pins, verify the whole character domain, compare the actual stored data and meter changes, and distinguish a proof from sampled parity. The compiler cannot assume a library, record, method, field or customer identity.

## Selected roots and sparse keys

Signed in `406a976003ff425d67256e6fc15a2cedde389831`. **Try `./give package --specialize --entry Incursa.FastDigits.Digit` with the [three source files](examples/fastid/frozen/README.md#try-a-hit-and-a-miss).** Both versions of the library now produce the same specialized decoder. Its SHA-256 is `89ce69f0d6c99cb1158e3801d31e46060dbec1ccfbf2ad2d9db10f90b66b9bfb`. The [test](Experiments/FastId/specialize.md) reopens the executable and identifies each stored column by its complete bytes. The ordinary package command still emits the original representation for a given source.

| Selected entries | Library and mode | Bodies | Activities | Column bytes | JSON bytes | Compact GML |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Digit | [Original](Experiments/DictionaryExamples/Direct.gv) at `4aa68a7` | 5 | 96 | 560 | 18,976 | 1,638 |
| Digit | [Current](examples/collections/FrozenDictionary.gv), ordinary | 6 | 154 | 560 | 29,300 | 2,084 |
| Digit | Either, specialized | 4 | 60 | 388 | 12,130 | 1,137 |
| Digit and SymbolAt | Either, specialized | 6 | 70 | 560 | 14,961 | 1,551 |
| SymbolAt | Either, specialized | 3 | 11 | 172 | 3,007 | 518 |

Only the 172 value bytes and 216 offset bytes remain for Digit. The 172 key bytes and both fallback loops disappear. Selecting ordered enumeration alongside Digit keeps the keys. Selecting only enumeration leaves the keys alone. All five cases build from the same application alphabet. Z returns 31, U returns −1 and O returns 0 under a zero-visit limit.

~~~sh
mkdir -p tmp
work=$(mktemp -d tmp/give-selected.XXXXXXXX)
python3 -B Experiments/FastId/specialize.py --report "$work/inventory.json"
python3 -B Experiments/ModelLanguage/specialize.py "$work/fares"
python3 -B Experiments/TranslationChecks/check.py "$work/evidence"
dotnet run -c Release --project Experiments/SpecializationChecks
dotnet run -c Release --project Experiments/DictionaryExamples
node Experiments/NumericWasmChecks/hash-dictionary.cjs "$work/sparse"
~~~

| Owner | Evidence and limits |
| --- | --- |
| Compiler and integration | [Ordinary calls](Experiments/SpecializationChecks/README.md) propagate known conditions. An imported fare and a private calibration record lose their alternative helpers. A dynamic selection keeps both choices. |
| Field demand | The pass combines all selected uses, rewrites nested projections and removes unused private call arguments and loop captures. [Rows](Experiments/DictionaryExamples/HashTariffs.gv) keeps two 92-byte columns and drops its 144-byte index. Position needs keys and index. |
| Library and client | [FrozenDictionary](examples/collections/FrozenDictionary.gv) chooses direct offsets, a small scan or bounded hashing in Give. [Tests](Experiments/DictionaryExamples/HashChecks.cs) cover collisions, signed extremes, zero, misses, duplicates, replacement, snapshots, boundaries and reproducible builds. |
| FastId, editor and deployment | Source and pinned v15 imports agree. [Editor controls](Experiments/Editor/tests/hashDictionary.cjs) cover unsaved repairs and privacy. [Standalone numeric tests](Experiments/NumericWasmChecks/hash-dictionary.cjs) exercise static lookups on CLR and Wasm. Package specialization applies to the checked entry model. |
| Formal verification | Two counterexamples involving hidden callers are [permanent tests](Experiments/SpecializationChecks/Adversary.cs). An [independent checker](Experiments/TranslationChecks/README.md) proves the ordered demand graphs match for both Digit pairs and tariff enumeration. It checks matching visits under the same iteration limit. Finite work limits, call limits and cancellation remain outside this proof. |

Keep the [current source and full release status](GIVE_PROGRESS.md#current-preview) separate. The implementation lead owns integration, public interfaces and release validation. Open work includes checking more transformations independently and extending supported loop and record shapes. No elapsed-time conclusion follows from these counts.

## Dictionary work

**Signed in `622ac52d9cb5e79672292b136ca333405d72ea79`.** [Dictionary.gv](examples/collections/Dictionary.gv) defines `Dictionary<K,V>` and all nine operations in ordinary Give. [FastId](examples/fastid/dictionary/README.md) stores character keys and integer positions. [Tariffs](Experiments/DictionaryExamples/README.md) stores exact string keys and validated rates. Both import this library from source or with the v15 module pin `19ad2b0c0c77354c9975a167c095bd3fbd133abfd2f91c601b9cdbd54174ac72`. The [alphabet](examples/fastid/dictionary/Encoding.gv) shared by encoding and decoding has pin `52630554a5c3c42fefd2f19923ca7d09311a8c811b2f1ba52f2ee0dce55859c9`.

~~~sh
python3 -B Experiments/FastId/dictionary.py
dotnet run -c Release --project Experiments/DictionaryExamples
dotnet run -c Release --project Experiments/PairOpenChecks
node Experiments/NumericWasmChecks/dictionary.cjs "$(mktemp -d)/output"
~~~

The client loop and duplicate checks run during initialization. A separate runtime caller can execute the same builder. A duplicate `Add` or missing `Replace` fails the contract. Replacing an existing value keeps the original snapshot and insertion order. `Size`, `KeyAt` and `ValueAt` expose enumeration without writable aliases. Clients cannot directly touch either array. [Run the example requests](Experiments/DeveloperPreview/Language.md#use-a-dictionary-in-two-programs) or reproduce the [C# comparison](examples/fastid/dictionary/README.md#checks). Changing just the alphabet reverses both directions.

| FastId decoder | Build visits | Visits for Z and missing U | Stored column bytes | Package JSON bytes | Compact bytes |
| --- | ---: | ---: | ---: | ---: | ---: |
| Positional Series | 75 | 0 and 0 | 216 | 7,761 | 689 |
| Linear Dictionary | 528 | 32 and 32 | 344 | 11,646 | 1,099 |
| Original FrozenDictionary | 635 | 0 and 0 | 560 | 18,976 | 1,638 |
| Current FrozenDictionary | 635 | 0 and 0 | 560 | 29,300 | 2,084 |
| Specialized FrozenDictionary | 635 | 0 and 0 | 388 | 12,130 | 1,137 |

These figures cover the decoder entry alone. Loop visits exclude copying and validation. Repeated append copies old cells. Numeric CLR and Wasm accept static lookups. Dynamic insert and replacement and owned text or bytes still use the checked hosts. The [ledger](GIVE_PROGRESS.md#ordinary-dictionary) distinguishes source verification from the full preview.

## Direct lookup work

**Signed in `4aa68a7d178ba4154382fe13309f5d7b558ec8a5`.** [FrozenDictionary.gv](examples/collections/FrozenDictionary.gv) serves FastId and validated tariffs. Use `Freeze<K,V>` on an owned value. The original library chose direct indexing or a scan. The latest version can also hash sparse keys. [Run a hit, a gap and an alias](examples/fastid/frozen/README.md#try-a-hit-and-a-miss) or [look up city rates](Experiments/DeveloperPreview/Language.md#choose-a-direct-lookup-at-build-time). The current v15 pin is `7e35305643651bb2866c882514867f4cfec04ff078ba6cdec4d53f1c78a3ca59`. The [original library](Experiments/DictionaryExamples/Direct.gv) retains pin `90ef43b9f83a58501795309cc39c210edbd4971b604e4df6da3bacca708d4a74`. The signed source pins and the full release status are tracked in [Give progress](GIVE_PROGRESS.md#current-preview).

~~~sh
python3 -B Experiments/FastId/frozen.py
dotnet run -c Release --project Experiments/DictionaryExamples
node Experiments/NumericWasmChecks/frozen-dictionary.cjs "$(mktemp -d)/output"
python3 -B Experiments/NumericHost/dictionary.py --aot
~~~

Use `python3 -B Experiments/FastId/frozen.py --types ../types` for the original C# corpus. Both checked and four-worker execution cover 4,609 scalar and 3,888 typed cases each. The 130 individual digit requests run with a zero iteration limit. The emitted decoder keeps a guarded sparse fallback and three columns. It has no table builder. Changing just the last offset changes `Z` from 31 to 0. Changing just its value produces 42. Corrupting the final key leaves the dense read intact and fails the sparse control.

The last two checks put the library bodies into standalone scalar projects. These exercise direct WebAssembly and CLR calls, including a static Native AOT host. The AOT check requires the [native publishing prerequisites](Experiments/DeveloperPreview/Release.md). The multi-entry package comparisons use the checked and prepared hosts.

[Independent analysis of the emitted Digit entry](Experiments/SafetyChecks/FrozenLookupStudy.md) covers the 1,112,064 valid Unicode scalars in 46 disjoint parts. It finds 35 accepted characters including aliases, eight gaps inside the index and 1,112,021 outside. It checks that no part demands a key read or loop. The replay samples 132 inputs. Run `dotnet run -c Release --project Experiments/SafetyChecks`. The conclusion applies to this checked artifact and alphabet.

**Tradeoffs.** For a nonempty range the index is limited to 256 cells and twice the entry count. The library avoids dangerous subtraction across the full signed domain. For sparse sets of 8 through 256 keys a table with twice the count plus one slots uses bounded linear probing. Other sparse sets keep an ordered scan. FastId takes the dense path. Only the offset and value columns are consulted on a hit. The positional array still occupies less space. Repeated immutable append copies old cells. The [signed range and offset checks](Experiments/DictionaryExamples/DenseIndexChecks.md) document what was proved for particular programs and what depends on trusting a reviewed build.

**Parallel work.** The [read capability study](Experiments/CollectionContracts/README.md) separates counting, indexing, lookup and enumeration from ownership and mutation. The library, type checker, FastId, tariffs, editor and backend owners supplied separate implementations and tests. Formal verification checked the guards independently. The implementation lead integrated them. General traversal over a user type, enforced cursor lifetimes and exclusive writable builders remain open. A concrete loop can stop after a prefix today.

## Fixed capacity

**For fixed capacity,** [Page.gv](examples/collections/Page.gv) defines the storage, lookup and immutable update in ordinary Give. [FastId](examples/fastid/shared/README.md), [shipping and sensor readings](Experiments/SharedExamples/README.md) all import that file. Start with [Slots.gv](examples/generics/Slots.gv) for a single-file example.

Signed `9daa953` adds source and pinned imports to the private templates introduced in `3c17e53`. The [shared library](examples/collections/README.md#pin-a-library) uses module pin `8f4d8a32…883a`. See [the verification record](GIVE_PROGRESS.md#shared-generic-libraries) for the exact revision and checks. The clean release listed in [Give progress](GIVE_PROGRESS.md#current-preview) is tracked separately.

```sh
./give test examples/generics/Slots.gv
printf 0 | ./give run examples/generics/Slots.gv -
printf 1 | ./give run examples/generics/Slots.gv -
```

Six cases pass. The two runs return `"25"` and `"42"`. `With<int>` sets the express fare to 42 during the build. A second update offers a sale price to local passengers. The original express fare survives that update. `At<string>` reads the zone and `At<int>` reads the fare.

## What runs

| Question | Evidence | Boundary |
| --- | --- | --- |
| Does the compiler check an open declaration? | [Private generic helpers](Experiments/GenericChecks/README.md) and [data records](Experiments/GenericRecordChecks/README.md) check unused bodies and reject operations on unknown elements. | One or two explicit type variables. An unconstrained element supports only operations the open checker can verify. |
| Can I nest and validate elements? | [Postage](examples/generics/Postage.gv) closes `Schedule<Pair<Rate>>`. A bad demanded rate fails the build. | Every field of a published constant is demanded. |
| Can a lookup table be derived from an alphabet? | [FastId decoder seven](examples/fastid/shared/README.md) fills four eight-element pages using ordinary Give. The package keeps the 32 values and drops the builders. | The decoder uses a checked local copy of the alphabet. |
| Can the exact same library serve another domain? | [Shipping](Experiments/SharedExamples/Shipping.gv) pairs names with checked rates, uses the original and updated pages and separates free pickup from a missing service. [Gauges](Experiments/SharedExamples/Gauges.gv) corrects readings at runtime. | The eight-slot layout is fixed by the user. |
| Which targets execute the code? | [Target checks](Experiments/NumericWasmChecks/collections.cjs) compare ten programs on .NET and JS. Eight numeric programs also run as emitted CIL and Wasm. The concrete and generic integer versions have identical artifacts. | Text and whole-record output still receive `GV3010` from the numeric target. |
| Can I change the length? | [Growth](Experiments/ArrayExamples/Growth.gv) appends from lengths 0, 1 and 11 at build time and uses caller-supplied lengths at runtime. [Tariffs](Experiments/ArrayExamples/Tariffs.gv) uses validated records. | Immutable updates return new values. Repeated growth copies each column. Each inline column is bounded by 1 MiB including its header. |
| Can I use a multi-MiB table? | [Typed storage](Experiments/Computation/Frozen/Collections/README.md) verifies arrays, sets and maps, including 600,000 integers. | [Checked Give producers](Experiments/FrozenCollectionChecks/ProduceChecks.cs) can supply the data, but C# still owns enumeration and creation of a [closed reader](Experiments/Computation/Frozen/Collections/README.md#opt-in-closed-readers). The [byte table](examples/tables/README.md) has a separate Give authoring path. |

The array library pin is `d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335`. Reproduce it with the [decoder commands](examples/fastid/array/README.md#try-the-decoder). The [current target tests](Experiments/NumericWasmChecks/arrays.cjs) cover 14 scalar element types in the checked and guided hosts and independent JavaScript. Static numeric reads can also run in Wasm and CLR. Array formals in exported services, writable aliases and deployed numeric updates remain outside this profile.

## Reproduce the source boundary

The first program is concrete. The second changes just the declaration, use and constructor to a generic pair.

```sh
d=$(mktemp -d)
cat > "$d/Concrete.gv" <<'GV'
namespace Trial;
private record Pair { int first; int second; }
private const Pair Sample = Pair(6, 7);
public int main(int n) { return Sample.first * Sample.second + n; }
GV
cat > "$d/Generic.gv" <<'GV'
namespace Trial;
private record Pair<T> { T first; T second; }
private const Pair<int> Sample = Pair<int>(6, 7);
public int main(int n) { return Sample.first * Sample.second + n; }
GV
for name in Concrete Generic; do
    printf '{"schema":"give.project.v3","source":"%s.gv"}\n' "$name" > "$d/$name.gv.json"
    ./give check --package "$d/$name.gv"
    printf 0 | ./give run "$d/$name.gv" -
done
```

Both commands now work for both files and both runs return `"42"`. On `28852a7` the generic version failed with `MS2001`. Run `python3 -B Experiments/ExpressionChecks/generics.py` after the [architecture build](Experiments/Architecture/) to check source bundles, linked helpers and old-version refusals.

## Reproduce the shared library

~~~sh
d=$(mktemp -d)
./give package examples/collections/Page.gv Experiments/SharedExamples/Shipping.gv > "$d/shipping.json"
./give serve "$d/shipping.json" --checked <<'REQUESTS'
{"id":"free","entry":"Shipping.Quote","args":["pickup"]}
{"id":"miss","entry":"Shipping.Quote","args":["unknown"]}
REQUESTS
~~~

The answers are `"0"` and `"-1"`. [Packing and comparing the library](examples/collections/README.md#pin-a-library) checks that the approved module gives the same executable bytes. The [seventh decoder](examples/fastid/shared/README.md) also checks a changed alphabet and rejects a stale library pin.

[Variable-length sequences](Experiments/ArrayExamples/README.md) and [ordered dictionaries](#dictionary-work) now cover dynamic entry counts. The [collection design](Experiments/LanguageBreadth/GenericsAndCollections.md#proposed-first-library) describes the longer-term goals.

## What counts as complete

1. **Ordinary generics.** Compile a user-defined type and its helpers from separate Give files, reuse them with different types and reject a bad type argument at its source.
2. **Collection storage.** Build a variable number of elements, look up keys, distinguish a missing entry from zero, and define duplicate handling in the library. Validate ownership through nested elements and reject a surviving writer to frozen storage.
3. **Two users of one library.** Derive FastId's decoder table and build an unrelated lookup with a different key and value type. Run the same builder at compile time and runtime. Keep application rules out of the compiler.
4. **Deployment.** Compare both results with independent expected values. Check that the deployed constant has no runtime initializer. Record which targets pass, which refuse the program, and a command for reproducing each result.

Update the tested revision, result and next failing example when a milestone lands. Changes in a private checkout, editor demo or model experiment alone do not change the answer at the top.
