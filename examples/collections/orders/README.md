# Close the day's sales in Give

[Sales.gv](Sales.gv) takes an array of sale lines. It returns one daily
total for each of 16 stores. The store number is the zero-based position
in the result. The receipt number travels with the input and plays no part
in the calculation. Give owns the traversal, update and arithmetic.

```give
foreach (var sale in sales) {
    days = ReplaceAt(days, sale.store, Post(days[sale.store], sale));
}
```

## Run a batch

Use the development checkout with the .NET 10 SDK. From the repository root
run these commands. The CPU path works without Metal.

```sh
shop=examples/collections/orders
work=$(mktemp -d)
./Experiments/MetalHost/device explain --rows Sales.Close "$shop/Sales.gv"
./Experiments/MetalHost/device checked --rows Sales.Close "$shop/Sales.gv" "$shop/receipts.csv" > "$work/checked"
./Experiments/MetalHost/device cpu --rows Sales.Close "$shop/Sales.gv" "$shop/receipts.csv" > "$work/cpu"
cmp "$work/checked" "$work/cpu"
head -n 3 "$work/cpu"
```

```text
lines,units,amount,largest
0,0,0,0
2,5,9560,6570
```

Store 1 sold two items at 1,495 cents and three at 2,190 cents. The larger
line cost 6,570 cents and the two lines total 9,560 cents. Store 0 had no
sales. Store 8 sold one item at 460 cents.

On an Apple silicon Mac with the Xcode command line tools, compare the
complete output of a Metal dispatch with the grouped CPU calculation.
An unavailable GPU fails this command. Use `auto` to allow a CPU fallback.

```sh
./Experiments/MetalHost/device compare --rows Sales.Close "$shop/Sales.gv" "$shop/receipts.csv" > "$work/metal"
cmp "$work/checked" "$work/metal"
```

## Enter a return

Keep the original file and add a credit to a copy.

```sh
cp "$shop/receipts.csv" "$work/returns.csv"
printf '1,3704,-2,1495\n' >> "$work/returns.csv"
./Experiments/MetalHost/device auto --rows Sales.Close "$shop/Sales.gv" "$work/returns.csv" > "$work/refunded"
head -n 3 "$work/refunded"
```

Store 1 now reads `3,3,6570,6570`. The quantity range is `-2..3`.
Even if one group holds every sale or every refund, the total fits.
The [same-binding check](../../../Experiments/ArrayChecks/BatchBounds.cs)
runs the sales, the refund and new sales without recompiling.

Try a sale that just fits, a refund of one cent and another sale.

```sh
printf 'store,receipt,quantity,cents\n1,1,2147483647,1\n1,2,-1,1\n1,3,1,1\n' > "$work/limit.csv"
./Experiments/MetalHost/device cpu --rows Sales.Close "$shop/Sales.gv" "$work/limit.csv" > "$work/ordered"
head -n 3 "$work/ordered"
```

The answer is `3,2147483647,2147483647,2147483647`. Expect `path=prepared`
on stderr. Adding the two sales before applying the refund would overflow.
Swap the last two lines to make that failure observable in source order.

Try a line with store 16 to get `Bounds`, or a quantity of 2,147,483,647
and a price of 2 to get `Overflow`. The tool reports the failure without
printing a partial table.

## Check which store gets charged

Two stores can each sell an item for 2,147,483,647 cents. A single store
can't add both sales to its daily total. Try the first case.

```sh
printf 'store,receipt,quantity,cents\n1,11,1,2147483647\n2,12,1,2147483647\n' > "$work/large.csv"
./Experiments/MetalHost/device cpu --rows Sales.Close "$shop/Sales.gv" "$work/large.csv" > "$work/large"
head -n 4 "$work/large"
```

The report says `maxRowsPerKey=1`. Give checked every destination before
splitting up the calculation. Change the second sale's store to 1 and
rerun. The ordinary evaluator reports `Overflow`. Give can still decline
parallel work on a legal input. For example, if the largest quantity and
the largest price occur on different lines, their product might exceed
the range even though the two actual line totals fit.

## Use a library and inspect reuse

[Orders.gv](Orders.gv) reads a compact store ID, quantity and price from
the low 10, 5 and 8 bits of three fields. These masks are part of this
particular input format. They give the compiler static bounds. [Counter.gv](Counter.gv)
calls the library and returns its array directly. The examples below run
the same caller with editable and pinned dependencies.

```sh
./Experiments/MetalHost/device explain --rows Counter.Stores --source "$shop/Orders.gv" "$shop/Counter.gv"
./Experiments/MetalHost/device cpu --rows Counter.Stores --source "$shop/Orders.gv" "$shop/Counter.gv" "$shop/sample.csv" > "$work/source"
./give pack Orders "$shop/Orders.gv" > "$work/orders.json"
pin=$(shasum -a 256 "$work/orders.json" | cut -d' ' -f1)
./Experiments/MetalHost/device cpu --rows Counter.Stores --module "$work/orders.json" "$pin" "$shop/Counter.gv" "$shop/sample.csv" > "$work/pin"
cmp "$work/source" "$work/pin"
head -n 4 "$work/pin"
```

Store 1 has `2,5,28,18`. Store 2 has `1,1,7,7`. Find the single `Mul` in the
explanation. Its number appears in both the revenue sum and the peak
calculation. Moving the helper body into the loop preserves this shared
expression. Changing `prior.revenue + cost` to `prior.items + cost` makes
one update depend on a different field. That version gives 20 for store
1's final revenue and requires the original evaluation order.

## Group nested receipts

[Receipts.gv](Receipts.gv) puts the branch code inside a branch record
and the price code inside a price record. Both have a field named `code`.
Only `branch.code` determines which store receives the money. Price and
quantity live in separate parts of the input. The result keeps its own
nested records for volume and charges.

Try this from the checkout. The device command is an experimental host
for a verified calculation. These modes work without a GPU.

```sh
shop=examples/collections/orders
device=./Experiments/MetalHost/device
"$device" explain --rows Receipts.Group "$shop/Receipts.gv"
"$device" cpu --rows Receipts.Group "$shop/Receipts.gv" "$shop/branches.csv"
```

Read the first line as `volume.sales,volume.items,charges.cents,charges.largest`.
Row 0 holds four zeroes. Row 1 is `2,6,78,91` after a return and row 2 is
`2,7,560,360`. A branch with region zero fails its contract before the
host publishes any rows. The reduction needs only `branch.code`,
`quantity` and `price.cents`. The complete input still needs validation.

Pass the same values through the [register](Register.gv) with an exact dependency.

```sh
work=$(mktemp -d)
./give pack Receipts "$shop/Receipts.gv" > "$work/receipts.json"
pin=$(shasum -a 256 "$work/receipts.json" | cut -d' ' -f1)
"$device" checked --rows Register.Close --module "$work/receipts.json" "$pin" "$shop/Register.gv" "$shop/branches.csv"
```

The rows should agree. See [two instruments per site](../gauges/README.md)
for a different calculation using the same nested type twice.

## Process several files with one program

[Equipment.gv](Equipment.gv) applies a monthly adjustment twelve times to
each holding before totaling the results by site. It rounds to a whole
unit each month. The same adjustment applied once to the grand total
could give a different answer.

```sh
printf 'site,asset,quantity,price\n1,30,2,500\n' > "$work/jan.csv"
printf 'site,asset,quantity,price\n1,30,2,500\n1,41,1,20\n' > "$work/feb.csv"
./Experiments/MetalHost/device auto --rows Equipment.Close "$shop/Equipment.gv" --batches "$work/jan.csv" "$work/feb.csv" > "$work/books"
awk 'NR == 1 || NR == 3 || NR == 19' "$work/books"
```

The first site with equipment is site 1. Its two monthly reports read
`0,1,2,694,694` and `1,2,3,710,694`. The first column numbers the input
files starting at zero. Each file
produces a fresh table with 16 sites. A bad file stops the command and
leaves the earlier complete tables in the output.

These tiny batches stay on the CPU. With larger batches of the same size
and a similar distribution of site IDs, `auto` can compare CPU and GPU
results and use measured costs to decide where to run later batches.
Every file still has to pass its own checks. See [how the runner
chooses](../../../Experiments/MetalHost/Grouped.md#repeated-typed-batches).

## File and execution rules

Each file has an exact, case-sensitive header in Give field order and one
row of signed decimal `int` cells per line. Use ASCII, commas, LF or CRLF,
no quotes or spaces, at most 11 characters per number and 2,048 bytes per
line. A header alone is an empty collection. The current integer column
limit is 262,133 rows. Output includes every result row.

| Mode | Behavior |
| --- | --- |
| `checked` | Evaluate the original Give plan with full checks. |
| `prepared` | Use the ordinary prepared evaluator. |
| `cpu` | Use bounded CPU ranges and vector instructions when proved safe. Otherwise use prepared evaluation. |
| `auto` | Try Metal on one eligible file. With `--batches`, start on the CPU and measure repeated work. Use prepared evaluation when the calculation needs it. |
| `gpu` | Require a proved reduction and a working Metal device. |
| `compare` | Require a GPU and check every result cell against the CPU implementation before writing. |
| `explain` | Show the shared calculation or its input requirements. Omit the CSV path. |
| `msl` | Print Metal source for an unconditional proof. Omit the CSV path. |

These are checkout commands. The [implementation notes](../../../Experiments/MetalHost/Grouped.md)
explain which loops qualify. The [.NET component API](../../../Experiments/ArrayChecks/Components.md)
accepts typed inputs directly. CSV supports nested records of integers.
It uses the complete path of each leaf in declaration order.
