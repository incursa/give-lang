# Author and run a checked model

A Python producer, a Give source unit and an editable listing can all produce a checked entry package. [Read the listing](examples/Quote.gasm) or try its [296-byte compact form](examples/Quote.gmb). The [profile](Profile.md), [encoding notes](Format.md) and [measurements](Results.md) describe one bounded answer to the [model brief](../Computation/ModelBrief.md). This experiment leaves existing readers and pins intact. Neither experimental representation is a release format.

[Four real collection packages](Checks/RealPackages.md) illustrate how to check an editable listing against a retained package, including its profile and its canonical bytes.

Start with [one greeting](Text.md) to compare the source, readable model and binary with `./give model text`. This profile handles v4 entries, including embedded libraries with string constants. For the [signed 64-bit formatter](Format.md#formatting-signed-64-bit-integers) use `./give model format` with v5 entries. For [local byte views](Format.md#local-byte-views) use `./give model views` with v6 entries. For earlier programs, use [owned](Owned.md) for text values, lines, local records and ordered output, or [linked](Linked.md) for a scalar library. Use `./give model numeric` for the original checked subset below. Each command requires a fresh output path.

[Resume a signed range](Loops.md#start-at-a-signed-index) with `./give model starts`. An explicit start and exclusive end can be farther apart than a signed integer can represent.

[Write and run a finite loop](Loops.md) with `./give model loops`. The ordered tally stops at a marker and logs the exact prefix in both schedulers. For [nested steps or multiple carried values](Blocks.md), convert the two-number recurrence with `./give model blocks` and compare both representations with ordinary source.

The experimental [private storage package](../Computation/ApplicationBoundaries.md#private-fields-in-giveentriesv19) uses `give.entries.v19`. No model profile can express its nested change of unit. The converter rejects it before writing output. Use the [source and pinned package commands](../../examples/collections/inventory/README.md) to run that example.

Use `./give model records` to convert an [entry returning a complete record](examples/Result.gasm). The [published signature](Format.md#owned-record-results) survives independent binary and text authoring.

Use `./give model primitives` for [typed widths, Unicode scalars and bits](Format.md#primitive-values). [HighBit.gasm](examples/HighBit.gasm) exposes a 64-bit update and an independent Unicode conversion through the same two representations.

[Letters](examples/Letters.gasm) reads a string as Unicode scalars and stops at the first exclamation mark. The [characters profile](Format.md#character-iteration-and-text-equality) includes the commands to run it independently.

[Folds](examples/Folds.gasm) carries a strict pair through count and byte folds. Use `./give model folds` for [retained entry folds](Format.md#retained-entry-folds). A fold confined to a scalar library keeps its existing profile.

[Lengths](examples/Lengths.gasm) checks an array edit while leaving an unused record field unevaluated. Use `./give model lengths` for [independent array lengths](Format.md#independent-array-lengths), including packages that also contain text ranges or columns.

[Ranges](examples/Ranges.gasm) slices text between two Unicode scalar positions. Use `./give model ranges` for [text ranges](Format.md#text-ranges), including packages that also contain [inline columns](Format.md#inline-columns).

[Lines](examples/Lines.gasm) distinguishes an empty list from a single empty item and retains embedded line breaks. Run `./give model lines` with that source and a new destination. See the [framing and examples](Format.md#frozen-lines).

[Binary](examples/Binary.gasm) returns three immutable bytes. Use `./give model bytes` for [byte constants](Format.md#immutable-byte-constants). The example begins with zero, includes 255, and spells the same value as `00ff41` in model text and `AP9B` in JSON.

[Reading](examples/Reading.gasm) observes the result of decoding hex from two independent entries. Use `./give model recovery` for [retained value recovery](Format.md#retained-value-recovery). An empty byte array can accompany either success or invalid data. The error code distinguishes the two.

## Start without the Give compiler

With Python 3.10+ and .NET 10, run the following from the repository root. Choose a fresh output directory. The [standalone check](standalone.py) copies the computation, runtime, execution, codec, converter and test projects, the Python producer, and the Unicode table and notice used by the [console host](../ConsolePortable/README.md). It also verifies that the converter references only the codec and model. It builds with an empty package feed. No Give source, compiler assembly or prebuilt tool goes into that directory.

```sh
only=tmp/model-only
python3 -B Experiments/ModelLanguage/standalone.py --keep "$only"
reader="$only/ModelLanguage/Checks/bin/Release/net10.0/ModelLanguageChecks.dll"
python3 -B "$only/author.py" --quote constant >"$only/first.json"
dotnet "$reader" roundtrip "$only/encoded" "$only/first.json"
cmp "$only/encoded/first.gmb" "$only/models/constant.gmb"
dotnet "$reader" replay "$only/encoded/first.gmb" Api.Fixed 1 - fail
dotnet "$reader" replay "$only/models/edited.gasm" Api.Live 1 100 9
```

The first run publishes 105 without reading the failing header. The second publishes 109 after reading 9. Inspect `models/constant.gasm` and `models/edited.gasm` in the output directory to see the single operand change. The standalone check compares that edit with a second Python model produced by `author.py --quote header`. All three representations must give identical demand, proofs, results, failures and calls on five scenarios in both execution modes.

## Compare with Give

Try the [invoice exercise](../../examples/invoice/#check-the-rules-without-give-source) for a short hand-written example. Its pricing rules fit this profile. The checked console project also needs a nominal record, Unicode strings and permission to write. It runs through the full entry package. The [invoice checks](Checks/InvoiceChecks.cs) require explicit rejection if a caller selects the original numeric profile for that larger package. The [owned profile](Owned.md#keep-a-console-obligation) preserves the full checked application.

From the checkout root with .NET 10, Python 3 and Node, run

```sh
sh Experiments/ModelLanguage/check.sh
lab=Experiments/ModelLanguage
work=tmp/give-preview/model-language/work
tool="$work/build/bin/ModelLanguageChecks/release/ModelLanguageChecks.dll"

dotnet "$tool" replay "$lab/examples/Quote.gmb" Api.Fixed 1 - fail
dotnet "$tool" replay "$work/models/header.gasm" Api.Live 1 100 fail
dotnet "$tool" replay "$work/models/header.gasm" Api.Live 0 100 fail
dotnet "$tool" replay "$work/models/constant.json" Api.Live 1 2147483647 9
```

The last three arguments are approval (nonzero means yes), amount (`-` for Fixed) and the simulated header value (`fail` for an unavailable provider). The host never contacts a service. Replay reports verified entry slots, root obligations and direct call proofs separately from the two observed execution traces. Slot numbers start at one. Required argument indexes start at zero.

| Case | Result | Why |
| --- | --- | --- |
| Fixed, header unavailable | 105, published | The helper uses amount + 5 and needs only argument 0. Slot %3 is linked but unreachable. The addition at call %4 is proven safe for 100. |
| Live with the edited helper, header unavailable | Header failure, no publication | The helper now needs argument 1 too. Approval enables the call. Reading the header fails before a price exists. |
| Same model, denied | −1, no read or publication | Approval %2 is zero. Both guards fail. The selected negative branch supplies the demonstration fallback. |
| Live, constant fee and maximum amount | Overflow, no publication | The input is an arbitrary i32. No proof permits omitting the check. |

In both routes %7 is the result. Returning also requires %5 to settle or skip. Approval and publication use the same ledger, with %2 preceding %5. The publication acknowledgement is deliberately different from the returned price.

The original seed names the helper `Pricing.Quote` and the approval provider `host.Authorize`. The Give source names them `Api.Quote` and `host.Api.Authorize` and explicitly guards the denied constant. These are distinct documents. For byte comparisons use the independently generated variants that retain those exact names and guards. After changing the price to use the header, the Give compiler and the matching Python variant both remove the unused constant fee. The independent seed still contains it. Both forms must execute the same requests and host operations.

```sh
cmp "$work/models/give.gmb" "$work/models/matching-constant.gmb"
cmp "$work/models/give-edit.gmb" "$work/models/matching-header.gmb"
```

## Edit the computation

Change `add.checked(%1, %3)` to `add.checked(%1, %2)` in a copy of [Quote.gasm](examples/Quote.gasm). The script already produces this variant as `header.gasm`. Assemble it, read the compact bytes back, or start with a checked JSON package.

```sh
dotnet "$tool" roundtrip "$work/edited" "$work/models/header.gasm"
dotnet "$tool" replay "$work/edited/header.gmb" Api.Live 1 100 9
```

The approved quote is 109. A header of 9 also works for Fixed. Its check stays dynamic because a different invocation can supply any i32. The tool writes canonical `.json`, `.gasm` and `.gmb` files under a separate output directory. Use one distinct base name per input. Keep original bytes when a pin identifies them.

## Embed it

The [codec library](Codec/) depends only on [Monad.Computation](../Computation/). Its public API admits a verified entry package, or parses a document directly. The example below needs no frontend or executor.

```csharp
using Monad.Computation;
using Monad.ModelLanguage;

CheckedModel authored = ModelText.Read(File.ReadAllBytes("Quote.gasm"));
byte[] compact = CompactModel.Write(authored);
CheckedModel received = CompactModel.Read(compact);
EntryPackage package = received.Package;
EntrySummary summary = package.Analyze("Api.Live");
EntryProof proof = package.Prove("Api.Live");
byte[] checkedJson = package.Write();
CheckedModel reloaded = new(EntryPackage.Read(checkedJson));
byte[] listing = ModelText.Write(reloaded);
```

[AssemblyBuilder](Codec/AssemblyBuilder.cs) reuses Plan.Create and EntryPackage validation. [The checks](Checks/) add MapExecution for a simulated host and two execution modes. [author.py](author.py) uses only the Python standard library and constructs both entry JSON and a compact helper. The [Give producer](examples/Quote.gv) runs in a separate process. The checked-in binary and listing are golden fixtures. All generated files stay under the work directory.

[Direct.gasm](examples/Direct.gasm) exercises pure imports inside a reusable helper, grouped joins, skipped prerequisites, cancellation, checked narrowing and independent completion. At the measured revision the Give package grammar accepts read and ordered hooks. A direct model can additionally declare a pure hook. Its purity is a host obligation. The script records the corresponding source probe and checks its diagnostic if rejected.

For timings run `sh Experiments/ModelLanguage/check.sh --measure`. This produces three files named `measure1.json` through `measure3.json` in the work directory. See the [results and limits](Results.md) before comparing them.
