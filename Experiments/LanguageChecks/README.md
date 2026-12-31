# Give conformance and compatibility

Use [Give v3](../../examples/unified/) for new projects. The [value matrix](ValueMatrix.cs) covers substitution, checked arithmetic, guards and record projection. The [end-to-end checks](unified.py) load the same compiled programs on multiple engines.

## Library and compiler recording requirements

Use the [language contract](Language.md#console-callers-and-imported-constants) to judge changes. Run the following checks from the repository root with the .NET 10 SDK, Python 3.10+ and Node.js for the Wasm checks.

```sh
dotnet build Experiments/Library -c Release
dotnet build Experiments/RecordRunner -c Release
dotnet build Experiments/LocalRequests -c Release
dotnet run --project Experiments/ExpressionChecks -c Release
python3 -IB Experiments/LanguageChecks/console_imports.py
python3 -IB Experiments/LanguageChecks/linked_build.py
python3 -IB Experiments/LanguageChecks/linked_trace.py
python3 -IB Experiments/LanguageChecks/explain_binding.py
python3 -IB Experiments/LanguageChecks/thermal_range.py
python3 -IB Experiments/LanguageChecks/thermal_build.py --requests Experiments/LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll --targets
```

| Check | Required observation |
| --- | --- |
| [Console binding](../ExpressionChecks/ConsoleLibraryChecks.cs) | A source and its matching pin give the same program. Check transitive dependencies, unchanged old pins, changed bodies, private names, stale pins and dormant host declarations. Invalid selections must fail before I/O. |
| [Console interaction](console_imports.py) | Compare exact output and exit or failure for standalone, source and pin forms. Hold input until each prompt arrives. Preserve output before overflow, skip the unused conversion on exit 7 and reject stale expectations. Check [shared stream boundaries](../ConsoleChecks/README.md) separately. |
| [Specialized quotes](../ExpressionChecks/RecordDemandChecks.cs) | Compile the print shop with the gate at the function boundary and at the count expression. Compare source and pinned bytes, checked and prepared outcomes before and after specialization. Test each export, pairs sharing a quote and all eight together. A count-only reduction must retain the check, omit the price, and update both ends of the private call. A serial whole quote retains the price and its overflow. |
| [Serial statements](Modules.md#serial-call-compatibility) | Check exact output at zero and a valid input for four record projections in ordinary and serial callers, each from source and a pin. The inline first field can print before division fails. A separate serial assignment must prevent that write. |
| [Temperature range](thermal_range.py) | Require identical retained source and pin bytes. Check the two exact nominal graphs, signed 64-bit intermediates, positive divisor and the integer interval where truncation fits `int`. Reject a changed multiplier or moved offset. The moved offset must change 318 to 319 at −1. |
| [Temperature targets](thermal_build.py) | Compare compiler and live arithmetic, swapped units, stale pins, edited constants and a dormant overflow. Use `--requests` for checked and prepared package runs. Use `--targets` for independent rational answers, malformed input and a stale reference on checked batch, CIL JIT and Node Wasm. |
| [Build evaluation](../ExpressionChecks/ImportedBuildChecks.cs) | Preserve evaluator demand and outcomes at cap one, exact length and truncation. Keep GV2015 for checked failure and GV2080 for budget exhaustion. Include a skipped failing branch and a caller with no runnable entry. |
| [Two-document recording](linked_build.py) | For scalar and Console callers, compare source and pin, even for equal basenames and overlapping UTF-16 positions with CRLF and supplementary text. Check the library operation and caller diagnostic separately. Stale pins must fail before emitting a recording. A separate explicit run must yield 41 on input 4. |
| [Binding explanation](explain_binding.py) | Inspect without running. Check actual skips, attempts, hits and failure propagation across standalone, source and pinned programs. Verify identity, same-name sources, UTF-16 locations, decimal precision, validation, recovery and serial order. Reject invalid batches before execution. |
| [Independent batches](../../examples/fares/README.md#compare-independent-batches-from-the-terminal) | Match fresh single-batch evidence in file order at both worker limits. Separate independent batches, allowed workers and active calls. Verify zero work on inspection, isolation for identical inputs, changed fixed fields, late invalid requests and bounded input and output. |
| [Runtime control](linked_trace.py) | Keep the two real conversions, their separate failure paths and the final subtraction distinct from build-time evidence. Validate source revisions even when the executable bytes agree. |

For a release, exercise both restricted and trusted VS Code windows using [the packaged extension checks](../Editor/tests/packaged.py). Verify edits and rebinding before launch, one launch per accepted command and the original result after an edit during a run. For [bound compiler replay](../Editor/tests/linkedBuildHost.cjs), check both saved-library and pinned forms with scalar and Console callers. Record success, overflow and repair. Compare visible selections with the actual caller and library events even at identical filenames, lines and UTF-16 offsets. Require independent breakpoints, reverse navigation, no stop in a skipped branch, no operation location for generated steps and a visible diagnostic past the 4,096-event cap. In [Ask](../Editor/tests/consoleLibraryHost.cjs), verify two freezes before running the prompts separately.

[Command checks](../Editor/tests/linkedBuildReplay.cjs) must also reject stale documents, BOM-only changes, optional project creation or deletion, identical replacements and late replies after rebinding. A delayed notification from a prior save must not invalidate the newly selected file. [Recording checks](../Editor/tests/linkedBuildLocations.cjs) distinguish a zero-event diagnostic, a complete recording and a bounded prefix.

## Compatibility profiles

See the [language contract](Language.md) and [collection substitution tests](CollectionChecks.cs).

Earlier Give projects use an explicit profile. Use `.gv` for source files and `.gv.json` for project manifests (`give.project.v2` for new records and segments, `give.project.v1` for earlier profiles). Pick the target before diagnosing a rejected file. For example, `int Price(int n){return n*2;}` works as a library export. Checking it as a Flow program reports a missing `main`.

Legacy [Give projects](../RecordRunner/) persist an explicit profile. The records and segments profiles have separate collection entry points and [records](../RecordChecks/adversary.py) and [segment](../RecordChecks/segments.py) compiler checks.

## Live HTTP checks

Run [the private folder checks](../Editor/LocalHttp.md#verify-the-workflow) against the packaged extension. Use the exact [length programs](../../examples/learn/Units.md#write-two-files) in a new external folder. Keep the [language rules](Language.md#projection-and-completion) separate from the desktop controls.

- Reject the wrong unit, import, helper syntax and entry type before listening. Report the original caller or library location even if both files use the same name. Check a valid retry. Restricted Mode leaves the empty folder untouched.
- Run [the six predictions](../../examples/learn/Units.md#save-the-six-predictions) with **Give: Test Bound Cases**. Match `give test --package` on the same saved pair, including duplicate inputs and one-based positions. Require a wrong failure at case 5 and `3048` versus `3000` at case 1 after rebinding the edited factor. Check missing, empty, malformed, dirty and replaced test files, cancellation and an unused read declaration. Leave unsaved work alone and never start a listener, host hook or replay.
- Hold one real POST for `12` at the projection in `Length.gv`. Require no response bytes and no multiplication yet. Show `12`, step to `254` and then `3048`, inspect both operands and the actual call site and continue the original request to HTTP 200. A competing valid request gets 409. Health stays available.
- Require `8454661` to stop on the original multiplication overflow and return 422, then repeat `12` successfully. Check the contract, zero, adjacent last success, recovery to 42, canceled client and stale Continue. A malformed owner command or evaluator callback failure cannot become a Give failure. Preserve old trace and activation results.
- Close the listener on Stop, an observed edit or identical file replacement, owner loss and real window close while held. Changing `254` to `250` must require an explicit restart and give `3000` on input `12`. Check the original result again after restoring. Match the saved-source replay plan and separately compiled HTTP result. Preserve demand for the projected, whole and serial [label calculations](../../examples/learn/LabelStudio/README.md) and signed [temperature](../../examples/learn/Temperature/README.md) inputs.

## Run the probes

From the repository root with the .NET 10 SDK, run all cases or pass one case name to see the exact input and first diagnostic per target. A reproduced rejection counts as a passing check.

```sh
dotnet build Experiments/LanguageChecks -c Release -m:2
probe=Experiments/LanguageChecks/bin/Release/net10.0/LanguageChecks.dll
dotnet "$probe"
dotnet "$probe" --list
dotnet "$probe" return-call
dotnet "$probe" return-text
dotnet "$probe" nested-call
dotnet "$probe" grouped-call
dotnet "$probe" mixed-call
dotnet "$probe" wrong-operand
dotnet "$probe" compare-calls
dotnet "$probe" predicate-type
dotnet "$probe" nested-if
dotnet "$probe" arm-helper
dotnet "$probe" recurse
```

## Compatibility matrix

Each row names a complete [probe](Program.cs). A dash means that target rejects the particular file, including its entry signature. Apps adds host checks to Flow. Library uses the named export, usually `main`.

| Source case | Flow | Apps | Text | Data | Library |
| --- | :---: | :---: | :---: | :---: | :---: |
| `ports` · legacy `fn main()` with two results | yes | – | – | – | – |
| `arithmetic` · typed `int main()` | yes | yes | – | – | yes |
| `return-call` · `return Id(n);` | yes | yes | – | – | yes |
| `nested-call` · `return Id(Id(n));` | yes | yes | – | – | yes |
| `embedded-call` · `var x=Id(n)+1;` | yes | yes | – | – | yes |
| `grouped-call` · `return (Id(2)+1)*Id(4);` | yes | yes | – | – | yes |
| `arm-call` · calls in both return arms | yes | yes | – | – | yes |
| `mixed-call` · `var n=Length(s)+1;` | – | – | – | yes | yes |
| `grouped-text` · `return (Trim((s)));` | – | – | yes | yes | yes |
| `arg-math` · `return Id(Id(1+2)*3 + -2);` | yes | yes | – | – | yes |
| `nested-text` · `return Hex(Utf8(Trim(s)));` | – | – | yes | yes | yes |
| `nested-io` · `write(output.total,read(input.price)+1)` | yes | yes | – | – | – |
| `return-text` · `return Trim(x);` in a text helper | – | – | yes | yes | yes |
| `shape` · project a record into a shape | yes | yes | – | – | – |
| `io` · `read(input.price)`, `write(output.total,x)` | yes | yes | – | – | – |
| `twice` · read the same input twice | yes | – | – | – | – |
| `predicate` · `if(Id(n)+1)` | yes | yes | – | – | yes |
| `compare-calls` · `if(Score(n)<Threshold(n))` | yes | yes | – | – | yes |
| `named-predicate` · `if branch(Id(n)+1<3)` | yes | yes | – | – | – |
| `data-predicate` · `if(Length(s)+1<10)` | – | – | – | yes | yes |
| `named-if` · `if branch(x){…}` and later return | yes | yes | – | – | – |
| `arm-helper` · terminal choice calling a helper | yes | yes | – | – | yes |
| `text` · `text main(text s)` with Utf8 and Hex | – | – | yes | yes | yes |
| `reserved` · user-defined `Length` helper | – | – | yes | – | – |
| `mixed` · text, integer comparison and Trim | – | – | – | yes | yes |
| `read-text` · `ReadText(input.price)` | – | – | – | yes | – |
| `import` · exported Price with declared Rate callback | – | – | – | – | yes |

## Compose typed expressions

Calls can appear on either side of an arithmetic operator in initializers, arguments, ordinary returns and both return arms. Multiplication, division and remainder bind more tightly than addition and subtraction. Operators at the same level associate left to right. Parentheses change grouping without adding work.

Each call has its own source location and is evaluated once when demanded. Bind a result to a variable to share it. Branch guards and serial success gates still apply.

```text
int main(){
    var n=Id(7)+1;
    if(n<10){return (Id(n)+1)*2;}
    else{return 1+Id(n);}
}
int Id(int n){return n;}
```

For a text program use `text main(text s){return Trim(s);}`. A library export can return a declared callback directly (`return-import`). The legacy `fn` form keeps its named result map.

## Compute a condition

A typed `if` tests an integer expression for nonzero or compares two signed integer expressions using a single top-level `<`. Each side gets its own expression budget. Calls, grouping and arithmetic work on either side. Text values need conversion or an operation such as `Length` that returns an integer. Chained comparisons and `==` are unsupported.

```text
int main(){
    var n=2;
    if(Score(n)<Threshold(n)){return n;}
    else{return 0;}
}
int Score(int n){return n*2;}
int Threshold(int n){return n+3;}
```

Each demanded occurrence runs once. Both operands may advance independently. A failed comparison input blocks both arms. Inside a `serial` function, the preceding statement must succeed before predicate work starts, and the entire predicate must succeed before the selected arm runs. A deferred library function can omit unused read arguments outside `serial`. Ordered callback obligations still apply.

Typed Flow also accepts these expressions in named statements such as `if branch(Id(n)+1<3){var y=n;}`. Legacy `fn` named conditions still require references.

## Pass expressions as arguments

Typed arguments can contain calls, references, signed integer literals, grouping and arithmetic where the profile supports those types. For example, `Twice(Read(n+1))` computes the inner argument once per demanded occurrence, even if `Twice` uses its parameter twice. A library helper that ignores its parameter can still leave an ordinary read undemanded. Ordered callbacks retain their resource obligations. Nested calls are lowered inside out, left to right. In a serial block the whole statement is one sibling. Its independent arguments can overlap and the next statement waits for all required work.

The parser budgets 64 operators, groups and calls combined per expression. A call that fills the entire expression is free. In `Id(n)+1` the call and the operator each cost one. An over-budget expression reports MS2010. Split large expressions into named bindings, keeping independent work in a `par` region when extracting it inside `serial`. Graph expansion limits still apply.

## Common failures and repairs

- **Branches.** A terminal `if` can end either arm, including a chain of `else if` alternatives. Every path must return a value. Both `nested-if` and the extracted `arm-helper` work. Outer locals remain visible in both inner arms. Named blocks have separate rules. A branch local cannot escape (`branch-local`, MS3023), and sibling arms cannot redeclare a name (`repeat-name`, MS3006).
- **Calls.** Legacy `fn` still requires references. In typed functions a resource must remain a literal name such as `input.price` (`dynamic-resource`). Give v3 also accepts declared operations on computed receivers. `Id(1)(2)` fails with MS2011 (`indirect-call`). Arithmetic needs integer operands. In Data or Library use `Length(s)+1` for a size, since `Trim(s)+1` adds an integer to text (`wrong-operand`, MS5108). Text accepts grouped variables and calls but has no integer arithmetic.
- **Recursion.** Unused cycles still fail binding. Compare `recurse` (Flow MS3015) and `text-recurse` (Text, Data and Library MS5110). Keep helpers acyclic and drive repetition from the host.
- **Names and literals.** ASCII identifiers allow letters, digits and underscores, starting with a letter or underscore. Unicode comments survive. Non-ASCII identifier characters trigger MS1001. Quoted text parses in the shared syntax and binds in Give v3. Older profiles still take text as an argument. The older profiles accept nonzero tests or `<`. The `equality` case parses and fails legacy binding. [Give v3](Language.md) also supports Boolean expressions. Rename `Length` when moving from Text to Data or Library (MS5103).
- **Host boundaries.** Apps requires one output named `result`, 1–256 nodes and matching manifest entries. Read once and share the binding. Library rejects `ReadText` (MS5200). Declare an import or pass the value as a parameter. Compare `import` and `undeclared` (MS5106).

## What is checked

[The shared parser](../../Compiler/Parser.cs) must round-trip the source. [Flow binding](../../Compiler/SemanticModel.cs) and emission must agree on these small cases. The probes verify Flow graphs and apply [Apps manifest validation](../Apps/Library.cs) with empty resources except for `io`, `nested-io`, `return-write` and `twice`. They also invoke [Text](../../Compiler/TextCompiler.cs), [Data](../../Compiler/DataCompiler.cs) and [Library](../../Compiler/DataCompiler.Library.cs), verifying successful data graphs and checking the callback export is asynchronous. These are compile-time examples. They do not execute providers, test editor behavior or establish runtime equivalence.
