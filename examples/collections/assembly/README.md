# Price an assembly with shared parts

A kit contains a piece, a two-pack of that same piece and a 10-cent
label. At 12 cents per piece the kit costs 46 cents. Change the piece
price once to update both uses.

[Parts.gv](Parts.gv) stores each part once in a list called a bill.
A `PartId` identifies an earlier row, starting at one. A pair can
reference the same row twice. A pack has one reference and a count.

```give
public union Part {
    Piece(int cents);
    Pair(PartId left, PartId right);
    Pack(PartId item, int copies);
}
```

| Row | Part | Cost at 12 cents |
| --- | --- | --- |
| 1 | Piece | 12 |
| 2 | Two copies of 1 | 24 |
| 3 | Pair of 1 and 2 | 36 |
| 4 | Label | 10 |
| 5 | Pair of 3 and 4 | 46 |

[Assembly.gv](Assembly.gv) walks the rows in order. Its `switch`
computes one cost per part. Every reference reads a cost already in
the array. This layout is often called a *typed arena*. A shared child
has one identity within this bill and a single computed price. The
last row gives the total. An unreferenced earlier row still gets priced.

[Estimate.gv](Estimate.gv) passes the bill between the two libraries in
memory. There is no application-side driver or intermediate encoding.

## Use editable source

From the checkout with the .NET 10 SDK, inspect the public alternatives
and run the [eight cases](Estimate.gv.tests.json).

```sh
dir=examples/collections/assembly
./give inspect --component Parts.Sample "$dir/Parts.gv"
./give test --component Estimate.main --source "$dir/Parts.gv" --source "$dir/Assembly.gv" "$dir/Estimate.gv"
printf '"12"\n' | ./give run --component Estimate.main --source "$dir/Parts.gv" --source "$dir/Assembly.gv" "$dir/Estimate.gv" -
```

The inspector shows `Parts.PartId` for both sides of a pair. Expect
`"46"` for the price. The command-line data format quotes integers.

## Use two pinned libraries

```sh
work=$(mktemp -d)
./give pack Parts "$dir/Parts.gv" > "$work/parts.json"
parts=$(shasum -a 256 "$work/parts.json" | cut -d' ' -f1)
./give pack --module "$work/parts.json" "$parts" Assembly "$dir/Assembly.gv" > "$work/assembly.json"
assembly=$(shasum -a 256 "$work/assembly.json" | cut -d' ' -f1)
./give test --component Estimate.main --module "$work/assembly.json" "$assembly" --module "$work/parts.json" "$parts" "$dir/Estimate.gv"
```

Both checked and prepared execution should pass the same cases. The
pins describe code and public types. A change to the price formula in
`Parts` requires a fresh pin for `Assembly` as well.

## Reject a cycle and repair it

Copy the producer and replace the last row's left operand with a
reference to itself. Keep the original files and pins intact.

```sh
cp "$dir/Parts.gv.json" "$work/"
sed 's/PartId(3), PartId(4)/PartId(5), PartId(4)/' "$dir/Parts.gv" > "$work/Parts.gv"
printf '"12"\n' | ./give run --component Estimate.main --source "$work/Parts.gv" --source "$dir/Assembly.gv" "$dir/Estimate.gv" -
```

Expect `Contract`. Row 5 can use rows 1 through 4. The positive-number
validator on `PartId` rejects zero. The check in `Cost` rejects a
self-reference, a forward reference or a position past the end. A
reference to the same position in a different bill carries no proof of
origin. Keep references together with the bill they index.

```sh
cp "$dir/Parts.gv" "$work/"
printf '"12"\n' | ./give run --component Estimate.main --source "$work/Parts.gv" --source "$dir/Assembly.gv" --iteration-limit 5 "$dir/Estimate.gv" -
```

The corrected request returns `"46"` in five visits. Try four to see
a host quota refusal. A quota cannot satisfy an expected Give failure.

## What the checks cover

The [.NET checks](../../../Experiments/ArrayChecks/TypedAssembly.cs)
pass a detached bill directly between separately bound components.
They exercise a 4,096-row chain, shared references, malformed input,
arithmetic overflow, a cycle and a visit budget one below the required
count. Only fields of the selected alternative undergo input validation.

Use this representation for a finite graph you can construct with
children before their parents. The ordinary loop uses explicit storage
for its results and keeps the call stack bounded. Recursive types and
recursive functions remain separate language work.
