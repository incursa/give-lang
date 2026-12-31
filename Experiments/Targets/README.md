# Three executable outputs

Run from the repository root with the .NET 10 SDK. This experiment compiles small, pure integer programs to a .NET assembly, a standalone core WebAssembly module and textual LLVM IR. All three share the normal parser, binder, lowering and structural verification. No C# source is generated.

```sh
dotnet run -c Release --project Experiments/Targets -- emit examples/typed/contacts.msf tmp/contacts raw
dotnet run -c Release --project Experiments/Targets -- demo tmp/contacts.html
```

Open tmp/contacts.html locally. The compiler checks every combination of the three call sites when building the page. It embeds both accepted modules and the rejected programs' diagnostics. No .NET runtime, service or network connection is needed to run this page.

The optional last argument of emit identifies one literal directly inside main to treat as an i32 parameter for testing. Without it the function ignores its argument and uses the original constants. This substitution is specific to the experiment. Use an output directory reserved for generated files. Repeated emission replaces the four kernel files there.

| File | Entry point or content |
|---|---|
| kernel.dll | Static Monad.Generated.Program.Evaluate(int) in a .NET 10 assembly |
| kernel.wasm | Import-free evaluate(i32) returning i32 |
| kernel.ll | LLVM function evaluate taking and returning i32 |
| kernel.json | Original input, reference result and pre-optimization occurrences with UTF-16 spans |

Try a different input in Node, then inspect optimized LLVM IR with Clang.

```sh
node -e 'const m=new WebAssembly.Module(require("fs").readFileSync("tmp/contacts/kernel.wasm")); console.log(new WebAssembly.Instance(m).exports.evaluate(11))'
clang -O3 -S -emit-llvm tmp/contacts/kernel.ll -o tmp/contacts/optimized.ll
```

Expect 33 for input 11. The graph file records source-level dependencies before native optimizations. It cannot identify instruction addresses or the actual execution order inside optimized code.

## Validation

```sh
dotnet run -c Release --project Experiments/Targets -- test
```

The differential suite expects Node and Clang on PATH and a macOS or Linux host that can load native libraries. It emits 128 seeded programs plus five fixed cases, loads the CIL bytes, instantiates Wasm in Node, and compiles a batch of separately named LLVM functions at -O0 and -O3. Each target is compared against source evaluation at nine inputs per case including signed extremes. It also checks deterministic CIL and Wasm encoding within the process and rejects unsupported graphs.

The arithmetic emit command accepts a graph with 1 to 256 const, copy or wrapping add nodes with a single output named result. Guards, success dependencies, settlement constraints, effects and failures are rejected. Use the existing CLI and editor for those programs. Compiler-checked field projections can appear in source because they lower to scalar copies. This experiment does not schedule concurrent work or establish runtime performance or general equivalence.

## Conditional decision

```sh
dotnet run -c Release --project Experiments/Targets -- choice examples/typed/branch-return.msf tmp/choice
```

Open `tmp/choice/decision.html` in a browser. It embeds the same module as `decision.wasm`. This separate command accepts only the verified seven-node decision pattern from the sample. It permits changes to the initial number, signed threshold and constant first result. It rejects extra effects, different operands and explicit waits.

Call `Monad.Generated.Decision.Poll` in decision.dll or `poll` in decision.wasm or decision.ll with three 32-bit integers. Pass the number, the host read state (0 pending, 1 supplied, 2 failed) and the supplied payload. The upper half of the 64-bit result is 0 for waiting, 1 for available, 2 for blocked by the producer or 3 for failed validation. Only tag 1 has a signed 32-bit value in the low half.

The host supplies snapshots and accounts for the read separately, even after an early result. These outputs implement the decision only. The test command checks 675 snapshots per target against the model and direct expected results at five threshold and return configurations. Pending cases use the simulator. Completed cases also use the independent evaluator.
