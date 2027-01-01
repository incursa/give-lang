# Group typed records on the CPU or Metal

Start with [the sales example](../../examples/collections/orders/README.md).
The same [analysis](../Computation/GroupedRows.cs) also recognizes the
[byte-based order and telemetry programs](../ArrayFusionChecks/Groups.md).
Both routes take a verified Give plan. Neither uses a function name to
decide how to execute it.

## What the compiler must establish

The current typed subset has one public input array of records with up to
32 integer leaves and a result array of records with two to eight integer
leaves. A leaf can be inside a nested product. Input and result headers
give each full path in declaration order. Two fields with the same type
and name still have separate positions. See [receipts](../../examples/collections/orders/README.md#group-nested-receipts)
and [gauges](../../examples/collections/gauges/README.md). The code initializes 1 to 4,096 keys to zero, visits the entire
input once and returns the resulting table in key order. A helper can
contain the row update. Give can follow it through editable or pinned
dependencies without adding a runtime frame.

For each result field the compiler checks the original record identity,
input position, previous value, replacement key, operation and contribution.
The previous value must come from the same field at exactly the replaced
key. A sum, maximum or minimum combines it with an independent expression
of that input row. Typed rows support negative contributions. Each
minimum and maximum includes the initial zero. The plan may use bounded integer
operations and division or remainder by a positive literal. Equal
expressions share a node. Only used columns cross the device boundary.

The proof rejects an extra ordered obligation, an early exit, a different
read key, a cross-field recurrence and a potentially failing denominator.
The original evaluator handles these programs. A user can still explicitly
request it with `checked` or `prepared`. A forced device or comparison
request requires the proof.

The [signed arithmetic checks](../TranslationChecks/Grouped/README.md)
cover arbitrary partial sums and the repeated zero seed of a private
minimum or maximum. A second check reads actual batch decisions and asks
for a row that would invalidate the reported limits.

## What can change per call

[Orders.gv](../../examples/collections/orders/Orders.gv) masks each input.
At most 262,133 rows can enter one integer column. Each row contributes
at most 31 × 255 cents. Even if every sale chooses the same store,
2,072,161,365 fits in a signed 32-bit integer. This proof applies to every
admitted input.

[Sales.gv](../../examples/collections/orders/Sales.gv) uses plain integers.
The [range check](../Computation/GroupedRows.Bounds.cs) takes the row count
and the signed range of each required field from the immutable input.
Ranges include zero. Multiplication checks all four pairs of endpoints.
Each intermediate must fit a signed integer. Keys must stay inside the
group array.

For a contribution between `a` and `b`, a subset of at most `n` rows
has a sum between `n × min(0,a)` and `n × max(0,b)`. To keep every
subtotal in range, apply both limits below to each sum.

- For `b > 0`, allow at most `floor(2147483647 / b)` rows per destination.
- For `a < 0`, allow at most `floor(2147483648 / abs(a))`. Compute this
  using wider integers so `int.MinValue` itself is a valid contribution.

Take the smallest limit. If the whole batch fits, skip counting. Otherwise
[evaluate just the key](../Computation/GroupedRows.Keys.cs) for every row.
The same bound covers any partial table, vector or atomic update. It
never assumes that a debit and credit cancel before they meet another
value. A wider integer checks the combined total across destinations.

`InputRanges` records the assumptions for each required column. The
device path validates both endpoints again on its private copy. The
typed Metal kernel uses signed division and remainder and signed integer
atomics. Its shared-key reduction preserves the zero seed of min and max.
The byte kernel retains its unsigned operations.

A device must recheck the destination counts on its detached columns.
Replacing a key with another in range can still overload one destination.
A conservative refusal selects ordinary Give execution with its original
demand and failure order. The bounds on a product can still be too large
when the largest operands occur in different rows.
The next invocation uses fresh bounds. No module or executable is rebuilt.

For example, an invalid store can take precedence over an overflowing
price, even on a later line. `ReplaceAt` needs the checked array shape. A
reader can ask for the line count without demanding the price column.
The [projection controls](../ArrayChecks/BatchBounds.cs) check both input
orders and the independently selected fields.

## Execution and publication

- The managed [CPU path](../MapExecution/ComponentReduction.cs) uses up to
  four bounded ranges with private tables, then merges the results. The
  default ceiling is two workers including the calling thread. Four-field
  blocks use `Vector128<int>` when supported. Other fields and machines use
  scalar updates. Peak workers count overlapping range lifetimes.
- The optional [Metal path](GroupedMetal.cs) uses a detached column per
  required field, in the proof's read order. It checks those columns again
  before using unsigned atomic updates. For the byte route the kernel reads
  the original fixed stride. A second encoder converts the completed table
  to the requested bytes in key order.
- [GroupedBridge.m](GroupedBridge.m) drains a submitted command before
  releasing its buffers. It checks completion markers, processed rows,
  invalid keys and the optional encoding count. The host checks shape,
  value bounds and applicable sum constraints. Only comparison checks
  equality of every cell with a separate CPU execution.
- Automatic typed execution can fall back once after an explicit device
  outage. A mismatch, invalid status, cancellation or delivery failure
  never triggers a retry. The CLI writes the completed result once.
  Calling `RunWithDevice` with a custom delegate trusts that implementation
  to follow the drain and ownership contract.
- Resource observers and explicit execution budgets use the ordinary
  scheduler. A GPU dispatch already submitted can delay cancellation until
  completion. The optional device feature is outside the offline kit.

## Repeated typed batches

Use [several files](../../examples/collections/orders/README.md#process-several-files-with-one-program)
or keep a [batch runner](../MapExecution/GiveComponent.cs) for a single
closed component. Each call gets its own validated input snapshot. A
single-file `auto` request keeps its existing device-first policy.

For repeated calls the [placement policy](../MapExecution/GroupedPlacement.cs)
groups observations by row count and a sample of 32 adjacent key pairs.
The sample estimates contention. Admission still uses complete bounds and
every required key. Inputs under 256 rows stay on the CPU. A change in
shape or an ordinary evaluation clears the active series.

The first eight eligible calls run on the CPU. If the median of the last
five predicts under 10 ms of work over the next 64 calls, defer comparison.
Otherwise compare six complete tables, including empty rows. Include setup
in the cost of these trials. For the final five pairs require four device
wins, a device median below 87.5% of the CPU median, and estimated savings
over 64 batches greater than the total device trial cost. Check again
after 64 uses. Repeated CPU wins extend that interval to 128 and then
256 calls. This is an experimental policy. It makes no promise about
timings on another machine or on a stream that soon ends.

The [Metal session](GroupedMetalSession.cs) reuses a pipeline and buffer
extents only for compatible submissions. An unavailable device disables
future trials on that runner. During comparison the complete CPU table is
already private and can be used after drain. An invalid completion or a
disagreement retires the runner. Cancellation ends the current call.
Only completed tables go to the output, in file order. No device choice
or timing becomes part of a Give module, plan or saved collection.

## Choosing a device for grouped bytes

[Orders.gv](../ArrayFusionChecks/Orders.gv) groups four-byte records by store.
[Assets.gv](../ArrayFusionChecks/Assets.gv) does the same amount of input
and output work and applies 12 monthly adjustments before grouping. It
retains 97% of each asset's value each month, rounding half up to whole
units after every adjustment. Both use ordinary functions and the same
proof rules. No source annotation chooses a processor.

From the checkout root, use a new temporary folder for the data and history.

```sh
work=$(mktemp -d)
src=Experiments/ArrayFusionChecks
python3 -c 'import sys; open(sys.argv[1],"wb").write(b"".join(bytes([i // 256, i % 256, 2, 5]) * 256 for i in range(1024)))' "$work/input"
./Experiments/MetalHost/device compare --bytes "$src/Assets.gv" "$work/input" > "$work/one"
./Experiments/MetalHost/device bench --bytes "$src/Assets.gv" "$work/input" > "$work/bench.json"
python3 - "$src/Assets.gv" "$work" <<'PYTHON'
from pathlib import Path
import os, subprocess, sys
src, folder = sys.argv[1], Path(sys.argv[2])
with (folder / "answers").open("wb") as out:
    subprocess.run(["./Experiments/MetalHost/device", "auto", "--bytes", src, *([folder / "input"] * 512)],
                   check=True, stdout=out, env=dict(os.environ, GIVE_PLACEMENT_CACHE=str(folder)))
assert (folder / "answers").read_bytes() == (folder / "one").read_bytes() * 512
PYTHON
```

The first two commands that run Give require a working Metal device. On
a CPU-only machine, use `cpu` in place of `compare` and skip `bench`.
The last command works in either case. It repeats one file to simulate
a stream. Real inputs can differ. Read the placement summary on stderr
and inspect the raw per-call timings in `bench.json`.

The [byte-loop policy](Loops.md#remembering-comparisons) starts on CPU.
It measures paired executions only if the remaining work might justify
device setup. Every probe checks all output bytes before recording timing.
A single input stays on CPU. The policy treats length as a hint, so a
change in key locality at constant size can take time to detect. An outage
allows a CPU retry of the current pure calculation. A mismatch or invalid
completion fails the command. Earlier completed records remain delivered.

For repeated inputs of one size the host reuses the queue, pipelines and
private storage. It replaces the input and clears the table and counters
before each command. Within each active SIMD group the lanes with the first
lane's key combine their contributions before issuing one atomic per field.
Every other lane updates its own key. The proof bounds all partial sums.
A zero-seeded minimum stays zero.

`setupUs` measures session creation and `firstUs` the first dispatch.
The `microseconds` object includes alternating CPU and Metal calls and a
separate `consecutive` series of back-to-back, fully drained Metal requests.
Compare host elapsed time, including staging and validation, to CPU time.
`consecutiveDevice` measures the command buffer interval. `consecutiveStaging`
covers shared-buffer copies and clearing. Neither includes all the waiting
and host work. The two request patterns can give different results.

This timing policy applies to `auto --bytes`. Published JIT and Native AOT
executables still use their CPU scheduler. The separate `auto --rows`
command tries an eligible device on its single typed invocation without
predicting its speed. No device choice enters the computational model.

## Reproduce

Use the .NET 10 SDK. On Apple silicon with the Xcode command line tools,
run from the checkout root.

```sh
dotnet build -c Release Experiments/MetalHost -p:GiveDeviceMode=compare
python3 -IB Experiments/MetalHost/grouped.py
python3 -IB Experiments/MetalHost/row_batches.py --large
python3 -IB Experiments/MetalHost/grouped_placement.py
dotnet fsi --nologo --quiet --lib:Experiments/MetalHost/bin/Release/net10.0 --exec Experiments/MetalHost/TypedGroups.fsx
```

For a CPU-only check use `-p:GiveDeviceMode=cpu` on the build and pass
`--cpu-only` to both Python checks. Skip the F# device script. The [portable suite](../ArrayChecks/README.md) also
injects device loss, cancellation, invalid totals and a plausible wrong
answer without needing any device.
