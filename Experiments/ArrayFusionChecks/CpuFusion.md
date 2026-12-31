# Combine vectorized CPU loops

[Curve.gv](Curve.gv) reduces the intensity of each sample, inverts it and reduces it again. The program uses ordinary loops and helper functions.

```give
public bytes main(bytes samples) {
    var adjusted = Reduce(samples);
    return Reduce(Invert(adjusted));
}
```

Each reduction calculates `(value * 3 + 2) / 4` with integer rounding. Both divisions matter. Give can carry each rounded result into the next calculation before storing a byte.

## Try it

Run from the checkout root with the .NET 10 SDK. The same package works with the checked runner and the CPU compiler.

```sh
work=$(mktemp -d)
src=Experiments/ArrayFusionChecks
./give package --entry Levels.main "$src/Curve.gv" > "$work/curve.json"
./give publish-arrays "$work/curve.json" jit "$work/curve"
cat "$work/curve/api.json"
python3 -c 'import sys; open(sys.argv[1],"wb").write(bytes(range(256))*4096)' "$work/data"
DOTNET_TieredCompilation=0 dotnet "$work/curve/GiveArraysApp.dll" --compare-ranges "$work/data" "$work/output" > "$work/calls.csv"
```

Look for `cpuFusion` in the manifest. Curve has three logical passes, one generated stage and zero scratch bytes. [Pulse.gv](Pulse.gv) has four passes that read neighboring samples. Try it with entry `Signal.main` in a new output directory. [Edges.gv](Edges.gv) uses `Camera.main` and reads the preceding and following image rows.

## How Give decides

The [CPU planner](../Library/Cil.StencilFusion.cs) takes a verified, pure chain of byte transforms. [The existing proof](../Library/Stencil.cs) bounds every read, each arithmetic step and the final byte. A shared result or host join ends a chain in the [graph backend](../Library/ByteGraph.cs). The program and stored model have no scheduling annotations.

* When the next pass reads only the current index and has identical zero borders, it can use the previous value directly. The [emitter](../Library/Cil.Stencil.cs) uses signed 16-bit vector lanes and a scalar tail. Repeated reads reuse the same local. A different guard can turn a skipped zero into a nonzero result, so it keeps a distinct stage.
* When a later stage reads other indices, Give works backward from a disjoint output tile to compute how many extra samples each earlier stage needs on either side. Row tests use the original global indices. With one intermediate, blocks of at least 16 overlapping samples carry over into the next tile. Other ranges compute their own margins. Neither case needs a global barrier between passes.
* A worker rents one or two private scratch buffers and clears them on return. The tile payload is 32 KiB with one buffer or 16 KiB with two. The manifest gives the active scratch size with margins. The pool can supply larger arrays. Physical cache residency depends on the processor and other work.
* Tiling needs at least two workers and an input larger than the combined active scratch. Direct vector fusion can run with one worker. The planner skips fusion if an extra margin exceeds a quarter tile in total or if the chain exceeds 384 expression nodes. Both are conservative limits on duplicated work and code size. A pilot that tiled [Smooth.gv](Smooth.gv) was about 3% slower and grew its DLL from 23 to 40 KiB. The final compiler emits the earlier DLL byte for byte on that program.
* A requested phase trace executes the separate passes so that the reported barriers are real. The timing rows in `--compare-ranges` run without tracing. Each final trace row has three leading fields followed by 12 cells per logical pass, with a minimum of 24. In the published command, keep its companion `api.json` for the phase count.

## M4 Pro measurements

Warm .NET 10 JIT, 1 MiB input, four logical processors available, automatic worker choice, tiered compilation off. Each program ran in five fresh processes with 15 paired blocks each. A block measures both invocation orders. Times are medians of the two-call means for each version. Percentages are the median of the reductions calculated within each block.

| Give program | Earlier µs | Current µs | Time saved | Faster blocks |
|---|---:|---:|---:|---:|
| Three intensity calculations | 142.4 | 66.8 | 52.3% | 73/75 |
| Four signal passes | 165.2 | 115.5 | 29.7% | 69/75 |
| Blur and edge detection | 197.6 | 178.0 | 9.9% | 67/75 |
| Wide average, unchanged DLL | 24,919.7 | 24,903.3 | −0.3% | 33/75 |

With one worker Curve took 40.2% less time. Current-thread allocation fell from 2,097,440 to 1,048,680 bytes. The JIT's ARM64 inner loop had a single vector input load, arithmetic on both widened halves including both shifts, and one vector output store. With four workers requested, reductions were 50.5% for Curve, 30.7% for Pulse and 11.0% for Edges. A separate trial of forced tiling with one worker cost about 4% on Pulse and Edges, motivating the minimum worker rule.

These times cover the emitted CPU method, including scheduling and output allocation. They exclude compilation, file handling and output verification. The wide average is a timing control. Native AOT and JIT produced the same four-pass Pulse output as independent arithmetic on this Mac. The performance table covers JIT only.

## Repeat the comparison

Run `sh Experiments/ArrayFusionChecks/check.sh` after building the Release Library tool. The controls check independent results, boundaries, concurrency, traces, hardware intrinsics disabled, a large offset, and a skipped zero that maps to a nonzero value.

For the paired benchmark, save an earlier Release Library tool with its dependencies. Set `previous` to that copy's Monad.Library.dll. The [driver](fusion-bench.fsx) loads generated assemblies and checks each output outside the timer. It contains no application calculations.

```sh
src=Experiments/ArrayFusionChecks
current=Experiments/Library/bin/Release/net10.0/Monad.Library.dll
work=$(mktemp -d)
for name in Curve Pulse Edges Smooth; do
  entry=$(head -1 "$src/$name.gv" | sed 's/namespace //;s/;/.main/')
  dotnet "$current" package --entry "$entry" "$src/$name.gv" > "$work/$name.json"
  dotnet "$previous" build-arrays "$work/$name.json" "$work/old-$name"
  dotnet "$current" build-arrays "$work/$name.json" "$work/new-$name"
done
for seed in 0 1 2 3 4; do
  DOTNET_PROCESSOR_COUNT=4 DOTNET_TieredCompilation=0 dotnet fsi --nologo --quiet --exec "$src/fusion-bench.fsx" "$work/old" "$work/new" "$seed" 15 >> "$work/measurements.jsonl"
done
```

In each JSON line, `workers` zero requests automatic scheduling. The first two `us` entries are the earlier method and the last two are the current one. `fusedFirst` describes the execution order. `alloc` counts only the calling thread's managed allocations.
