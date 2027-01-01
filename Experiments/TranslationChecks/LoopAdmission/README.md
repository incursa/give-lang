# Could a different queue make this work unnecessary?

[Allowance.gv](../../../examples/warehouse/Allowance.gv) spends one budget in local and remote order. The first remote visit asks for a delay tally. After picking, [RepairPolicy.gv](../../../examples/warehouse/RepairPolicy.gv) computes the minimum time required to run repairs. A scheduler that guesses from the outcome of one shift can start a calculation that some other shift would skip.

## Run the check

From the checkout root with .NET 10 and Python 3.10 or later, build the test executable once. The architecture checks already build it and run the quick set.

```sh
dotnet build Experiments/ScalarActivationChecks -c Release -m:1
python3 -IB Experiments/TranslationChecks/LoopAdmission/check.py
```

Use `--quick` for the 173 targeted jobs. The full run adds 512 deterministic jobs with short, varying queues, signed rates and extreme inputs. `--reference-only` runs just the Python model and identifies three examples that can expose unsafe decisions.

## What counts as safe

[The Python reference](check.py) spends in order with mathematical integers and checks each intermediate against the signed 32-bit range. It observes visits, attempted prices, the library sum, the result and the first failure. An unopened cursor has −1 visits. An empty but demanded queue has zero. An empty remote queue leaves delays unopened. A first item of zero still needs the cutoff.

For ten short shifts the reference also asks what would happen if **any unseen byte changed**. Each picking queue has two items, the delay tally has one byte and the safety cap is three. At a visit, every quantity above three skips the price. A zero does the same. A delay can admit zero through three positive quantities or cause checked subtraction to fail. Enumerate all 256 possible delay bytes and group them by these outcomes, then execute every combination of representative local, delay and remote inputs. This reduction preserves the demand and failure observations above. It makes no claim about identical instruction traces.

| Proposed decision | Required for every alternative | Counterexample to deciding from a successful run |
| --- | --- | --- |
| Start delays with local picks | The tally will be demanded for every local queue. | With 14 minutes, two picks of three units exhaust the budget exactly. The early return skips delays. |
| Start repairs with local picks and delays | Repairs will be demanded for every combination of the three queues. | With 38 minutes and an 11-minute minimum, empty work leaves time. Four picks of three units take 28 minutes and leave only ten. |
| Start repairs when local picks and delays finish | Holding those results fixed, repairs will be demanded for every remote queue. | After no local spending and zero delay, a 25-minute minimum fits until two remote picks of three units cost 14 minutes. |

Each example uses one setup minute and two minutes per unit. The checker changes just the recorded eligibility decision in three copies of real observations. It must reject each unsafe claim even though the answer and every demand count remain unchanged.

## Evidence boundary

The [test adapter](../../ScalarActivationChecks/PolicyOracle.cs) uses the existing linker to check editable and pinned plans for identical bytes. It reopens the plan, executes both declaration orders and reports the ordinary checked observations and those of the experimental scheduler at widths one, two and three. It checks the default proof-guided answer as well. Additional source variants change the allowance comparison, introduce a checked intermediate product or make an active repair divide by zero.

The finite check establishes these comparisons for this family of programs. It does not show that every safe overlap is discovered, that physical threads overlapped or that execution was faster. [Gated worker tests](../../ScalarActivationChecks/ThreeWorkerChecks.cs) check actual overlap separately. The [scheduling rules](../../MapExecution/LoopReuse.md#bounding-a-library-result) describe the supported proof shapes.
