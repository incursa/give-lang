# When should the scanner stop?

[Batch.gv](Batch.gv) is an ordinary Give program. A scanner sends a sequence of quantities and a pack size. A zero quantity skips the current line, 255 ends the order, and 254 indicates a damaged tag. A priced line costs its quantity times the integer rate `120 / packSize`. The exercise asks two separate questions.

1. Does reaching the end of the order stop the input?
2. Does entering a loop force a captured value, even when the loop never uses it?

## Try it today

```sh
./give test Experiments/ExpressionChecks/Batch.gv
./give test Experiments/ExpressionChecks/Scan.gv
dotnet run -c Release --project Experiments/ExpressionChecks
```

The fourth [saved order](Batch.gv.tests.json) contains bytes 0, 2, 0, 3, 255, 254 and a pack size of 4. The answer is 150. Change the final two bytes to 254, 255 and the damaged tag should fail validation. In the JSON request, replace `AAIAA//+` with `AAIAA/7/`.

The [ordinary loop](Scan.gv) now runs this example with the price expression inside the update. The next exercise names that expression using a lambda. It uses the same Order record. Assume an immutable capture of the outer binding and an accumulator local to the loop.

```csharp
int main(Order order) {
    var rate = 120 / order.packSize;
    var price = (int quantity) => quantity * rate;
    var total = 0;
    foreach (var quantity in order.quantities) {
        if (quantity == 0) { continue; }
        if (quantity == 255) { break; }
        total = total + Require(quantity != 254, price(quantity));
    }
    return total;
}

record Order {
    bytes quantities;
    int packSize;
}
```

## Observations the language should preserve

- Capture the rate once for the invocation. No division for an empty order, an order containing only skips, a leading stop, or a damaged first tag. A zero pack size fails at the first priced line. The value zero is a legitimate cached rate when a pack has more than 120 units.
- A damaged tag is a prerequisite failure. Keep that order explicit if the rate computation can also fail. A future parallel lowering must preserve the same observable fault. The explicit Require around the call gates pricing on validation, including the first demand for the rate.
- The current program emulates a lazy capture with a value and a separate ready bit. Its receipt also remembers that the order is closed. Those fields are bookkeeping the source author should be able to omit. The [strict seed counterexample](FoldCapture.gv) explains why moving the division directly into the fold seed changes the result.
- Once a stop occurs, the current fold still invokes its step on the remaining bytes. The closed flag prevents further validation and pricing. A real `break` should stop requesting elements and release a cursor on every exit. Buffering may already have read additional bytes. This example uses an in-memory input and makes no claims about physical reads, cancellation, disposal or escaping closures.

[BatchChecks.cs](BatchChecks.cs) compares a direct loop to checked and guided execution of the saved model. It examines the actual step indices and division attempts in a separate trace. Across all 468 orders of length zero to three over five tags and three pack sizes, both evaluators agree with the loop. In 125 orders the fold still enters a later step after the loop would have stopped. The `foreach` version has zero extra visits. [The loop checks](LoopChecks.cs) cover cancellation, host quotas and completion. [The model guide](../ModelLanguage/Loops.md) describes the boundary between an in-memory visit and a physical read.
