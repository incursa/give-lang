# Give Developer Preview

On an Apple silicon Mac, the [offline kit](../OfflineKit/README.md) includes the compiler and runtime. Its [first program guide](../OfflineKit/Start.md) starts in an empty folder. The following instructions cover the full checkout.

Use a clean checkout with the .NET 10 SDK, Python 3.10+, Node.js with BigInt and WebAssembly, and a POSIX shell. Run commands from the checkout root. The launcher builds the local Release tools as needed. Standard output holds each result. Build logs and errors go to standard error. See the [Give source reference](Language.md), [deployment matrix](Matrix.md) and [clean-copy checks](Release.md).

For a first program, start with [Language 101](../../examples/learn/Language%20101.md). It covers the editor, text, a static helper, records and testing a greeting. Run `./give --help` for a print quote example and the full command list. The CLI below uses the same compiler.

[Choose a library](Libraries.md) for ordered data, typed keys, conversions, text, bytes or HTTP. Test a five-file inventory with one command, then compare a lookup that finds zero with a miss that calls a supplier.

[Build a meter display and a service](../../examples/collections/readings/README.md) to use two files in one namespace, import an immutable collection and keep the generic traversal behind a small public interface. The commands show which module pins belong to the client.

Try [Cards](../../examples/learn/Cards.gv) to see how [local JSON checks](../EmbeddedLanguages/) work on interpolated strings. An editor warning leaves the program runnable.

For a larger build, [generate a 4 MiB lookup table](../../examples/tables/README.md) with a checked Give function, then read it from the CLI or JavaScript. `give freeze` publishes the table and reader together. The build prints the approval pin separately.

[Explain which calculations a trip can skip or reuse](../../examples/fares/README.md). `./give explain-binding` predicts work on a saved program. Add `--run` to observe a sequence of checked calls against one fixed tariff.

[Build and intersect two ten-million-bit sets](../../examples/bitset/README.md) from a zero-input Give entry. The experimental `./give run-columns` command runs the retained loops and private arrays as checked CIL.

[Keep a parcel slip while revising a batch](../../examples/collections/growth/README.md#run-the-compiled-version). In a development checkout, `./give run-columns --immutable` compiles the pure integer program in memory with its private stack, list and buffer.

Try [explaining a checked division](../SafetyChecks/README.md#try-both-queries) to see why excluding zero still leaves one integer overflow. The optional editor command shows the expression and checked examples without changing the source.

[Use a library theorem](../LibraryProofChecks/README.md) to remove a redundant lookup from a decoder. Compare a proof written in Give with one built by JavaScript and check both executable packages independently.

[Adjust a receipt](../UpdateChecks/README.md) with a writable receiver and a writable argument. Run `./give test examples/learn/Adjustments.gv` for five cases including validation and overflow.

## Inspect ordered output

[Receipt.gv](../../examples/learn/Receipt.gv) prints a heading and then one of two messages. Inspect it before trying an order.

```sh
order=examples/learn/Receipt.gv
./give inspect "$order"
./give analyze "$order"
./give test "$order"
printf 7 | ./give run "$order" -
```

Look for the return value and the three ordered writes in the listing. Here are those four lines with the intermediate calculations omitted.

```text
Learn.main returns %17 and settles %17, %15
  %3 host.Learn.Console.WriteLine(%2) · Ordered on stdout
  %12 host.Learn.Console.WriteLine(%11) · Ordered on stdout · when %6 · wait for %3 to settle
  %15 host.Learn.Console.WriteLine(%14) · Ordered on stdout · when !%6 · wait for %12 to settle
```

The first write prints the heading. The other two have opposite guards. Each write waits for its predecessor to settle, and a skipped write settles without printing. The entry must settle the last write even when its integer result is ready. `analyze` shows the same identities in JSON. Both commands inspect the model without running the application. For the difference between a callback, a successful statement and a durable change, see [when a local introduces a wait](../LanguageBreadth/CompilerOrder.md#when-a-local-introduces-a-wait).

For seven boxes the program prints `Pencil order` followed by `Pencils: 42` and exits with status 0. With zero or a negative count it requests a positive count and exits with status 3. With `2147483647` the multiplication overflows. The heading has already been written and remains visible. Use `run`, `test` or `bundle` for console entries. Replay, CIL and Wasm deployment of these host calls are outside this profile.

To move the calculation into another file, [use a library from a Console program](../../examples/learn/ConsoleLibrary/README.md). Run with `--source`, pin a copy with `--module` and check prompts, exit status and output before an overflow.

Use [Numbers.gv](../Editor/examples/Numbers.gv) to practice a typed local and two printed values. For [interactive input](../ConsoleChecks/README.md), run `./give run Experiments/ConsoleChecks/Prompt.gv -` and answer each prompt. The [portable example](../ConsolePortable/README.md) also runs as an offline browser page. For a pure program, [watch one multiplication](../Editor/DEBUGGING.md#follow-a-constant-into-the-running-program) at build time and another with a runtime input.

## Quote a print job

A dozen copies of a 14-page booklet use 48 folded sheets. A partial sheet counts in full. Try a page count of 16, then 17. The second order needs another 12 sheets.

The checkout launcher creates a **new directory** for the booklet. The parent can be empty and can live outside the checkout. Use the path to the checkout's `give` script if you're working from another directory. In the [offline kit](../OfflineKit/Start.md), `give new .` starts a different lesson in an existing empty folder with `Hello.gv` and `Price.gv`.

```sh
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/my-print-shop.XXXXXX")
./give new "$work/shop"
app="$work/shop/Booklet.gv"
./give check "$app"
./give compile --target cil,wasm "$app" "$work/kernels"
./give test "$app"
printf 14 | ./give run "$app" -
printf 14 | ./give inspect "$app" -
printf 0 | ./give inspect "$app" -
./give analyze "$app"
./give bundle "$app" "$work/booklet.zip"
./give verify "$work/booklet.zip"
```

[The template](../../examples/print/Booklet.gv) has a record invariant, a helper and checked multiplication. `check` binds the source. `compile --target cil,wasm` emits a CIL assembly, standalone Wasm and their calling convention in `api.json`. `run` evaluates the checked scalar model. It prints `"48"` with quotes to preserve exact integers. `test` checks nine [orders and failures](../../examples/print/Booklet.gv.tests.json), including the last representable quantity. Run `./give plan "$app" > "$work/booklet.json"` and use [publish](../NumericHost/) to turn the same plan into an executable.

In your new `Booklet.gv`, change `Job(pages, 12)` to `Job(pages, 10)` and save. Repeat the run with 14 pages. You should see `"40"`. Run `./give test "$app"` again. The first order still expects 12 sheets and now gets 10. Restore 12 and rerun the tests. The original zip still verifies against the source and cases it contains. For an application that reads a prompt and runs independently, [compile the two-file print shop](../OfflineKit/README.md#build-the-shop-from-a-checkout).

`inspect` without input shows possible dependencies. Supply a filename or `-` to annotate each slot with observed work. In this source revision, the guard at `%17` is zero for 14 pages. The zero-padding arm `%18` is unused and `%19` supplies one. Both field reads at `%11` and `%12` wait for successful construction at `%10` even though their data is available earlier. With zero pages `%10 Require` fails the `Printable` contract at the constructor on line 18. No result is published. Use `printf 0 | ./give trace "$app" -` to see the exact event sequence. A truncated trace can only describe its prefix. For a loop the annotated listing gives the visit count and final observed event. The analysis command separates static ranges from actual execution.

## Try a collection at build time and runtime

Run `./give test examples/generics/Slots.gv`. The [ticket example](../../examples/generics/Slots.gv) uses the same two functions with integer and string elements. Its [private generic collection](Language.md#private-generic-collections) applies the express fare at build time and a local discount at runtime.

```sh
printf 0 | ./give run examples/generics/Slots.gv -
printf 1 | ./give run examples/generics/Slots.gv -
```

The two results are `"25"` and `"42"`. Try [Postage](../../examples/generics/Postage.gv) for a validated element and [FastId](../../examples/fastid/seventh/README.md) for a decoder built from an alphabet.

[Readings](../../examples/learn/Readings.gv) stores a batch in an array. Try `printf 0 | ./give run examples/learn/Readings.gv -`. A valid batch with no samples returns `"-1"` without computing the average. Use `./give test examples/learn/Readings.gv` to try the validity check and the integer division separately.

## Share a library and run a service

Follow the [pinned text example](../TypesBcl/ScalarText/README.md#build-with-independent-pins) to package two Give libraries and an application. Each library names its own direct imports. The same example runs with source files or explicitly supplied module bytes and hashes.

[Build Incursa.Time](../../examples/periods/) from two files, pin its bytes and use its record types in both a batch CLI and a four-entry service. Try a denied booking and see its guarded write disappear. The [service host](../RequestHost/) explains the capability and concurrency settings. Extend the service with [duration parsing, typed failures and month formatting](../../examples/periods/#book-by-duration). The [print-shop queue](../../examples/print/) imports a different library into a prefix-limited collection. For retry across processes, the [Platform example](../PlatformStudy/) exercises an independent Give transition with explicit publication and stale-write rejection.

Use [the reminder service](../../examples/reminders/README.md#check-a-rebuilt-service) to inspect public host requirements and enforce previously reviewed contracts at startup. The checks run before the first request.

## Follow an order while it waits

[Try Fulfillment](../Fulfillment/README.md) to submit a binary order through a pinned library. Inspect two genuinely pending lookups in desktop VS Code, cancel an order, and check a separately authorized local receipt. The CLI also lets you compare a lost reply with a dropped write. The supplier and journal run in memory. See [when a Give program waits](Async.md) for the contract.

## Inspect the deployment

```sh
./give explain-build examples/print/Booklet.gv
mkdir -p tmp
./give plan examples/print/Booklet.gv >tmp/booklet.plan.json
./give explain-plan tmp/booklet.plan.json
```

The [build explanation](../NumericHost/README.md#explain-the-generated-code)
shows the target, the generated image sizes and hashes, and the checks and
local storage that remain after lowering. It uses the same compiler as
`build`. No application code runs and no deployment directory is created.
Ordered entry packages still require their host.

## Author and inspect a model

[Write a checked quote in Python or as a textual assembly listing](../ModelLanguage/), verify it against Give, encode it into compact bytes and replay it without loading the source compiler. The listing makes the read, approval predecessor, guarded publication and completion root explicit. A one-operand edit changes which provider is needed and which overflow checks remain. These two representations are experiments over a [bounded profile](../ModelLanguage/Profile.md). Existing project and entry package readers keep their original pins.

Use `./give model numeric|owned|linked|text|format|views|loops|blocks INPUT NEW_OUTPUT` to convert a checked entry package between `.json`, `.gasm` and `.gmb`. The [owned profile walkthrough](../ModelLanguage/Owned.md) assembles the guest list without Give source and round-trips the complete invoice with its validation, local records and console write. Conversions require a fresh file. The converter accepts a checked entry package. For [multiple carried values or nested steps](../ModelLanguage/Blocks.md) in v8, select `blocks`. For [counted or byte loops](../ModelLanguage/Loops.md) in v7, select `loops`. For [local byte views](../ModelLanguage/Format.md#local-byte-views) in v6, select `views`. A linked library can contain private scalar views on earlier profiles too.

## Debug this project in VS Code

Use a trusted checkout with desktop VS Code and npm. For a service with several sources, see [Bind Open Package](../Editor/README.md#bind-several-open-give-files). `CODE` can point to the VS Code launcher. On macOS the test script also detects the installed application. Build the extension, then open your saved source and its sibling manifest.

```sh
sh Experiments/Editor/build.sh
code --extensionDevelopmentPath="$PWD/Experiments/Editor/client" "$app"
```

1. Select the Give language mode if needed and keep the profile on Auto. Hover over `SheetsPerCopy` at its call, request completions, then Go to Definition. Replace `job.pages` with `true`. The editor reports `MS5108`. Undo and save.
2. Choose **Give: Run Give** with input `14`. Expect `"48"`. Select the source again and set a breakpoint at the final return on line 19.
3. Choose **Give: Replay Scalar Trace** with input `14`. Continue to the breakpoint. Inspect Value and step backward to the read on line 18. Try `0` to see the contract failure. Source replay inspects a recording. Stepping backward never repeats a host action.

`sh Experiments/Editor/tests/preview.sh` repeats this workflow with a new project and disposable VS Code profile. It checks editor requests, diagnostics, recovery, Run, breakpoint location, result and reverse execution in a real Extension Development Host. [Extension setup and limitations](../Editor/).

## Test and share a standalone project

Use a `give.project.v3` sibling named `SOURCE.gv.json` with `source` equal to the filename. Put 1–256 cases in `SOURCE.gv.tests.json` as `{"schema":"give.tests.v1","cases":[{"input":"14","value":"48"},{"input":"0","failure":"Contract"}]}`. Each input is the exact UTF-8 input string. Expected values use the runner's JSON representation. Expected failures are `Overflow`, `DivisionByZero`, `Bounds`, `Contract` or `InvalidValue`. A malformed input or a compiler error cannot satisfy a failure case.

Console tests use `give.tests.v1`. Provide the exact `stdout` including newlines and one outcome. An `exit` from 0 to 125 means the application completed normally. Use `failure` to assert a typed execution error. An earlier write is still visible after a fault. [These receipt cases](../../examples/learn/Receipt.gv.tests.json) exercise a deliberate refusal and a failing multiplication.

```json
{
  "schema": "give.tests.v1",
  "cases": [
    {"input":"0","stdout":"Pencil order\nEnter a positive box count.\n","exit":3},
    {"input":"2147483647","stdout":"Pencil order\n","failure":"Overflow"}
  ]
}
```

Only execution faults qualify. A malformed integer at the CLI boundary, invalid exit code, missing binding or compiler diagnostic cannot satisfy an expected failure. Text passed to a program that calls `Unhex` can legitimately trigger `InvalidValue` in its body. Earlier preview tools accept only the `exit` form for console cases and reject the new cases. A runtime diagnostic cannot satisfy an expected exit. [Invoice](../../examples/invoice/Invoice.gv.tests.json) checks two ways to fail before any output. Use the [service tools](../RequestHost/) for multi-entry packages.

`bundle` builds and tests a snapshot, then publishes a deterministic, uncompressed ZIP under a new name. It contains the source, manifest, tests, portable `plan.json` and a `bundle.json` index with SHA-256 digests. Use short ASCII source names containing letters, digits, underscores, dots or hyphens and starting with a letter, digit or underscore. `verify` checks the contents, rebuilds from the source using this checkout, reruns the cases and compares all bytes. A different compiler may produce different bytes. Pin the ZIP digest independently for provenance. The embedded hashes only check consistency. After verification, a recipient can run the enclosed `plan.json` directly using `./give run-plan plan.json -`.

[Parsing](../TypesBcl/Parsing/README.md), [characters](../TypesBcl/Characters/README.md) and [binary reads](../TypesBcl/Binary/README.md) are ordinary Give libraries. [The FastId client](../../examples/fastid/library/README.md) shows how to keep the returned record typed. To compare the three ports against the original C# implementation during a release, set `GIVE_TYPES_REFERENCE` to the absolute path of the checkout containing the pinned revision. The normal checks need no sibling repository.

The ZIP records which source rules are needed for a reproducible rebuild. A `give.bundle.v1` ZIP permits a 3 MiB plan and 6 MiB overall. It verifies with the original expansion. A `give.bundle.v2` ZIP permits a 16 MiB plan and 19 MiB overall. It uses the [typed string rules](../ModelLanguage/Text.md), even if only an unused helper needs them. A `give.bundle.v3` ZIP uses the same size limits and recognizes [raw and interpolated source](Language.md#raw-strings-and-interpolation), including unused definitions. A `give.bundle.v4` ZIP keeps these limits for [bracket syntax](Language.md#byte-indexing-and-ranges) or a local view inside a console entry. A `give.bundle.v5` ZIP adds [finite loops](Language.md#finite-loops) with the same size limits. Even a helper that the entry never calls must be understood by the reader. The writer rejects an oversized artifact before publishing it. The compiler keeps an earlier bundle version when an original rebuild produces the same plan. A changed slot layout or a new retained transform uses `give.bundle.v6`, with the v5 size limits. `give.bundle.v7` checks [block scope and control](Language.md#blocks-and-assignment) with those same limits. It also covers uncalled blocks and separate declarations using the same name in sibling branches. `give.bundle.v8` recognizes [local functions](Language.md#local-functions), including uncalled bodies, at the same limits. A local function uses the existing executable schemas. `give.bundle.v9` adds [explicit arithmetic declarations](../ExpressionChecks/Arithmetic.md) with the same limits. `give.bundle.v10` accepts [record fields captured by loops](Language.md#finite-loops), including inside an unused helper. The same size limits apply. The executable still uses ordinary scalar parameters, record fields and private steps. `GV2054` reports an incompatible layout request for these captures. `give.bundle.v11` covers [type tests in expressions](../LanguageBreadth/CompilerOrder.md), including a test inside a loop with record captures. It has the same limits. A bare test in a previously supported condition keeps its original marker. `give.bundle.v12` covers contextual variable names such as `string text`, including in unused helpers. Earlier readers retain their spelling rules. The plan format and size limits are unchanged. `give.bundle.v13` and `give.module.v5` record [integer, bit and character syntax](Language.md#integers-bits-and-characters), including [string indexing](Language.md#read-one-character), even if pruning removes the only use. `give.bundle.v14` and `give.module.v6` add concrete record returns from loops, with the same size limits. The compiler uses existing state and field operations for these returns. `GV2076` identifies an incompatible original-layout request for primitive syntax. `give.bundle.v15` and `give.module.v7` cover [text equality and character iteration](Language.md#compare-and-scan-strings), even in an unused declaration. A source bundle with [retained error handling](Language.md#recover-an-owned-value) in its executable uses `give.bundle.v16`. A [byte initializer or character concatenation](Language.md#immutable-byte-tables) requires `give.bundle.v17` or `give.module.v8` even in a helper removed before emission. `GV2079` marks incompatible original-layout requests. Existing scalar plans and old bundles keep their versions. The size limits are unchanged. `GV2077` identifies an incompatible original-layout request for those forms. The plan keeps an older schema whenever its operations and ports permit. `GV2060` flags a value-position test under the old layout. `GV2053` diagnoses an incompatible old layout request for operators. `GV2046` marks a request for an old layout that cannot represent this source. `GV2045` reports an attempt to replay new block source using the old layout. `./give plan --rebuild-original SOURCE.gv`, `./give test --rebuild-original SOURCE.gv` and `./give bundle --rebuild-original SOURCE.gv NEW.zip` reproduce the former layout for typed literals and versions through v5. To reproduce a published v1 build with strings use `./give bundle --legacy-text SOURCE.gv NEW.zip`. [Checked build functions](Language.md#required-constants) require `give.bundle.v18` or later. [Frozen line lists](Language.md#frozen-lines) require `give.bundle.v19`. [Typed arrays](Language.md#grow-an-immutable-collection) require v21, two-parameter templates v22 and [ordinary record loop state](../ArrayLoopChecks/README.md) v23. Writable arguments require v24 and theorem and predicate source requires v25. [Explicit initialized locals](Language.md#names-types-and-expressions) require v26. The newer expression and array-demand rules require v27. [Multiline lists](Language.md#multiline-lists) and [generic iteration over a parameter](Language.md#traverse-a-generic-array) require at least v28. A [retained record boundary](../ScaleChecks/README.md#record-inputs-and-results) uses v29 even if the source also contains a trailing comma. A record that still fits the scalar plan does not by itself select v29. A loop in a generic helper over a stored array field or helper result, or a computed return after an accumulator loop, selects [v30](../ExpressionChecks/projected_foreach.py) even with a retained record boundary. A guarded update in a generic loop, fixed storage or private fields on a unary template, or an integer array in a unary helper signature selects [v31](../ExpressionChecks/collection_sources.py). The v2 size limits still apply. **Rebuilding from the same source under the new default may require new downstream plan pins.** Compare behavior first and preserve the old files.

Run `python3 -B Experiments/DeveloperPreview/check.py` to exercise creation, the CLI, the independent JS runner, relocation, tampering and failed publication. See also the [Incursa.Time library](../../examples/periods/), [numeric deployments](../NumericHost/), [portable application boundaries](../Computation/ApplicationBoundaries.md) and [editor support](../Editor/).
