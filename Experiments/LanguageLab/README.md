# Try the proposed Give invoice

Start with [Invoice.gvx](examples/Invoice.gvx). It is the exact program in the [language design](../../LANGUAGE_DESIGN.md#the-next-experience-to-evaluate). It exercises properties, a generic helper, a constraint and a constructor check. The `.gvx` suffix and the [lab driver](lab) keep these proposals separate from the [shipped language](../DeveloperPreview/Language.md). They use the existing lexer, Give v3 checker, checked package and runners.

Run from the repository root with .NET 10.

```sh
lab=Experiments/LanguageLab/lab
src=Experiments/LanguageLab/examples
out=$(mktemp -d)
"$lab" plan Store "$src/Invoice.gvx" > "$out/invoice.json"
./give run-plan "$out/invoice.json" /dev/null
```

Expect `Invoice 375 cents`. Copy the source to a new file. Change `3` in `Line(3, 125)` to `0`, `-1` and `2147483647`. Zero prints `Invoice 0 cents`. A negative quantity fails the contract. The large product overflows. Neither failure prints a line. This example always asks for the price. The [v3 invoice](../../examples/invoice/) includes a separate greeting for a free order.

## Share the same rules

[Pricing.gvx](examples/Pricing.gvx) is a library. [Letter.gvx](examples/Letter.gvx) consumes it from a CLI and [Counter.gvx](examples/Counter.gvx) consumes it from a service. Only the service imports the optional [Offers extension](examples/Offers.gvx).

```sh
"$lab" plan Letter "$src/Letter.gvx" "$src/Pricing.gvx" > "$out/letter.json"
printf 3 | ./give run-plan "$out/letter.json" -
counter() {
    "$lab" "$1" Counter "$src/Counter.gvx" "$src/Pricing.gvx" "$src/Offers.gvx"
}
counter plan > "$out/counter.json"
counter explain > "$out/choices.json"
counter v3 > "$out/Counter.gv"
./give package "$out/Counter.gv" > "$out/rebuilt.json"
cmp "$out/rebuilt.json" "$out/counter.json"
./give model text "$out/counter.json" "$out/pricing.gasm"
./give model text "$out/pricing.gasm" "$out/pricing.gmb"
./give model text "$out/pricing.gmb" "$out/replayed.json"
cmp "$out/replayed.json" "$out/counter.json"
./give serve "$out/replayed.json" --checked <<'END'
{"id":"order","entry":"Counter.Receipt","args":["3"]}
{"id":"postage","entry":"Counter.Shipping","args":["42"]}
{"id":"quote","entry":"Counter.Tentative","args":["-9"]}
{"id":"free","entry":"Counter.Complimentary","args":["0"]}
{"id":"delta","entry":"Counter.Reprice","args":["3","125","130"]}
END
```

The `" cents"` constant in Pricing requires `give.entries.v4` and the [text model profile](../ModelLanguage/Text.md). A service that only passes string parameters through still uses `give.entries.v3` and `owned` when it contains no text constants or linked libraries.

Expect `375 cents`, `42 cents`, `"-9"`, `true` and `"15"` by request ID. Run again without `--checked` to allow verified shortcuts. The service takes and returns owned values. A pure string result grants no write permission.

| Edit a copy | Expected outcome | Why |
| --- | --- | --- |
| Replace `Describe<Fee>(Fee(amount))` with `Describe(Fee(amount))` | Same text | The argument uniquely determines `T`. |
| Change the argument alone to `Estimate(amount)` and keep `<Fee>` | `LAB221` on `Estimate` | An identical layout does not give two records the same identity. |
| Remove `<Fee>` too | `LAB210` on `Describe` | The inferred `Estimate` can satisfy structural `HasTotal`, but has no nominal `Priced` claim. |
| Read `item.Quantity` inside `Describe` | `LAB230` | The body can use only what `Priced` guarantees. A particular caller cannot grant extra members. |
| Add another visible `IsFree` extension | `LAB233` | Choose explicitly with `Offers.IsFree(Line(quantity, 125))`. A declared property wins over matching extensions. |
| Change `UnitPrice` to `Total` in the update | `LAB240` | An initialized field is replaceable. A computed result occupies no constructor slot. |

## Try a change in VS Code

Run `sh Experiments/LanguageLab/editor.sh` with desktop VS Code available. The script opens the invoice in a separate development host and disposable profile. It builds the trial driver locally. Use **Give Lab: Check Open Files**. The active file selects the application namespace. Keep all required `.gvx` tabs open, including any library files. Run Check again to change the set. Unsaved changes in those buffers trigger fresh checks.

For the service, close the invoice, open Pricing and Offers as pinned tabs and make Counter active. Run Check. Go to Definition on `IsFree` takes you to Offers. On `item.Total` inside `Describe`, it shows the requirement, the computed getter on `Line` and the stored property on `Fee`. Completion on `item.` offers only `Total`. Make and undo the two `Estimate` edits above. The lab tests use the [real development host](editor/host.cjs). The extension reads no sibling files, writes no source and has no Run command. The released extension stays separate.

## Observe validation and demand

```sh
"$lab" plan Review "$src/Receivers.gvx" > "$out/review.json"
./give inspect-route "$out/review.json" Review.Getter
./give serve "$out/review.json" <<'END'
{"id":"first","entry":"Review.Getter","args":["1"]}
{"id":"spare","entry":"Review.Fault","args":["1"]}
{"id":"prior","entry":"Review.Replace","args":["0"]}
{"id":"both","entry":"Review.Change","args":["1","8"]}
{"id":"move","entry":"Review.Move","args":["2","5","8"]}
END
```

[Receivers.gvx](examples/Receivers.gvx) yields `1`, `DivisionByZero`, `Contract`, `9` and `11`. Inspect the `Div` step in the first entry. Its `possible` flag is false. Change the invariant to `requires First > 0 && Spare > 0;`. The same first request now divides by zero. Negative or zero `First` still fails before reading `Spare`. The replacement validates the old receiver even when both properties change. The move builds one final interval [8, 11). An intermediate [8, 5) would fail. Compare the [current library version](../../examples/periods/Reschedule.md).

[Parcel.gvx](examples/Parcel.gvx) asks for a record through a generic getter. Try `"$lab" plan Mail "$src/Parcel.gvx" > "$out/mail.json"`. `Mail.Read(1, 7)` returns 7. `Mail.ReadBackup(1, 7)` divides by zero. `Mail.DefaultNumber(1, -1)` returns 42 because it needs the parcel and a new default address. `Mail.DefaultNumber(0, 7)` fails the parcel check. An operation crossing a full-value boundary would require the complete published value. See the [v3 comparison](../../examples/receivers/) and [direct model controls](../EntryChecks/ReceiverChecks.cs).

## What survives in the model

[Declarations](Declarations.cs) collect names and signatures across a namespace before [binding bodies](Body.cs). Imports are shared per namespace as in existing packages. Private top-level names stay there. A private property belongs to its declaring record. Interface claims require explicit declarations. Structural constraints use readable public members. [Resolution](Resolution.cs) checks a generic body against its constraint before any closed use. The experiment supports one invariant parameter and one constraint per function. Inference needs exact agreement. Ordinary `int` values can widen to `long` after inference. `Box<int>` cannot widen to `Box<long>`.

[Lowering](Lowering.cs) specializes selected definitions into private Give v3 records and functions. Inspect `choices.json` for original use, declaration, contract, implementation and generated target. Inspect `pricing.gasm` for the actual calls, guards, arithmetic, checks and ordered obligations. A private `live` field supplies a projection that demands the receiver's validator even for a constant getter. An ordinary `Require` gates a scalar payload. A checked pair projection gates a record result. Each update takes the original once, keeps its validation and constructs one replacement with all changes. These are ordinary, inspectable model operations. A field name grants no authority to certify another producer's data.

The readable and compact [owned formats](../ModelLanguage/Owned.md) preserve the entire closed executable package. The source names, open generic bodies, nominal evidence and extension search are available during binding. They are absent from the executable wire format. A separately compiled generic library would need an independently verified contract and implementation mapping. Existing saved models retain their meaning.

## Freeze a closed generic call

[The frozen prices example](examples/FrozenPrices.gvx) adapts [Prices](../ConstantCollections/Prices.gvx).
Run from the checkout root with the candidate compiler that supports Give v3 constants.

```sh
python3 -B Experiments/LanguageLab/constants.py
cd Experiments/LanguageLab
./lab v3 Store examples/FrozenPrices.gvx examples/Pairs.gvx examples/Pricing.gvx
```

`const` declares a typed value. Its initializer can infer a closed argument in
`Pack(Pair(...))` or supply one in `Totals<Line>(Open(Basket))`. Each open body
must type-check from its own constraint even if nobody calls it. The lab emits
ordinary private v3 constants and concrete helpers, including a helper when
a switch needs a temporary. A public constant is visible to importing source
units. Only functions become entry points.

`Projection` needs the first price, so the second division is dormant.
`Basket` publishes a whole `Box<Pair<Line>>`, including the second validated
line. Replace its `Line(1, 50)` with `Line(1, 1 / 0)` or `Line(1, -1)` and
compilation fails with `GV2015`. Even an unused private constant must succeed.
The compiler freezes all five values. The deployed example contains their
data and five accessors. No generic builder runs on a request.

[The checks](constants.py) compare all six file orders and the generated source
package, round-trip the readable and compact models, and run both request
modes. They change arguments, constraints and validators at the same paths.
A package is a snapshot. Checking changed source requires a fresh build.
The trial adds no source freshness token, generic model operation or separate
compilation of open bodies.

For an editor trial, open Pairs, Pricing and FrozenPrices and run **Give Lab: Check Open Files**
with FrozenPrices active. Hover over `Basket` at its declaration or use, follow
`Box`, `Pair` and `Line` to their source files, or request completion on
`Basket.Value.First.`. Hover on `Totals<Line>` and then remove `<Line>` to
compare explicit and inferred types. Tighten the quantity requirement in
Pricing to `Quantity > 3`. The editor should mark `Basket` with `GV2015`.
Undo the edit to recover navigation.

The editor checks the selected unsaved buffers as a unit. Constant completion
uses visible declarations in expression scope, so a local can hide an imported
constant. Completion assists with incomplete input. Hovers and definitions
use only a successfully checked snapshot. The lab reports declared types,
without expanding frozen values. To exercise the providers and the real
buffer process without a desktop, run these commands from the repository root.

```sh
dotnet build Experiments/LanguageLab/LanguageLab.csproj -c Release -m:2 -nr:false
node Experiments/LanguageLab/editor/constants.cjs
```

## Boundaries and checks

This is a closed source trial. It admits up to 32 files, 65,536 UTF-16 units per file and 256 declarations. A record has 1–31 stored properties. Type expressions nest up to 16 levels. The driver bounds dependencies, expression size and generated text. The existing verifier can impose smaller limits after expansion. A public function with owned built-in ports can be a host entry. With `import Give.Console;` only public `int main` with zero or one compatible input is selected. The console statement belongs to that entry. Other public signatures can be called inside the source set. This does not resolve [how public types cross formats](../../LANGUAGE_DESIGN.md#open-question-about-public-results).

Open questions include named construction, private factories, methods, generic defaults, multiple constraints, package identities and lifetime rules. The trial implements no general overload resolution, mutable properties or effectful getters. The editor reports the first source error. Navigation covers emitted uses, bound constant references, nominal types in constant declarations and explicit type arguments, and generic constraints. Only diagnostics inside generated constant declarations map back to the original constant name. Other generated errors and CLI diagnostics can refer to `generated.gv`. No product syntax, installation, versioned format or backend changes are implied.

```sh
python3 -B Experiments/LanguageLab/check.py
sh Experiments/LanguageLab/editor.sh --test
```

The [checks](check.py) compare the design text, file permutations, generated v3 and both model representations. They exercise checked and proof-guided hosts against independent expected observations, including all owned primitive types, overflow, dormant faults, changed validators, ordered console writes, generic ambiguity, lexical selection, privacy, missing claims and diagnostic recovery.

## Passing a constraint to a helper

[Forward.gvx](examples/Forward.gvx) uses [Pricing.gvx](examples/Pricing.gvx). A generic caller promising `Priced` may pass its argument to `Preview`, which asks for a shape with only a readable integer total. A different shape can guarantee the same getter plus additional properties. Reversing the call cannot turn an estimate into a final price. See the [generic design comparison](../LanguageBreadth/GenericsAndCollections.md#how-far-should-the-type-system-go).

```sh
python3 -B Experiments/LanguageLab/forwarding.py
```

The [exercise](forwarding.py) checks both source orders, stored and computed totals, arithmetic and contract failures, model round trips and uncalled generic bodies. The lab compares exact public getter types. It does not infer behavioral refinements.

## Discriminated unions and exhaustive switches

This is an experiment in the separate `.gvx` compiler. [Payments.gvx](examples/Payments.gvx) declares a payment result with three alternatives and a generic optional value. [Checkout.gvx](examples/Checkout.gvx) consumes both from another namespace. [OrderCases.gvx](examples/OrderCases.gvx) adds a two-field case, optional invoice lines and nested options.

From the checkout root, run the exercise and try five calls.

```sh
python3 -B Experiments/LanguageLab/unions.py
lab=Experiments/LanguageLab
out=$(mktemp -d)
"$lab/lab" plan Checkout "$lab/examples/Checkout.gvx" "$lab/examples/Payments.gvx" > "$out/cart.json"
./give serve "$out/cart.json" --checked <<'END'
{"id":"a","entry":"Checkout.Receipt","args":["0"]}
{"id":"b","entry":"Checkout.Receipt","args":["-1"]}
{"id":"c","entry":"Checkout.Receipt","args":["30"]}
{"id":"d","entry":"Checkout.Quantity","args":["0"]}
{"id":"e","entry":"Checkout.HasValue","args":["0"]}
END
```

Expect `Receipt A17`, `Declined: expired`, `Retry in 30s`, zero and true, keyed by request ID. The fourth call selects a present zero and leaves a failing fallback dormant. The fifth inspects the case of `Option.Some(1 / 0)` without reading its payload. Demanding the contained integer would still fail.

Try adding `Refunded();` after `Pending(long retryAfter);` in a copy of Payments. The unchanged consumer gets `LAB255` on its switch. Add a comma after the Pending arm and a final `Refunded() => "Refunded"` to restore exhaustiveness. In the disposable lab editor, open both trial files and run **Give Lab: Check Open Files** from Checkout. Completion after `Option<int>.` offers both cases. Definition on a pattern or constructor leads to Payments. No installed Give syntax or profile changes are needed.

### Rules under test

- A union is a closed nominal type in its declaring namespace. A case constructor takes its declared arguments, in order. Infer the type parameter when the fields determine it. Supply it explicitly for `Option<int>.None()`. A public union cannot expose a private payload type.
- A switch is an expression. Resolve each arm against the subject type. Each case occurs exactly once. Arm names are local to that arm and can be reused by a sibling. No fallthrough, default arm, guards or nested destructuring in this experiment. Ordinary nested switch expressions work. Result types must agree after the normal integer widening rule.
- Evaluate a demanded discriminator once. A case can carry several independent producers. Only demanded fields of the selected case are read. An absent value, a present zero and a fault are distinct. A single-case switch still demands the discriminator.
- The [compiler experiment](Unions.cs) specializes private records with a tag and private payload fields, then emits a balanced tree of ordinary lazy choices. No user code can read raw tags or inactive fields. Padding consumes space and can reach existing record or graph limits. This representation is private to generated helpers. It has no public input or output contract. The trial only exports existing built-in ports. A future public format would need stable case identities, validation of tags and selected payloads, and version rules for new cases.
- The current trial supports one invariant type parameter, at most 32 alternatives and 31 total direct fields across cases. Existing source and model limits still apply after lowering. Recursive layouts are rejected. See [unions.py](unions.py) for the reordered 32-way switch, malformed inputs, nested generic values, uncalled bodies, checked arithmetic and cross-format execution.

## Composing requirements and deriving values

The spelling here is a trial in the language lab. See [Billing.gvx](examples/Billing.gvx) for the full types and [Receipts.gvx](examples/Receipts.gvx) for the consumer.

```csharp
public shape Printable = Numbered & HasAmount;

public record Receipt = Pick<Invoice, Number, Total>;
public record AddressedReceipt = Pick<Receipt, Number, Total> & Pick<Customer, Name>;
```

**Use a shape to ask for information.** `Printable` requires both a readable string number and an integer total. A single `Print<T>` can accept the invoice, the receipt or the addressed receipt. The compiler checks its body against the two promises. A caller's additional properties are inaccessible through that constraint. No copy, new interface claim or physical layout is implied.

**Use a record to produce a new value.** `Receipt.From(invoice)` selects the number and computed total. The new record has two data fields. It has neither the invoice's quantity nor its staff note. `AddressedReceipt.From(receipt, customer)` takes the two sources in declaration order. Customer email does not become part of the new value. The generated model still contains any source types and calculations needed to produce it. A selection is shallow. Choosing a whole nested record retains the entire nested type.

**Use a union when there are alternatives.** In [PaymentViews.gvx](examples/PaymentViews.gvx), a payment holds a `PaymentResult` and a note. Picking just the outcome preserves both its case and its payload. `PaymentResult.Accepted("A17")` constructs a value of type `PaymentResult`. `Accepted(confirmation)` in a switch asks if it is that case, then binds the string to a local named `confirmation`. A caller can use `Accepted(id)` instead. Both bind the same component by position. The local exists only in its own arm. The arrows separate patterns from expressions and introduce no callback.

### Where the language ends and the library starts

In this trial the language provides a `projection` declaration. Its two parameters represent a concrete source record and a list of public member names. The compiler checks the names and preserves their result types. It synthesizes the selected fields and the `From` constructor on a new record. The declaration has no constructor of its own, runtime callbacks or reflection.

[Projections.gvx](examples/Projections.gvx) is an ordinary input library. These are its complete definitions.

```csharp
namespace Projections;

public projection Pick<T, Keys> = T { Keys };
public projection Omit<T, Keys> = T { * - Keys };
```

A client adds `import Projections;` and supplies the file to the lab. This replaces the previous experiment's built-in spelling of `Pick`. Remove the import and the use fails. Import two matching public definitions and the compiler asks you to resolve the ambiguity. Use Go to Definition on `Pick` to inspect the rule. You can replace this library without changing the compiler.

[PrintShop.gvx](examples/PrintShop.gvx) defines a third rule locally.

```csharp
projection PickV2<Source, Fields> = Source { Number, Fields };
record Ticket = PickV2<Invoice, Total>;
record WorkingCopy = Omit<Invoice, StaffNote>;
```

`Ticket` always starts with `Number`, followed by the supplied properties in order. Giving it a source without a public number or selecting the number twice is an error. In a complement, `*` means all public properties declared on the record in declaration order. The list after the minus sign is excluded. Every listed name must exist. In both forms the key parameter occurs exactly once. Select at least one field in the result.

**Prefer explicit selections for public data.** Add a public getter to `Invoice` and `WorkingCopy` grows when rebuilt. `Ticket` keeps its original two fields. The [checks](derived.py) inspect both generated layouts, including an extra getter that would fail if demanded. They also replace the library with differently named rules and require byte-identical executable plans.

The same example keeps structural and nominal requirements separate.

```csharp
shape Printable = Numbered & HasAmount;
interface Approved : Printable {}

record SignedInvoice : Approved {
    public string Number { get; init; }
    public int Total { get; init; }
}
```

`Print<T>` accepts any record satisfying `Printable`. `Release<T>` requires an explicit `Approved` claim. It can pass its argument to `Print` because its interface inherits both getters. A `Ticket` cannot go the other way. An interface may inherit one shape, including a composed one, and add getter requirements. The shape and interface both describe requirements. Only the record supplies a concrete value. The claim records developer intent and does not authorize an action or enforce a business invariant by itself.


### Try the examples

From the repository root run the [test and model checks](derived.py), then try the three applications.

```sh
python3 -B Experiments/LanguageLab/derived.py
lab=Experiments/LanguageLab
out=$(mktemp -d)
"$lab/lab" plan Receipts "$lab/examples/Receipts.gvx" "$lab/examples/Billing.gvx" "$lab/examples/Projections.gvx" > "$out/orders.json"
./give serve "$out/orders.json" --checked <<'END'
{"id":"a","entry":"Receipts.Original","args":["3"]}
{"id":"b","entry":"Receipts.Summary","args":["3"]}
{"id":"c","entry":"Receipts.Addressed","args":["3"]}
{"id":"d","entry":"Receipts.NumberOnly","args":["2147483647"]}
{"id":"e","entry":"Receipts.NumberOnly","args":["-1"]}
END
"$lab/lab" plan PaymentViews "$lab/examples/PaymentViews.gvx" "$lab/examples/Payments.gvx" "$lab/examples/Projections.gvx" > "$out/cases.json"
./give serve "$out/cases.json" --checked <<'END'
{"id":"f","entry":"PaymentViews.Message","args":[true]}
{"id":"g","entry":"PaymentViews.Message","args":[false]}
END
"$lab/lab" plan PrintShop "$lab/examples/PrintShop.gvx" "$lab/examples/Billing.gvx" "$lab/examples/Projections.gvx" > "$out/shop.json"
./give serve "$out/shop.json" --checked <<'END'
{"id":"h","entry":"PrintShop.Preview","args":["3"]}
{"id":"i","entry":"PrintShop.Copies","args":["2147483647"]}
{"id":"j","entry":"PrintShop.Final","args":["375"]}
END
```

Calls a and b both print `A17 / 375 cents`. Call c adds `Ada: `. Call d returns `A17` because the overflowing multiplication stays dormant. Call e fails the source invoice's nonnegative quantity check. Calls f and g return `Receipt A17` and `Declined: A17`. Both carried exactly the same string.

Calls h and j produce `A17 / 375` through different constraints. Call i returns `2147483647` without demanding the overflowing total.

### Design choices and boundaries

- The [resolution pass](DerivedTypes.cs) runs after collecting declarations across namespaces. It checks private and uncalled derivations too. A composed shape can combine structural shapes. If several specify the same member its result type must agree exactly. Nominal interfaces keep their explicit conformance rule.
- A pick lists public declared properties of a concrete record, including closed generic records and earlier projections. No extensions or private storage participate. Repeated field names fail even for the same type because two different values could supply them. Use an ordinary record and explicit mapping to resolve this. No runtime lookup by string is involved.
- Each source expression has one lazy binding. A selected computed property becomes a stored value of its original result type. The original getter and any source validators still govern that read. Unused fields remain dormant. A derived record also has its own ordinary positional constructor. It carries no automatic proof of source origin, validators or interface conformance.
- The lab bounds derivation depth at 32, combined shapes at 64 properties and projected records at 31 data fields. These are experimental limits. The experiment checks the actual private record descriptors in a verified package. Public entry signatures still use the existing built-in types. The syntax has no effect on ordinary `.gv` programs.
- In the disposable trial editor open Projections, Billing and Receipts, select Receipts and run **Give Lab: Check Open Files**. Try completion after `item.` in Print. Navigate from the first picked Total to its computed getter. Change that selector to `Typo`, expect LAB264 on it and repair it.

## Select by shape

[FrameFacts.gvx](examples/FrameFacts.gvx) defines the metadata a consumer needs, independently of any source layout. [Delivery.gvx](examples/Delivery.gvx) supplies a record of already decoded facts. This experiment tests the language boundary only. Its owned byte argument stands in for a payload and the size is a separate synthetic input. It neither parses a packet nor proves a zero-copy transfer.

```csharp
public shape Summary = Identified & Progress;
public projection Snapshot<T> = T.Select<Summary>();
```

The consuming namespace only needs `record Notice = Snapshot<Frame>;`. There is no list of keys to supply. The library resolves the shape. The source supplies matching public properties, including computed getters. The output follows the shape's order, independent of source order. Here the resulting data is `StreamId`, `IsFin`, `StreamDataLength` and `ConsumedLength`. Neither `Data` nor `PrefixLength` is a field of the notice. The calculation still uses the prefix length.

```sh
lab=Experiments/LanguageLab
out=$(mktemp -d)
"$lab/lab" plan Delivery "$lab/examples/FrameFacts.gvx" "$lab/examples/Delivery.gvx" > "$out/frame.json"
./give serve "$out/frame.json" --checked <<'END'
{"id":"1","entry":"Delivery.Advance","args":["2","AAE="]}
{"id":"2","entry":"Delivery.FinishedStream","args":["2147483647",""]}
{"id":"3","entry":"Delivery.Advance","args":["2147483647",""]}
{"id":"4","entry":"Delivery.FinishedStream","args":["-1",""]}
END
```

Expect 5, 9, Overflow and Contract. Request 2 skips the overflowing getter. Request 4 still checks the input invariant. In [derived.py](derived.py) a stronger source invariant requires the addition to fit before any metadata is accepted. The same request 2 then fails with Contract. Put an unconditional validity rule on the source when acceptance depends on it. Leaving the rule in an unused getter makes it conditional on demand.

Run `python3 -B Experiments/LanguageLab/derived.py` for both modes, the readable and compact model round trip, and a byte comparison against an explicit list using `Pick`. In the disposable editor, open both files, check Delivery, and navigate from Snapshot to the library or from the shape's ConsumedLength to the getter. Changing StreamId from long to int fails at the use of Frame with LAB211.

This is a second experimental selection form. The compiler owns selection by a structural constraint. The library chooses the constraint and the public rule name. Selecting an interface would suggest transferring an explicit commitment, so the trial rejects it. The word Snapshot is library code and confers no lifetime or eager evaluation guarantees. See the [language design case study](../LanguageBreadth/GenericsAndCollections.md#packet-metadata-and-borrowed-storage).
