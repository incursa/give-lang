# Track two instruments at each site

[Gauges.gv](Gauges.gv) takes an array of samples. Each sample has two
instruments with the same `Pair` type. For each site, find the lowest
low and highest high on each instrument, including zero as the initial
reading. The result has four sites in order.

Run the checked calculation and the CPU implementation from the repository root.

```sh
g=examples/collections/gauges
device=./Experiments/MetalHost/device
"$device" checked --rows Gauges.Peaks "$g/Gauges.gv" "$g/frames.csv"
"$device" cpu --rows Gauges.Peaks "$g/Gauges.gv" "$g/frames.csv"
```

Both inputs in [frames.csv](frames.csv) select site 3. The low two bits
of `-1` and `3` are the same. The first three rows stay zero. The last row
keeps the two sides distinct.

```csv
peaks.left.low,peaks.left.high,peaks.right.low,peaks.right.high
0,0,0,0
0,0,0,0
0,0,0,0
-50,91,-121,11
```

Try changing the left high in the first row to `95`. Only
`peaks.left.high` should change. A header that exchanges left and right
is invalid even though both pairs have identical field names and types.

See [the order example](../orders/README.md#group-nested-receipts) for
a sum and maximum with a validated nested branch. These are checkout
experiments. [Grouped execution](../../../Experiments/MetalHost/Grouped.md)
describes the allowed reductions and when a prepared run is needed.
