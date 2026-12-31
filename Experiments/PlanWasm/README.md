# Portable plan to WebAssembly

Compile a [computation plan](../Computation/Boundaries.md) into an import-free Wasm module. The .NET 10 builder references only the computation model. Execution uses the plan JSON, the matching module and a JavaScript host. No .NET runtime or source compiler is needed at execution.

From the repository root, build Stock and evaluate two of its slots directly.

```sh
mkdir -p tmp/plan-wasm
dotnet build Experiments/Library -c Release
dotnet Experiments/Library/bin/Release/net10.0/Monad.Library.dll plan \
  Experiments/Preview/Stock/Rules/Stock.msproj.json > tmp/plan-wasm/stock.json
dotnet run -c Release --project Experiments/PlanWasm -- build \
  tmp/plan-wasm/stock.json tmp/plan-wasm/stock.wasm
node - <<'JS'
const bytes = require("node:fs").readFileSync("tmp/plan-wasm/stock.wasm");
const ops = new WebAssembly.Instance(new WebAssembly.Module(bytes)).exports;
console.log(ops["Available.7"](3, 5)); // 1
console.log(ops["Available.8"](3, 9)); // 12
JS
```

## Execution boundary

The builder reads `monad.computation.v1` through v5 with `PlanDocument.Read`, verifies operation signatures and emits one function per pure integer occurrence. Each function is named `<export>.<one-based activity ID>` and takes two signed i32 values, returning one i32. Pass zero for unused operands. There is no start function, imported operation or linear memory.

* `Const` embeds its literal. Integer `Copy` returns its left operand. `Less` compares signed operands and returns 0 or 1.
* `Add`, `Sub` and `Mul` wrap. `Div` truncates toward zero and wraps the minimum integer divided by −1. `Mod` yields zero for that pair. Both trap on zero divisors.
* The [browser host](../PlanBrowser/) evaluates text (v3), bytes (v4) and lines (v5) as managed values. Their literal payloads stay in the JSON. No integer kernel is generated for those slots. Integer wrapping remains specific to this host. Use [the checked scalar runner](../PipelineJS/Scalar.md) for Give scalar documents.
* The host handles arguments, selections, managed operations and all `host.*` capabilities, including those with integer signatures. A text-only plan such as Dialogue's `Meet` alone produces a valid module with no exports. `Pause.7` returns 1 independently of its ordered conversation.

Within each export, calls to the same provider must agree on argument and result types, effect, resource and groups. This includes calls on untaken paths. The builder accepts simple provider names and qualified Console members. A rejected operation identifies its name, export and slot. Fix the plan before rebuilding.

For whole invocations use the [JavaScript scheduler](../PlanBrowser/). Demand every root. Require successful resource predecessors before testing signed guards, then honor serial prerequisites and evaluate only the selected alternative. A ready integer result alone cannot prove that the other roots succeeded. Validate providers separately and keep each module paired with its originating plan.

## Verify

Run `node Experiments/PlanWasm/check.cjs` with Node and the .NET 10 SDK. It exercises the real Stock and Dialogue plans, an independently constructed 256-slot plan, signed arithmetic boundaries, host isolation and invalid inputs. Rebuilding the same plan must yield identical bytes. A validation failure exits 1 with a message on stderr and leaves any existing output untouched.

Use `node Experiments/PlanWasm/check.cjs --no-build` to reuse Release builds of Library and PlanWasm. Run `node Experiments/PlanWasm/boundaries.cjs` for independent Text, Data and plan host checks, including well-formed modules with incompatible signatures, hidden state, start functions and invalid managed handles.
