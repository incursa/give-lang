# Direct native integer experiment

Run from the repository root on macOS or Linux with the .NET 10 SDK, Python 3.10+, Clang with LLVM opaque pointer support and clang++ with C++17 threads.

```sh
python3 Benchmarks/Native/run.py --check
python3 Benchmarks/Native/run.py --source local --samples 5 --harness Benchmarks/Harness/run.py
```

Omit `--harness` for standalone measurements. Each invocation builds in a fresh `tmp/native/trial-*` directory. The second command writes `tmp/native/evidence.json` with raw samples, medians, checks, tool versions, artifact hashes and the trial path. The optional process harness adds four A and three B JSON reports in the trial directory. Set `--source` to the actual source revision including any local patches. No compiler or .NET runtime is needed to run the resulting `native` binary.

## What is compiled

The repository library CLI compiles [Rules.msf](Rules.msf) both to a portable plan and to a CIL assembly consumed by a separate C# program. [Emitter](Emitter/Program.cs) reads that plan through `PlanDocument.Read`, validates every step, follows demand back from the result and emits a straight-line LLVM function per export. Each reachable slot gets one SSA value. Clang compiles the module at `-O3`. Plain i32 arithmetic wraps, comparison uses signed less-than, and the shift loop uses a logical right shift as defined by the [LLVM language reference](https://llvm.org/docs/LangRef.html).

The target accepts at most 32 arguments and 256 steps per export, all pure integers. Supported operations are constants, parameters, Copy, Add, Sub, Mul, Less and Select with leaf choices. The leaf restriction prevents evaluating a discarded computation. Unknown hosts, guards, serial edges, effects, division and remainder are rejected, including in dead slots. The only optional binding is `--spin-xorshift32`. To inspect generated IR after running the driver, set `d` to the trial directory.

```sh
dotnet "$d/artifacts/bin/Emitter/release/Emitter.dll" emit "$d/pure.json" "$d/standalone.ll"
"$d/native" pair llvm2 123456789 987654321 8000000 5
```

### A · Matched kernel

The source expresses two independent calls to the pure `Spin` capability and a wrapping sum. The shift loop is handwritten LLVM IR at that explicit boundary because the source language lacks loops and bit shifts. The direct competitor independently implements the same loop in [C++](direct.cpp). Seeds and nonnegative signed round counts arrive at runtime. Each arm repeats unsigned xorshift32 with shifts 13 left, 17 right and 5 left. At 8,000,000 rounds per seed, 123456789 and 987654321 produce 2190678960 and 728102442, summing to 2918781402.

| Mode | Implementation | Workers |
| --- | --- | --- |
| llvm | plan lowered to LLVM | caller |
| cpp | direct C++ | caller |
| llvm2 | plan plus explicit submit and join | caller and one helper |
| cpp2 | direct C++ with the same submit and join | caller and one helper |

A second entry point is emitted only for the sum of two distinct Spin slots with leaf operands. The [driver](runner.cpp) creates a persistent helper for that process. Each pair submits one arm, evaluates the other on the caller and waits for completion. One caller, one outstanding job and a condition variable suffice. No stealing, automatic grain choice, nested forks, concurrent invocations or cancellation are implemented. Shared and unused kernel slots lower to one and zero calls respectively.

Each fresh process warms once and then times a batch of identical pairs, checking every result and summing them. The Python driver checks output and submission counts against an independent oracle. Translation units are separate with no LTO, and kernel functions are marked noinline. The A values in `evidence.json` are batch nanoseconds divided by measured calls. The optional harness measures the **whole process** at 8M, counting the untimed warm pair too. A uses CIL for correctness only. When the adaptive runtime is present, a separate CIL process verifies the first sample, three parallel decisions and one worker-limited decision on full-size pairs.

### B · Synthetic file application

Python generates 65,536 little-endian pairs of 32-bit words from seed 152026. Each process reads the file, computes Dense per record, folds the words into a wrapping order-sensitive digest and prints JSON. Dense expands 16 polynomial rounds entirely from source into 130 plan steps with no callback. The matched C++ version uses a loop. All three programs must return digest 4105621761. File generation, compilation and Python verification are outside timing. Startup, file reading, CIL JIT where applicable, hashing, printing and exit are included. This small workload is sensitive to startup and filesystem cache, so the differences cannot isolate code-generation quality.

## Correctness and interpretation

`--check` compares native and generated CIL outputs against Python on 287 boundary, generated and sweep vectors. It also builds an independent callback-free module, checks signed selection and sharing, rejects ten invalid or unsupported cases, verifies a dependent pair stays sequential and repeats 1,024 alternate-seed calls per native mode. Timing order within each sweep point is deterministically shuffled. Exploratory samples on a shared host do not establish a stable crossover. Recheck on a quiet machine with pinned policy before selecting a threshold. At low work sizes wakeup and synchronization can dominate. At high sizes each arm is a serial dependency chain, so this topology can exploit only two-way parallelism.

[Tapir/LLVM](https://cilk.mit.edu/tapir/) by Schardl, Moses and Leiserson [represents logical parallel control flow in compiler IR](https://doi.org/10.1145/3018743.3018758) so optimization can precede runtime lowering. Here the plan retains dependence information until emission, then LLVM sees ordinary external submit and join calls. A useful follow-up would keep fork structure visible through optimization and compare with [OpenCilk spawn and scope](https://www.opencilk.org/doc/tutorials/introduction-to-cilk-programming/) at [one and two workers](https://www.opencilk.org/doc/users-guide/getting-started/) and measure [work and span with Cilkscale](https://www.opencilk.org/doc/reference/cilkscale/). This experiment runs stock Clang only. It supplies no Tapir or OpenCilk timing.

All fixtures are synthetic. This repository experiment implements the requested xorshift workload and original polynomial fixture. No upstream benchmark, dataset or third-party source is vendored. The local toolchains remain separately installed. Upstream [LLVM uses Apache 2.0 with LLVM exceptions](https://llvm.org/LICENSE.txt).
