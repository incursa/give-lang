# Give 101 compatibility and editing

Version 0.14.33 added initialized typed locals, [compiler replay](../Editor/DEBUGGING.md#follow-a-constant-into-the-running-program) and [console operations](../ConsoleChecks/README.md). The current compiler also accepts an `int` on the right of a text append. The first spelling below works across all three versions.

## Reproduction and immediate repair

Open [Numbers.gv](../Editor/examples/Numbers.gv) as a Give v3 project. Two earlier writes put the declaration in the middle of a block. Run Give prints 5 on the first labeled line and 15 on the next. The same check works from the repository root.

```sh
./give run Experiments/Editor/examples/Numbers.gv
./give test Experiments/Editor/examples/Numbers.gv
```

| Declaration and output expression | 0.14.32 | 0.14.33 | Current compiler |
| --- | --- | --- | --- |
| `var x = 5;` with `$"Value of x: {x}"` | 5 then 15 | 5 then 15 | 5 then 15 |
| `int x = 5;` with interpolation | MS2003 at line 9, column 5 | 5 then 15 | 5 then 15 |
| `var x = 5;` with `"Value of x: " + x` | MS5108 at line 10, column 40 | MS5108 | 5 then 15 |
| `int x = 5;` with text plus integer | MS2003 first | MS5108 | 5 then 15 |

For code that must still run on 0.14.32, use `var` and interpolation. All four spellings now emit identical plans. In the reverse order `x + " items"` still needs `FormatInt(x)`. Choose **Format this integer with FormatInt** to wrap precisely that operand. The editor rechecks the proposed edit and its document version. It preserves grouping, comments and line endings.

## E03 · Check an explicit type on an initialized local

The parser accepts `type name = expression;` at the first or any later ordinary statement position. The initializer sees the preceding bindings. A new local cannot hide an existing one. The declared type constrains later assignments and captures. `long amount = 5;` works. `byte amount = 256;` reports a range problem. Use an explicit checked cast for a narrowing runtime conversion. A record retains its nominal identity and its validators.

The [binding tests](../ExpressionChecks/TypedLocalChecks.cs) cover ordinary and nested blocks, branches, early exits, serial and parallel regions, loop bodies, lambda blocks and helpers used during compilation. A declaration alone never forces an unused value. Use `int` or `var` for the index in a counted `for` loop. Local-function bindings still use `var`. Existing restrictions on statements in open generic templates continue to apply.

Missing initializers report GV2120. An unknown type reports GV2003. A primitive mismatch reports MS5109 at the initializer. Record mismatches use the existing nominal type diagnostic. These checks include unreachable or dormant branches under the existing source rules.

The [compatibility test](../ExpressionChecks/typed_locals.py) covers seven scoped libraries, a flat library and six source bundles. An otherwise unchanged source with a typed local requires `give.module.v20` or `give.bundle.v26` for the source container. A false version label, stale pin or historical lowering request fails. Runtime plans retain their ordinary operation-based format. The [extended source tests](../ExpressionChecks/extended_sources.py) cover v21 modules and v27 bundles. A pure library that imports another pinned module uses [v22](../TypesBcl/ScalarText/README.md).

The [compiler replay comparisons](../ExpressionChecks/LocalReplayChecks.cs) change the type annotations while holding each expression at the same location. They pair 80 folded and 104 retained builds, including 46 overflows. All 902 event limits preserve the original prefix and verdict. The successful pairs have matching plan bytes and pass 4,416 runtime checks. Eight further pairs refuse before evaluation. An existing restriction prevents passing a helper with a serial barrier as a privately deferred argument to `Require`. Both spellings give GV2015 there and neither records a multiplication.

## T02 and T05 · Assess text plus int

When the left operand is text and the right operand is exactly `int`, `+` uses the invariant decimal conversion from interpolation. Adjacent text and `char` keep their usual behavior. Addition still associates to the left. Use parentheses to compute a sum before appending it.

Three [language checks](Program.cs) previously required rejection. `"x" + 42` and `"x" + Id(42)` now produce `x42`. `if (true) { "ok" } else { "x" + 42 }` now type-checks and returns `ok` without evaluating the other arm. A [byte constant control](../ExpressionChecks/byte_constants.py) also checks that `"A"+65` yields `A65`. An integer never becomes a character implicitly.

| Expression | Result |
| --- | --- |
| `"n=" + 1 + 2` | `n=12`, two successive appends |
| `"n=" + (1 + 2)` | `n=3`, one numeric addition |
| `1 + 2` | Integer 3 |
| `"n=" + (2147483647 + 1)` | Overflow when demanded |
| `"n=" + (34 / n)` | DivisionByZero only for a demanded zero divisor |
| `n + "x"`, `"x" + true`, `"x" + (long)n` | Rejected |

The [paired check](../ExpressionChecks/text_joins.py) compares emitted models with explicit `FormatInt` and checks 196 evaluations, including signed extremes, Unicode, arithmetic failures and the order of two console reads.

## Loops and updates

Use `foreach (char c in text)` for Unicode scalars and `foreach (int b in bytes)` for unsigned byte values. `var` infers the same types. A new `foreach (int c in text)` reports GV2034. Historical modules and bundles whose reader inferred `char` despite the old `int` spelling retain that interpretation on replay.

For an owned array, `foreach (var row in rows)` evaluates the receiver once. The item is read-only and a declared record must have the correct nominal type. Replacing `rows` during the loop leaves the iteration on its original snapshot. The [array checks](../ExpressionChecks/ArrayEachChecks.cs) cover both execution paths and exact visit limits.

An assignment statement can use `++`, `--`, `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=`, `>>=` or `>>>=` on a writable local when its ordinary operation and assignment are legal. These statements produce no value. `label += count;` follows the same text rule as `label = label + count;`.

## Editor coverage

| Task | What to try | Boundary |
| --- | --- | --- |
| Syntax and semantic highlighting | In [Freight](../../examples/learn/Freight.gv) inspect a parameter, local, field and method. In a string, compare a placeholder with a literal brace. | TextMate works during edits. Semantic facts require a checked source snapshot. The theme controls appearance. |
| Completion and signature help | Complete `order.rates.` in Freight. In the [prompt](../ConsoleChecks/Prompt.gv), complete `Console.` in a statement and then in a value position. | Console output appears for statements. Input requires parameterless main. Pure measurements are available to helpers. |
| Definitions, references and outline | Go to Definition on a nested field, then find its references. Open the outline for [Tickets](../../examples/learn/Tickets.gv) and inspect its local function. | The outline is document-local. Imported declarations use the existing explicit project and package bindings. |
| Diagnostics and fixes | Try `42 + " items"`, a loop annotation mismatch and a second independent error. | The editor offers corrections only after a successful recheck and rejects stale edits. |
| Highlight and rename | Use F2 on a local, loop variable, local function or lambda parameter. Check captured uses, strings and same-spelled siblings. | A fresh name of at most 64 characters, at most 512 occurrences, exact binding and a successful recheck are required. |
| Format Document | Choose two spaces and repeat. | Only leading indentation changes. Literal contents and comment bodies are preserved. |
| Run and replay | Run [Numbers](../Editor/examples/Numbers.gv), answer the two prompts in Prompt and set a breakpoint in [Squares](../Editor/examples/Squares.gv). | The saved-project gate applies. Replay Last Run shows the saved operation sequence and byte counts without repeating effects. A failing initializer can still be inspected. |

The added editing operations target checked standalone Give documents up to 8,192 tokens. Existing generic, theorem, explicit frozen-build, package and legacy services keep their separate boundaries. The real VS Code host checks use disposable profiles. [Verification commands](../Editor/README.md#verify-and-package) include the optional TextMate engine pass and the packaged extension path.

## Integrated checks

Run these commands from the repository root. The [scorecard](../../GIVE_SCORECARD.md) records the verification status. The [portable console guide](../ConsolePortable/README.md) includes offline browser and terminal checks.

```sh
sh Experiments/Architecture/check.sh
sh Experiments/Editor/build.sh
sh Experiments/Editor/tests/host.sh --give101
```
