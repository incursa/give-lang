# Local functions and immutable captures

[Sell three tickets](../../examples/learn/Tickets.gv). The first two still cost 12 each even after `price` changes to 15. The third costs 15.

```sh
./give test examples/learn/Tickets.gv
printf 3 | ./give run examples/learn/Tickets.gv -
```

Expect eight cases and `"39"`. In a copy, move `price = 15;` just above `var early`. The same three tickets now cost 45. Moving it back restores the original test results. Try passing `true` to `early`. `MS5108` points to the argument.

## What a local call can see

```gv
int main(int guests) {
    var price = 12;
    var early = (int count) => {
        if (count <= 0) { return 0; }
        return count * price;
    };
    price = 15;
    return early(guests);
}
```

A local declaration has typed parameters, an inferred result and either one expression or a [block](../DeveloperPreview/Language.md#blocks-and-assignment). Write `() => price` to take no arguments. The binding becomes callable after the declaration and ends at the closing brace. A nested function may call a visible earlier one. Self calls and forward references have no binding. The body has its own return target and loop targets.

A capture keeps the producer visible at the declaration. Its value is computed only when demanded, with the same obligations to run validators, finish ordered work and honor serial regions. A later assignment changes what future declarations will capture. Each visit to a loop has its own index and entering accumulator. An inner function may assign its own locals. Writing its captured `price` gives `GV2043`. Put the update in the surrounding block and use the function's result for the new value.

A function declared before a loop can read `order.rates.extra` from a record. A function declared inside a loop can use that same expression or take the record as an argument. The first use in a selected branch demands the field. An unselected price, an empty order or an unused call need not demand it. See [the loop controls](CaptureChecks.cs) for shared provider reads, strict receiver checks and ordered writes.

A named local function cannot cross a return, argument, field or host boundary. Invoke it in its scope. A separate [inline predicate](../LibraryProofChecks/README.md#how-the-library-supplies-the-law) can appear directly at an eligible generic array call. Its captures also see the previous values after a [writable call](../UpdateChecks/README.md). Returning `early` gives `GV2037`. Use a named provider for operations that take one. For borrowed data, bind `var piece = Retain(data[lo..hi]);` before capturing `piece`. `GV2038` rejects a borrowed parameter, capture or result even if there is no call. Member access follows the enclosing declaration's visibility. A local declaration grants no package export or host permission.

## Which reads run

[LocalFees.gv](LocalFees.gv) declares a read and an ordered write. [The executable checks](LambdaChecks.cs) count invocations, vary the provider, withhold permissions, cancel a request and submit concurrent requests. Each row below starts with a fresh provider returning 1 for its first read, 2 for the second. The zero case leaves even a failing provider untouched.

| Function | Input 10 | Reads at 10 | Reads at 0 |
| --- | ---: | ---: | ---: |
| `Shared` captures one outer `Fee()` for two calls | 22 | 1 | 0 |
| `Fresh` puts `Fee()` in the body called twice | 23 | 2 | 0 |
| `Explicit` passes a new `Fee()` at each call | 23 | 2 | 0 |
| `Own` uses each of two separate fees twice | 46 | 2 | 0 |

Compare the [named helper](Capture.gv) and [fold seed](FoldCapture.gv). Sharing follows the binding inside one invocation. A zero-visit loop can leave an outer captured rate dormant. The original fold still demands its seed. Within `Recorded` the outer writes surround both guarded local calls even though their return values are unused. In `Required` the selected call owes a serial read. The console fixture in [lambdas.py](lambdas.py) prints exactly two values before a break. An ordinary helper cannot acquire permission to print by nesting a lambda.

## Portable meaning and limits

The [binder](../../Compiler/DataCompiler.Lambda.cs) describes each local function with a private body and a list of producer references. A pure retained call passes those references alongside its explicit arguments. The existing call verifier checks every signature. The scalar path can expand calls. A call that needs a host effect is emitted inside its owner, preserving argument sharing, guard conditions, predecessor intervals and the resource order. The host still has to approve each effect. Ordinary retained helpers still require a pure contract.

Current call storage supports 32 arguments including hidden captures. A larger environment reports `GV2038`. A reachable host expansion that needs more than 256 activities in one body reports `GV2039`. These are implementation limits. An unused declaration is still checked, and a pure unused body can disappear without changing a single executable byte. The [archive](../DeveloperPreview/README.md) uses at least `give.bundle.v8` even then, so a rebuild knows which source rules to apply. Earlier source archives keep their own replay rules. `GV2046` rejects the old layout option for a new local function.

The existing model profiles suffice. A numeric ticket package uses private calls. `Find` uses [block operations](../ModelLanguage/Blocks.md) for a return through two loops. `Pick` uses an owned record and leaves its unselected division by zero dormant. The scripts below compare package bytes after both model conversions, run 106 inputs per fixture in each host mode and exercise the independent [JavaScript reader](lambdas.cjs).

```sh
dotnet run -c Release --project Experiments/ExpressionChecks
for project in Library RecordRunner RequestHost ModelLanguage/Tool
do
    dotnet build "Experiments/$project" -c Release
done
python3 -B Experiments/ExpressionChecks/lambdas.py
```

For the editor run `sh Experiments/Editor/build.sh` and `sh Experiments/Editor/tests/preview.sh` with desktop VS Code. The trial follows the price and parameter bindings, shows the inferred signature, repairs two invalid edits and runs the lesson.

Passing a function as a value, saving a closure past the current visit and sharing mutable cells remain design questions. An escaping function would need an explicit lifetime, ownership and effects contract. The [capture proposals](../LanguageBreadth/ExpressionDesign.md) cover the next cases.
