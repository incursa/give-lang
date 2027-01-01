# Run one Give program on the CPU and GPU

This standalone experiment compares CPU and Metal execution. Only an explicit device experiment builds the Objective-C bridge. The Give compiler and packaged tools never select this path.

[Group a collection of typed sale lines](../../examples/collections/orders/README.md) with a shared calculation for revenue and maximum. The [grouped path](Grouped.md) also handles several aggregates over a fixed-stride byte input.

For parallel loops within an input, see [Split loops across GPU threads](Loops.md). For repeated byte inputs, [automatic placement](Loops.md#automatic-placement) compares the full CPU and Metal costs and [remembers completed comparisons](Loops.md#remembering-comparisons) across runs on this Mac. For independent image and signal loops in one program, see [Run independent fields together](Loops.md#run-independent-fields-together). The CSV examples below run a whole invocation on each thread.

For shared calculations and intermediate joins, see [Schedule a dependency graph](Loops.md#schedule-a-dependency-graph), [Keep intermediate results on Metal](Loops.md#keep-intermediate-results-on-metal) and [Group GPU operations](Loops.md#group-gpu-operations).

From the checkout root on an Apple silicon Mac with .NET 10 and the Xcode command line tools, run the existing [Restock](../NumericHost/examples/Restock.gv) example.

```sh
printf '6,4,1,10,3,1\n1,-1,0,17,0,0\n2,-1,0,10,0,1\n' |
  ./Experiments/MetalHost/device compare Experiments/NumericHost/examples/Restock.gv
```

The columns are days, closure day, holiday, opening stock, store count and approval. The output gives status and value in input order.

```text
0,130
0,17
2,0
```

The first order receives three deliveries. The second skips its only delivery on a holiday, so the zero store count is harmless. The third needs a delivery and fails with division by zero. Device name, completed dispatch count and comparison details go to stderr.

| Mode | Behavior |
|---|---|
| `cpu` | Run the generated CIL through the .NET JIT. |
| `gpu` | Require Metal. Fail if the device can't finish the batch. |
| `compare` | Run both, compare every status and result bit, and fail before output on a mismatch. |
| `auto` | CSV mode tries Metal first. Allow CPU fallback under the rules below. This policy makes no prediction about speed. |
| `msl` | Print generated Metal source for inspection. No input or device required. |

A simpler example uses a [function that multiplies by six](../../examples/learn/First.gv).

```sh
printf '2\n7\n' | ./Experiments/MetalHost/device gpu examples/learn/First.gv
printf '2\n7\n' | ./Experiments/MetalHost/device cpu examples/learn/First.gv
./Experiments/MetalHost/device msl examples/learn/First.gv
```

## Execution boundary

Give binds a single saved v3 source and its project once. Both targets consume the same verified numeric scalar plan. [NumericMetal](../Library/NumericMetal.cs) reuses the [numeric schedule](../Library/NumericTarget.cs), including demanded operands, checked exits, guards, loop state and bit operations. [Bridge.m](Bridge.m) sets up Metal and transports buffers. It contains no application rules.

Each logical GPU thread executes the whole entry for one row. Branches, calls lowered into the plan and dependent loop iterations keep their normal semantics. The independent rows supply parallelism. CSV mode excludes host effects, arbitrary object graphs and dynamic array inputs. Existing run, publish and offline commands are unchanged.

Use one to 65,536 ASCII rows, up to 2,048 bytes each before LF or CRLF, read through EOF. Each row contains up to 64 comma-separated numeric inputs in declared leaf order. Supply a blank row for a nullary entry. Use signed 64-bit decimal cells except for unsigned 64-bit fields. Malformed transport, wrong arity and an empty stream reject the batch. A well-formed cell outside the declared type is checked inside the program. The statuses match the [numeric host](../NumericHost/README.md) from 0 (success) through 5 (invalid value). Failures return zero payload.

## Fallback and publication

Only pure independent invocations on the same captured inputs are eligible. No output goes to the caller until the entire batch has been checked for valid statuses. Metal dispatches up to 4,096 rows at a time. A missing bridge, unsupported device, unavailable pipeline, table data over 16 KiB or failed dispatch allows `auto` to discard the private batch and run the CPU baseline once. Even if some GPU buffers were filled, no partial result is published. An observed invalid device record or comparison mismatch stops the command.

Metal has a device-specific limit of 65,536 generated loop visits per row, including nested visits. On an otherwise successful dispatch, only rows reaching the next visit switch to CIL. This resource guard is separate from application quotas. Ordinary Give failures are final. For example, this runs the middle row on the CPU while keeping the other two GPU results.

```sh
printf '65536\n65537\n1\n' | ./Experiments/MetalHost/device auto examples/learn/Savings.gv
```

Process interruption ends the command. A write failure after publication begins reports an error without resending any prefix. The CLI has no cooperative cancellation API or cross-process recovery. Automatic mode trusts a successful device response with a valid shape. Use comparison mode to catch an incorrect value that looks valid.

The [report test](check.py) visits two depots. It can select up to four
columns from the same daily totals. The fourth column needs a division.
A zero divisor is harmless when the caller only asks for the first three
columns. An empty report skips the daily loop. With all four columns,
32,763 days use exactly 65,536 visits. One more day moves that row to the
CPU. The emitted program has one loop for depots, one for days and one for
columns. Keeping the daily loop outside the column choices also reduces
the amount of shader code the device compiler needs to process.

## Packaging direction

Today the checkout emits CIL and Metal source in memory as requested. Metal compiles that source for the selected device. The prototype requires an Apple family 7 or newer GPU for execution and was tested on an M4 Pro. The compiler uses unsigned cells for wraparound, native 32-bit division for small magnitudes and exact integer division for larger ones. Full-width native divide and remainder expressions in two wide kernels initially failed at Metal pipeline creation on this Mac.

The [architecture recommendation](../../GIVE_ROADMAP.md#optional-gpu-execution) keeps an independently runnable CPU baseline for each host and optional GPU assets by API and capabilities. A future publisher can pair a CIL or Native AOT host with a GPU-independent Metal IR library. Metal can specialize that library on the user's device. A device-specific binary archive can reduce startup costs at the expense of space. See [Metal libraries](https://developer.apple.com/documentation/metal/metal-libraries) and [binary archives](https://developer.apple.com/documentation/metal/metal-binary-archives). Shipping, cache validation and measured placement for CSV inputs remain open.

## Verification

Run `python3 -IB Experiments/MetalHost/check.py` on the Mac. It requires a real device for the comparison suite. It checks 22 programs and 44,973 rows against the checked plan reader, CIL, Metal and separate integer expectations. The policy tests also use a relocated tool with no bridge and an isolated test double for partial failure, interruption and corrupt responses. The final reader closes a real pipe after the first visible row. These are correctness checks and provide no timing comparison.
