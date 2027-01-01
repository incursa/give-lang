# Let Give find the stable rate in a loop

A day costs 30 for 3 rides. Given quantities 0, 2 and 4, the cashier should
skip the first item, charge 20 and then 40. Can Give divide just once without
being told which inputs stay fixed?

For the full exercise, [compare avoided work, waits and CPU overlap](#compare-three-kinds-of-progress),
[move the rate above both loops](#move-the-rate-above-both-loops),
[skip a charge or end a shift](#skip-a-charge-or-end-a-shift),
[stop at a running subtotal](#stop-at-a-running-subtotal),
[enforce a budget per shift](#enforce-a-hard-budget-per-shift),
[share one budget in order](#share-a-single-budget-in-spending-order),
[try a larger budget](#can-a-large-shared-budget-let-both-shifts-run-together),
[filter quantities before pricing](#filter-quantities-before-pricing),
[change the cutoff at runtime](#change-the-cutoff-without-recompiling),
[try warehouse picks](#try-an-eight-hour-warehouse-shift),
[combine safety and equipment limits](#which-limit-applies-to-each-queue),
[name the limits](#name-the-limits-and-call-a-helper) or
[insert other work](#put-other-work-between-the-loops).

Open [Day.gv](Day.gv) and [Tariff.gv](Tariff.gv). The loop calls the ordinary
library function `Fare(day.cost, day.rides, quantity)`. Both tariff fields
arrive at runtime. A zero quantity skips a visit's charge and 255 ends the
loop. The host passes one record. There is no fixed-field list.

## See the work

From the development checkout with the .NET 10 SDK, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --fare-loop
```

The exercise compiles the caller with the library from source and again
with its verified pin, compares the saved plans and reopens the pinned one.
Read each line as one observation of one operation. For the first input
the division and multiplication rows describe the following work.

| Operation | Eligible | Visits | Baseline executions | Actual executions | Reuses | Skips |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| `cost / rides` | yes | 3 | 2 | 1 | 1 | 1 |
| `rate * quantity` | no | 3 | 2 | 2 | 0 | 1 |

`baseline` runs the same demanded work with reuse disabled. `executed`
counts actual primitive attempts, including faults. `hits` counts successful
lookups. `skipped` counts entered visits that never reached that operation,
including a failing prerequisite. Items beyond a break or failure have no
visit. The test compares checked and proof-guided evaluations and prints
the checked counts. A normal trace still shows each demanded value, even
when the evaluator reused it.

Try reading these rows together.

* **all skipped** and **zero on demand** both use 30/0. Empty and skipped
  trips return 0. The first positive quantity reaches `DivisionByZero`.
  **retry after fault** catches two failed divisions and returns 14.
* **changed** uses 30/2 with quantities 2 and 4 and returns 90. **fresh
  again** computes 30/3 anew and returns 20 for quantity 2.
* **varying divisor** divides by the quantity itself. Even two consecutive
  twos do their own divisions. **changing state** includes the running total
  in the divisor. **adjusted cost** and **adjusted rate** reuse both a stable
  addition and its downstream division.
* **count alone** visits 2, 0, 4 with a zero divisor and returns the number
  of positive trips. All three visits leave the charge dormant. **projected
  total** selects the other field with 30/3 and reuses the rate. **invariant
  test** reuses a Boolean guard twice while keeping every charge dormant.
* **panel area** uses a counted loop and a different calculation. Give
  multiplies width by height once in three visits, then adds the changing
  index on each visit. The sum is 63.

The final matrix compares the checked and proof-guided saved program with
independent checked integer arithmetic. It tests five costs (including both
signed extremes), five divisors (including zero and −1) and 64 sequences
of three bytes. Of the 1,600 results, **132 change** if the evaluator
divides before entering the loop. Six tariff pairs fault on division and
22 sequences never ask for a charge. This is a concrete counterexample to
moving every stable expression to loop entry.

## Run the saved program yourself

These commands use a temporary directory in a subshell. `AAIE` is the
base64 encoding of the three quantity bytes 0, 2 and 4.

```sh
(
  set -eu
  work=$(mktemp -d)
  trap 'rm -f "$work/transit.json" "$work/day.json"; rmdir "$work"' EXIT
  ./give pack Transit examples/fares/Tariff.gv > "$work/transit.json"
  pin=$(shasum -a 256 "$work/transit.json" | cut -d' ' -f1)
  ./give link "$work/transit.json" "$pin" examples/fares/Day.gv > "$work/day.json"
  printf '%s\n' '{"type":"Day","fields":{"cost":"30","rides":"3","quantities":"AAIE"}}' |
    ./give run-plan "$work/day.json" -
)
```

Expect `"60"`. Replace the rides field with `"2"` to get `"90"`. Each run
has a fresh cursor. For reuse across **separate requests**, see the
[explicit binding exercise](README.md).

## Compare three kinds of progress

From the checkout root, run both commands with the .NET 10 SDK.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
dotnet run --project Experiments/WorkerChecks -c Release
```

The first command includes the day exercise above and opts into an
experimental checked scheduler for a second ordinary Give program.
The second command uses the existing two-bin order and shelf checks.
Look for these three independent observations.

| Question | Where to look | What happened |
| --- | --- | --- |
| Did Give avoid arithmetic? | `editable` and `pinned` in the day table | One skip, one division, one reuse and two multiplications. A single evaluator sufficed. |
| Could one worker progress during a wait? | `2 pending reads during map: peak 1` | Two supplier quotes stayed pending while one worker finished shelf totals 2794 and 6858. The second supplier could reply first. |
| Did Give discover CPU work that could overlap? | `One saved program` in the first command | Two separate loops in one request reached their second visits on different managed threads. The final addition waited for both. |

### One input, two subtotals

Open [Shifts.gv](Shifts.gv). The caller supplies one record containing
a tariff and two byte sequences. Every byte is a quantity here, including
255. There are no skip markers in this second example. The program charges
morning trips 2 and 4 and evening trips 3 and 5 at 30/3. Its last line
adds 60 and 80.

The two loops call the same [library](Tariff.gv). Give follows the cost
and rides arguments back to the same fields and recognizes the ordered
division in both loops. No annotation tells it to share. In the ordinary
checked run each loop computes its own rate once. In the experiment the
first loop that needs the rate computes it for both.

```text
ordinary checked: 2 divisions, 2 local hits -> 140
source: limit 1, peak 1, closed [0,1], Div 1 by loop 0, 1 sibling hit, 2 local hits -> 140
morning first: limit 2, peak 2, closed [1,0], Div 1 by loop 0, 1 sibling hit, 2 local hits -> 140
evening first: limit 2, peak 2, closed [1,0], Div 1 by loop 1, 1 sibling hit, 2 local hits -> 140
```

That accounts for all **four demands**. One trip executes the division.
The first trip in the other loop receives the shared rate (one sibling
hit). Each loop then serves its second trip locally (two local hits).
All four quantity multiplications still run. A new request starts fresh.
Look for 210 when the tariff changes to 30/2.

Loop 0 is morning and loop 1 is evening. Source and pinned forms have
identical saved plans. The host chooses a ceiling of one or two workers
including the caller. The test controls which loop gets the first charge,
holds each at its second visit until both arrive, then lets evening close
first. The scheduler itself never waits for both to start. The `pin` row
can report either loop as the first to divide. Another 108 cases run without
these gates. Overlap on separate threads establishes neither simultaneous
physical core use nor a speedup.

### Move the rate above both loops

Compare [NamedShifts.gv](NamedShifts.gv) with [Shifts.gv](Shifts.gv).
The new caller keeps the same input and import. It spells out the arithmetic
once and uses the result in each loop.

```give
var rate = day.cost / day.rides;
var early = 0;
foreach (var quantity in day.morning) {
    early = early + rate * quantity;
}
var late = 0;
foreach (var quantity in day.evening) {
    late = late + rate * quantity;
}
return early + late;
```

From the checkout root, run the comparison and look for **One rate above both loops**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

```text
named source: limit 1, peak 1, closed [0,1], parent Div 1 by loop 0, 1 sibling hit, 2 local hits -> 140
named morning first: limit 2, peak 2, closed [1,0], parent Div 1 by loop 0, 1 sibling hit, 2 local hits -> 140
named evening first: limit 2, peak 2, closed [1,0], parent Div 1 by loop 1, 1 sibling hit, 2 local hits -> 140
```

`parent Div` is the division in `main`. The ordinary checked evaluator
already computes this local once. Give can now also run both loops in
parallel in the experiment. It finds a shared input to the loops and
checks whether one subtotal could prevent the other from being needed.
Neither subtotal depends on the other. The first trip to use `rate`
does the division. The two workers can arrive in either order.

Try following what asks for the rate in these cases from the same run.

| Case | Result | Why |
| --- | --- | --- |
| `undemanded local` | 0 | Two empty lists leave 30/0 unevaluated. |
| `morning only` / `evening only` | 60 / 80 | A single nonempty list uses the rate. |
| `evening fault` | DivisionByZero | Morning is empty. The first evening trip needs 30/0. |
| `demanded seed` | DivisionByZero | Starting the morning total at `rate` needs it even for an empty list. |
| `serial initializer` | DivisionByZero | Explicit serial order requires the initializer before the loops. |
| `named fresh` | 210 | A new request computes 30/2 once. |

### Skip a charge or end a shift

Open [ConditionalShifts.gv](ConditionalShifts.gv). Keep the rate above
both loops and put these two tests at the start of each loop body.

```give
if (quantity == 255) { break; }
if (quantity == 0) { continue; }
```

[ConditionalFares.gv](ConditionalFares.gv) uses the same rules and calls
[the library](Tariff.gv) in each loop instead. Both programs use ordinary
Give syntax. From the checkout root with .NET 10, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Find **Conditional trips** in the output. At 30/3 each charged unit costs 10.

| Shift | Quantities in order | What the loop does | Subtotal |
| --- | --- | --- | ---: |
| Morning | 0, 2, 4, 255, 9 | Skip, charge 20, charge 40, stop before 9 | 60 |
| Evening | 0, 3, 5, 255, 7 | Skip, charge 30, charge 50, stop before 7 | 80 |

```text
mixed named: limit 1, peak 1, closed [0,1], parent Div 1 by loop 0, 1 sibling hit, 2 local hits -> 140
mixed named: limit 2, peak 2, closed [1,0], parent Div 1 by loop 1, 1 sibling hit, 2 local hits -> 140
    visited 8 including both breaks, 4 charges, 4 omitted, 2 unvisited
```

- **Skip.** Each zero and each 255 is a visit that omits the charge.
  Neither loop visits the item after its break. In the `unvisited right fault`
  variant, charging quantity 7 would divide by zero. The loop stops in time.
- **Reuse.** Four charges run four multiplications. The first charge divides,
  the other loop takes that result once, then each loop reuses it locally.
  The `mixed Fare` rows show the same counts with the two library calls.
- **Overlap.** The two-worker checks hold both loops at their third visit,
  after each has skipped an item and charged one trip. They verify distinct
  managed threads and test both orders of first demand. Only the test waits
  for that rendezvous. These counts make no prediction about speed.

Also look for `inline 30/0`. When Give cannot prove the morning shift will
finish successfully, it runs sequentially. If both shifts skip or stop
before charging, the division count stays zero. Let one evening trip
through and the first attempt fails with `DivisionByZero`. Changing the
tests to skip quantities below 2 and stop at 200 or above also allows
overlap on the `ranges` inputs.

### Stop at a running subtotal

[LimitedShifts.gv](LimitedShifts.gv) shares a named rate across the two
shifts. [LimitedFares.gv](LimitedFares.gv) calls the tariff library in
each shift. Both take one extra integer, `day.spendingLimit`. Look at
the order of the tests in the morning loop.

```give
foreach (var quantity in day.morning) {
    if (early >= day.spendingLimit) { break; }
    if (quantity == 255) { break; }
    if (quantity == 0) { continue; }
    early = early + rate * quantity;
}
```

Each shift tests **its own subtotal before charging**. The trip that
reaches or crosses the limit is charged in full. If there is another
item, the loop visits it, checks the subtotal and breaks. The remaining
items stay unvisited. A zero limit stops at the first item, even with
a tariff of 30/0.

From the checkout root with .NET 10, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Find **Pre-charge limit per shift**. At 30/3 and a limit of 50 the two
shifts make different decisions.

| Shift | Quantities | Running subtotal after each charge | Stops on | Untouched | Result |
| --- | --- | --- | --- | --- | ---: |
| Morning | 0, 3, 0, 3, 8, 7 | 30 → 60 | 8 | 7 | 60 |
| Evening | 0, 2, 3, 9, 8, 7 | 20 → 50 | 9 | 8, 7 | 50 |

```text
limited named: limit 1, peak 1, closed [0,1], parent Div 1 by loop 0, 1 sibling hit, 2 local hits -> 110
limited named: limit 2, peak 2, closed [1,0], parent Div 1 by loop 1, 1 sibling hit, 2 local hits -> 110
    limit 50, morning 60, evening 50, 9 visits, 4 charges, 5 omitted, 3 unvisited
```

- **Skip.** Three zeros and two stopping visits omit five charges. The
  subtotal comparison runs on every visit. The `strict limit` control
  changes the test to `day.spendingLimit < late` and its morning equivalent.
  Evening now charges 9 at exactly 50, bringing the combined result to 200.
- **Reuse.** Four trips share one successful division. The `limited Fare`
  rows show this also works through the two library calls.
- **Overlap.** In the two-worker test both loops reach visit three on
  different managed threads. Morning waits there until evening closes,
  then makes its second charge. The test exercises both orders of first
  demand. The scheduler has no such wait.

A spending limit cannot guarantee safe arithmetic. The `unvisited overflow`
and `required crossing overflow` cases use a rate of 8,000,000, morning
`[1]` and evening `[254, 1, 20]`. With a limit of 1, evening breaks on
its second visit and the day totals 2,040,000,000. Raise the limit to
2,147,483,647 and the third evening charge overflows the subtotal.
Give keeps the checked addition.

### Enforce a hard budget per shift

Compare [BudgetShifts.gv](BudgetShifts.gv) with [LimitedShifts.gv](LimitedShifts.gv)
above. Each shift has its own allowance of 50. With a hard budget, the
morning loop prices the proposed trip and checks that it fits before
changing the subtotal.

```give
foreach (var quantity in day.morning) {
    if (early >= day.spendingLimit) { break; }
    if (quantity == 255) { break; }
    if (quantity == 0) { continue; }
    var charge = rate * quantity;
    if (charge > day.spendingLimit - early) { break; }
    early = early + charge;
}
```

The strict `>` accepts an exact fit. If a price exceeds the remaining
allowance, the shift ends immediately, even if a later trip would fit.
[BudgetFares.gv](BudgetFares.gv) uses the same rule with
`var charge = Fare(day.cost, day.rides, quantity);` inside each loop.

From the checkout root with .NET 10, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Find **Hard budget per shift**. The inputs are unchanged from the
running-subtotal example. At 30/3, each unit costs 10.

| Shift | Visited quantities | Decision | Unvisited | Accepted total |
| --- | --- | --- | --- | ---: |
| Morning | 0, 3, 0, 3 | Skip both zeros. Accept 30, then reject 30 because only 20 remains. | 8, 7 | 30 |
| Evening | 0, 2, 3, 9 | Skip zero. Accept 20 and 30. At 9 the budget is exhausted, so skip pricing and stop. | 8, 7 | 50 |

```text
budget named: limit 1, peak 1, closed [0,1], parent Div 1 by loop 0, 1 sibling hit, 2 local hits -> 80
budget named: limit 2, peak 2, closed [1,0], parent Div 1 by loop 1, 1 sibling hit, 2 local hits -> 80
    budget 50, morning 30, evening 50, 8 visits, 4 priced, 3 accepted, 1 rejected, 4 unpriced, 4 unvisited
```

The threshold version returns 110. The hard budget returns **80**.
Four trips need a price, so four multiplications run. Three accepted
prices reach a subtotal addition. Each addition uses the price already
computed for that trip. The four prices share one division in both
the named and library examples. At two workers the tests hold morning
at visit three while evening finishes, then let morning decide its own
last trip. Both orders of first demand work. In the output, `limit`
is the worker ceiling and `budget` is the allowance.

**Why subtract first?** At a rate of 8,000,000 and a budget of
2,100,000,000, evening quantities 254 and 1 cost 2,040,000,000 together.
The next price of 160,000,000 exceeds the remaining 60,000,000. Adding
it to test affordability would overflow. The loop rejects it safely,
stops before a later quantity of 1 and leaves the day total at
2,048,000,000 including morning.

Checked arithmetic still applies. Pricing 254 at 10,000,000 overflows
when the trip reaches pricing. An exhausted budget skips that work.
For a negative rate, subtracting a negative subtotal from a large limit
can itself overflow. See [how the scheduler handles that case](../../Experiments/MapExecution/LoopReuse.md#checked-differences-in-a-comparison).

### Share a single budget in spending order

Run the same inputs with **one allowance of 50 for the day**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Look for **One shared budget, morning has priority**.
[SharedShifts.gv](SharedShifts.gv) declares `var spent = 0;` once. Each
accepted charge updates that same variable. An unaffordable charge breaks
just its own loop. Between the loops this line can skip evening entirely.

```give
if (spent >= day.spendingLimit) { return spent; }
```

| Shift | Input | What happens at 30/3 | Left to spend |
| --- | --- | --- | ---: |
| Morning | 0, 3, 0, 3, 8, 7 | Skip zeros. Accept 30. Reject the next 30 and stop before 8. | 20 |
| Evening | 0, 2, 3, 9, 8, 7 | Skip zero. Accept 20. Visit 3 and stop on exhaustion before pricing it. | 0 |

Seven visits produce three prices and two additions. Five items go
unvisited. If morning spends exactly 50, evening never opens. A fault
during morning pricing also prevents evening from starting.

**Why only one lane?** Evening needs morning's final balance, even to
decide whether to start. At the same rate and allowance, try morning
`[3, 3, 1]` and evening `[4, 2]`. Only the first 30 fits before both
shifts stop. Swapping the lists gives 40 instead. Giving each shift its
own 50 in the earlier example lets them overlap and returns 80. Here a
two-worker ceiling still leaves the spending decisions on one worker.

**What can be shared?** In [SharedShifts.gv](SharedShifts.gv), the
ordinary evaluator computes the named rate on first use and supplies it
twice more. [SharedFares.gv](SharedFares.gv) calls the library inside
each loop. Ordinary execution divides once per shift that needs pricing.
The opt-in evaluator recognizes the same inputs through the guarded
evening call and reuses morning's result on demand.

```text
SharedFares.gv, ceiling 2, loop #20 starts from loop #8, one lane, morning 30, evening 20, total 50
  7 visits, 3 priced, 2 accepted, 1 rejected, 4 unpriced, 5 unvisited, divisions 2 ordinary -> 1, 2 hits (1 across steps)
```

The two hits are the rejected morning proposal and the accepted evening
proposal. They reuse only the rate. Each quantity still needs its own
price and budget check. With no price requested, even a divisor of zero
stays dormant in these two examples. See the [state dependency checks](../../Experiments/MapExecution/LoopReuse.md#one-balance-carried-between-loops).

### Can a large shared budget let both shifts run together?

Keep [SharedShifts.gv](SharedShifts.gv) or [SharedFares.gv](SharedFares.gv)
unchanged. Run the comparison from the checkout with .NET 10.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Find **One shared budget** and compare the lines marked **roomy** with
the ordered case. Only the allowance changes. Morning still has
`[0, 3, 0, 3, 8, 7]` and evening has `[0, 2, 3, 9, 8, 7]`.

| Daily budget | Worker ceiling | Observed work | Total |
| ---: | ---: | --- | ---: |
| 50 | 2 | Morning decides how much evening can spend. Seven trips visited, three priced. | 50 |
| 30,600 | 2 | Give keeps morning first. The bound still permits exhaustion. | 500 |
| 30,601 | 1 | Morning spends 210, then evening spends 290 more. | 500 |
| 30,601 | 2 | Both shifts overlap. All 12 trips visited, three zeros skipped, nine charges accepted. | 500 |
| 100,000 | 2 | The earlier large-budget case still overlaps. | 500 |

**How can Give use the divisor without dividing early?** The scheduler
knows each quantity is a byte and the saved expression uses cost divided
by rides. Even allowing 255 at all 12 positions gives an upper bound
of `12 × 255 × 30 / 3` for the magnitude of any running total. Give
keeps the numerator 91,800 and denominator 3 separate. It checks the
bound by multiplication, without scanning trips or computing the rate.

- At 30,600, the available room below exhaustion is 30,599.
  Multiplying by 3 gives 91,797. Give cannot rule out an early stop.
- At 30,601, the room is 30,600. Multiplying by 3 gives 91,800.
  Even the largest allowed prefix stays below the budget.

Give also reserves enough room to subtract a negative balance without
overflow. When both checks pass, each shift can start at zero. Give
adds the two changes after both loops finish. The loops still decide
where to skip a zero or stop at 255.

```text
roomy Fare, budget 30600, ceiling 2, ordered, one division -> 500
roomy Fare, budget 30601, ceiling 1, ordered, one division -> 500
roomy Fare: limit 2, peak 2, closed [1,0] -> 500
    bound 91800 / 3 < 30601, 12 visits, 9 prices accepted, one division by loop 1, 1 sibling hit, 7 local hits
```

Here `limit 2` is the worker ceiling. The check holds both workers at
visit three on distinct threads. Evening finishes first in this run.
Either loop can compute the first rate. The other reuses it once, then
both use their local copies. A separate case skips all prices and
performs zero divisions.

Changing just the divisor to 2 raises the bound to 45,900. With a
30,601 budget the scheduler goes back to spending in order, even though
the actual total is only 750. A zero or uncertain divisor, an unrecognized
use of the balance or a host visit quota also keeps execution ordered.
A division by zero fails only if a trip actually needs pricing.
See the [proof for the checked experiment](../../Experiments/MapExecution/LoopReuse.md#when-a-carried-balance-can-be-removed).
Actual overlap also needs an available helper.

### Filter quantities before pricing

Open [FilteredShifts.gv](FilteredShifts.gv) for the named rate or
[FilteredFares.gv](FilteredFares.gv) for the library call. Both shifts
now skip quantities over five. The order of the checks matters.

```give
if (spent >= day.spendingLimit) { break; }
if (quantity == 255) { break; }
if (quantity > 5) { continue; }
if (quantity == 0) { continue; }
var charge = Fare(day.cost, day.rides, quantity);
```

The stop marker still ends the shift. If the filter ran first, it would
skip 255 and let later trips through. The filter also changes the fare
policy. Both regular checked execution and the experiment now return
**110** for these lists with a budget of 601.

| Shift | Quantities visited | Quantities priced | Accepted total |
| --- | --- | --- | ---: |
| Morning | 0, 3, 0, 3, 8, 7 | 3, 3 | 60 |
| Evening | 0, 2, 3, 9, 8, 7 | 2, 3 | 50 |

Run the comparison from the checkout with .NET 10 and find **One shared
budget with a guarded quantity**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

```text
filtered Fare, budget 600, ceiling 2, ordered -> 110
filtered Fare, budget 601, ceiling 1, ordered -> 110
filtered Fare, budget 601: limit 2, peak 2, closed [1,0] -> 110
    bound 1800 / 3, morning 60, evening 50, 12 visits, 4 prices, one division by loop 1, 1 sibling hit, 2 local hits
```

**Why 601?** The multiplication can only run when the quantity is at
most five. Give still allows all 12 positions to reach pricing. The
bound falls from `12 × 255 × 30 / 3` to `12 × 5 × 30 / 3`. At 600 the
proof still allows exhaustion. At 601, Give can establish
`1,800 <= 3 × (601 - 1)` without reading ahead or calculating the rate.
The signed overflow check also passes. The two-worker control holds
both loops at visit three on different threads. Either loop can perform
the single division. With every price skipped, the division stays dormant.

**Try changing the rule.** If only evening allows up to seven, the bound
becomes `(6 × 5 + 6 × 7) × 30 / 3`. The first qualifying budget rises
to 721. Remove the filter from one shift and it rises to 15,601. These
are conservative thresholds for these lengths and tariff. A calculation
needed before a filter still has to handle a full byte. See the
[guard checks](../../Experiments/MapExecution/LoopReuse.md#quantity-bounds-at-guarded-uses)
for the earlier overflow case.

### Change the cutoff without recompiling

Open [RuntimeShifts.gv](RuntimeShifts.gv) for the named rate or
[RuntimeFares.gv](RuntimeFares.gv) for the library call. The input now
has an extra signed integer field. Both loops keep the marker check
before the new rule.

```give
if (quantity == 255) { break; }
if (quantity > day.maxQuantity) { continue; }
```

From the checkout root with .NET 10, run the following and look for
**runtime Fare mixed**, **runtime Fare sixes** and **Warehouse picks**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Each version is linked from source and from a verified module. The
exercise checks that the saved plans match, then reopens the pinned
plan once. Only the request changes between rows. The worker ceiling
stays at two.

| maxQuantity | Budget | Upper bound before budget checks | Execution | Mixed lists | Twelve sixes |
| ---: | ---: | ---: | --- | ---: | ---: |
| 5 | 601 | 600 | Overlap | 110 | 0 |
| 6 | 601 | 720 | Morning first | 110 | 600 |
| 5 | 601 | 600 | Overlap | 110 | 0 |
| 6 | 721 | 720 | Overlap | 110 | 720 |

The mixed lists above contain no six. The result stays 110, with four
prices and one division. Give makes the decision from the two lengths,
the guarded comparison and this call's input fields. It never looks
ahead to discover which bytes the lists actually contain.

Six copies of 6 per shift make the distinction visible. At cap 5
there are no prices and no division. At cap 6 with 601 to spend, the
morning accepts six charges of 60. Evening accepts four, rejects the
next one and stops with 1 left. Reusing the previous decision would let
both shifts accept everything and spend 720. With 721 available, that
same 720 is safe. One worker always keeps these shifts in order.

`peak 2` comes from a test that holds both loops inside real visits on
distinct managed threads. The test tries both arrival orders. Normal
`./give run-plan` remains sequential. The [proof notes](../../Experiments/MapExecution/LoopReuse.md#runtime-cutoffs)
describe when a cutoff is known and when Give keeps the original order.

### Try an eight-hour warehouse shift

[Queues.gv](../warehouse/Queues.gv) gives local picks priority over
remote picks. Each queue has its own size limit. Zero and oversize
entries are skipped. The first eligible pick that cannot fit ends that
queue. [Handling.gv](../warehouse/Handling.gv) charges setup time once
per pick, plus time per unit. Here 255 is a possible order size.

For a 480-minute shift, use 1 minute of setup and 2 per unit. The
local queue contains `[4,5,5,4]` eight times. Remote has 24 threes
and allows up to 3 units per pick. The same command tests these
requests against one reopened warehouse plan.

| Local cap | Minutes available | Proven bound | Execution | Accepted picks | Minutes used |
| ---: | ---: | ---: | --- | ---: | ---: |
| 4 | 480 | 456 | Overlap | 40 | 312 |
| 5 | 480 | 520 | Local first | 54 | 474 |
| 5 | 521 | 520 | Overlap | 56 | 488 |
| 4 | 480 | 456 | Overlap | 40 | 312 |

At cap 4 the proof allows all 32 local entries to take 9 minutes and
all 24 remote entries to take 7. That gives `32 × 9 + 24 × 7 = 456`.
Only 16 local picks actually qualify. With cap 5, local consumes 320
minutes, leaving room for 22 remote picks in eight hours. The next
would bring the total to 481. Processing the queues independently
would overspend by 8 minutes.

The [warehouse checks](../../Experiments/ScalarActivationChecks/WarehouseChecks.cs)
also change the time per unit and remote cap independently. Try the
case with 10,000,000 per unit. With a local cap of 4, the 255-unit
pick is skipped and the remote pick finishes. Raising the local cap
to 255 makes the multiplication fail with `Overflow` before remote
work begins.

### Which limit applies to each queue?

[Constrained.gv](../warehouse/Constrained.gv) adds one shared safety
limit to the same eight-hour warehouse shift. A pick has to fit both
the safety rule and its queue's equipment. Local work still has priority
on the shared time budget. No worker or scheduling hints appear in Give.

```give
if (count > jobs.safety || count > jobs.maxLocal) { continue; }
```

From the checkout root with .NET 10, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Find **Safety and equipment limits**. The exercise links the program
from source and from the verified Handling module, checks identical
bytes, then changes the inputs on one reopened plan. Read each pair
as local / remote. The equipment allows 5 / 3 units, and the queues
contain the same 32 / 24 entries as above.

| Safety | Effective units | Limiting rule | Minutes per pick at most | Total bound | With two workers | Minutes used |
| ---: | --- | --- | --- | ---: | --- | ---: |
| 4 | 4 / 3 | Safety / equipment | 9 / 7 | 456 | Overlap | 312 |
| 5 | 5 / 3 | Tie / equipment | 11 / 7 | 520 | Ordered | 474 |
| 4 | 4 / 3 | Safety / equipment | 9 / 7 | 456 | Overlap | 312 |

At safety 4 the bound is `32 × 9 + 24 × 7 = 456`. Raising the local
equipment limit from 5 to 8 changes nothing. With equipment at 3 / 5
instead, safety now limits remote picks and the bound is 440. Holding
safety at 6 and changing only local equipment from 4 to 5 and back
also switches between overlap and ordered execution.

The bound is conservative. With safety 5, local uses 320 minutes and
remote can accept 22 picks of 7 minutes each. Give prices the next
pick, rejects it and stops. Independent queues would spend 488 minutes
in a 480-minute shift. At exactly 520 minutes the proof still allows
exhaustion, so Give keeps the order. At 521 it permits overlap.

**Try the opposite policy.** Change the skip operator in both loops
from `||` to `&&`. Now either rule can let a pick through. With safety
4 and equipment 5 / 3, the effective limits become **5 / 4**. The
bound rises to 568. Look for **either allowed** in the same command.
Both spellings of this alternative policy are tested. A blanket rule
to always take the smaller limit would wrongly allow overspending.

The evaluator supplies the two per-pick bounds and their weighted
total. The exercise checks them against a separate calculation and
labels the limiting rules. **Eligible** means the proof passed.
**Peak 2** means the test held both loops inside visits on distinct
managed threads. One worker keeps the original order. This remains
an opt-in experiment, with [details and limits](../../Experiments/MapExecution/LoopReuse.md#combining-constraints).

### Name the limits and call a helper

Can you move the cutoff calculation above the loop? Try
[NamedLimits.gv](../warehouse/NamedLimits.gv). Each queue gets its
own variable. The remote definition follows the first loop and its
early return.

```give
var localLimit = if (jobs.safety < jobs.maxLocal) { jobs.safety } else { jobs.maxLocal };
```

[HelperLimits.gv](../warehouse/HelperLimits.gv) instead asks the
[library](../warehouse/Limits.gv) for `Tighter(jobs.safety, jobs.maxLocal)`
and calls it again for the remote equipment. The compiler expands these
pure calls. Give follows the comparison and the selected input through
the resulting plan. The two versions even have different slot numbers.

From the checkout root with .NET 10, run

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Look for **Stable selections**. On each reopened plan the 480-minute
shift still switches from overlapping visits to ordered work and back
as safety changes from 4 to 5 to 4. The results are 312, 474 and 312.
With safety 4, 16 of 56 picks skip pricing. The two queues execute
one comparison each and reuse their selected limits on the remaining
54 visits. Empty queues execute neither comparison. The scheduler
itself compares input metadata to establish the bounds. Those proof
checks are separate from the program counters.

To try the library version with different inputs on the ordinary
sequential runner, use the following from the checkout root. The two
base64 strings encode the 32 local and 24 remote entries above.

```sh
(
  set -eu
  work=$(mktemp -d)
  trap 'rm -f "$work/library.json" "$work/queues.json"; rmdir "$work"' EXIT
  w=examples/warehouse
  ./give pack Handling "$w/Handling.gv" "$w/Limits.gv" > "$work/library.json"
  pin=$(shasum -a 256 "$work/library.json" | cut -d' ' -f1)
  ./give link "$work/library.json" "$pin" "$w/HelperLimits.gv" > "$work/queues.json"
  for safety in 4 5 4; do
    printf '{"type":"Worklist","fields":{"local":"BAUFBAQFBQQEBQUEBAUFBAQFBQQEBQUEBAUFBAQFBQQ=","maxLocal":"5","safety":"%s","minutes":"480","setup":"1","remote":"AwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMD","maxRemote":"3","perUnit":"2"}}\n' "$safety" |
      ./give run-plan "$work/queues.json" -
  done
)
```

### Put other work between the loops

[WithDelays.gv](../warehouse/WithDelays.gv) sums recorded delays between
the two queue loops. The budget covers picking. The final report adds
delay time separately. If local picks exhaust the budget, this program
returns immediately.

Look for **Intervening source loops** in the same exercise. The final
expression `used + extra` asks for the completed picks first. On the
safe path, the queues overlap, both close, then the delay loop runs
once. For delays `[2, 0, 5]` the report depends on the available minutes.

| Safety | Budget | Queue work | Delay work | Returned |
| ---: | ---: | --- | --- | ---: |
| 4 | 480 | Overlap, 312 | 3 visits, 7 | 319 |
| 5 | 480 | Ordered, 474 | 3 visits, 7 | 481 |
| 4 | 144 | Local only, 144 | Never opened | 144 |

If you remove `+ extra`, the compiler removes the unused tally.
The expression `extra + used` stays ordered because the left operand
could fail before the remote queue is reached. A remote limit that
depends on the tally can change **which** loops overlap, as shown below.

[Report.gv](../warehouse/Report.gv) puts **two** tallies in the middle
and calls a reporting helper. Its result is `(312 + 7) × 2 + 32 = 670`.
A separate check pushes the multiplication to the integer boundary.
Changing a delay from 1 to 2 faults in the helper, so the final tally
never starts. Only the two queue loops overlap in these examples.
See the [admission and resumption rules](../../Experiments/MapExecution/LoopReuse.md#named-selections-and-intervening-loops)
for what generalizes.

### Start remote picks when both inputs are ready

In [Adjusted.gv](../warehouse/Adjusted.gv), each unit of recorded delay
reduces the remote equipment limit by one item. Local picks have first
claim on the time budget. Delay changes the size of a permitted remote
pick, without consuming minutes from that budget.

```give
var extra = 0;
foreach (var delay in jobs.delays) { extra = extra + delay; }
var remoteLimit = Tighter(jobs.safety, jobs.maxRemote - extra);
```

Run this from the checkout root and find **Local picks and adjustment together**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Use the same eight repetitions of `[4,5,5,4]` locally and 24 threes
remotely. Both equipment limits start at 5, safety is 4 and each pick
takes `1 + 2 × count` minutes. Delays `[1,0,1]` reduce the remote limit
to 3. The local queue could use at most `32 × (1 + 2 × 4) = 288`
minutes. At 289, Give can prove the early return won't be taken.
The first remote visit must compare its item with the adjusted limit.
That makes the tally safe to start alongside local picks.

| Minutes | Delays | First work with two workers | Result |
| ---: | --- | --- | ---: |
| 144 | 1, 0, 1 | Local exhausts the budget. Both later loops stay closed. | 144 |
| 288 | 1, 0, 1 | Ordered. Equality could cause the early return. | 284 |
| 289 | 1, 0, 1 | Local and tally overlap. Remote accepts 20 picks. | 284 |
| 289 | 1, 1, 1 | Local and tally overlap. The new limit of 2 skips all remote threes. | 144 |
| 480 | 1, 0, 1 | Local and tally overlap. Remote accepts all 24. | 312 |

At 289, the local queue prices 16 picks for 144 minutes. The tally
finishes at 2. The remote queue starts with **144 spent**, accepts
140 more and rejects the 21st pick. The last three entries stay
untouched. The checks hold real visits on two managed threads and
let either worker finish first. Remote opens only after both close.

Try an empty remote queue. Its cutoff is never requested, so even
a tally containing a division by zero can stay dormant. A preceding
item-dependent skip, a tally using local spending, a visit quota or
an ordered observer keeps execution sequential. One worker always
preserves ordinary order here. This is an opt-in checked experiment.
The ordinary runner still runs sequentially. See the
[dependency proof](../../Experiments/MapExecution/LoopReuse.md#when-the-consumer-requires-the-middle-loop).

### Let remote picks finish while repairs are still running

[Workshop.gv](../warehouse/Workshop.gv) adds an independent maintenance
report between the queues. Repair work belongs to a separate team.
The picking budget still applies to local and remote picks together.
The final helper adds maintenance time to the completed picking time.

Run this from the checkout root with .NET 10 and look for **Workshop**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

The two-worker exercise uses the same 289-minute shift, delays
`[1,0,1]` and a new repair list `[2,0,4]`. Give decides which values
each calculation needs by following the linked plan.

1. Local picks and the delay tally can start together. Local spending
   is bounded by 288, so the first remote visit will need the tally.
2. Once those two results are ready, remote picks start with 144
   minutes spent and an equipment limit of 3. Repairs can also run.
   The test holds repairs open after the first repair has been priced.
   Remote picks still finish, accepting 20 and rejecting the 21st.
3. The helper needs both totals. Repairs skip the zero entry and cost
   `5 + 9 = 14`. The final result is `144 + 140 + 14 = 298` minutes.

The test swaps the declarations of the two middle loops and lets
either prerequisite finish first. All four cases give 298. Its gates
record overlapping work on distinct managed threads. The evaluator
itself adds no waits to manufacture overlap. With one worker or a
busy helper budget the same answer is available in order.

**Why is the tight budget safe?** Remote picks can stop normally and
still supply the final total. Give keeps the actual remaining-time
checks. It must prove the arithmetic safe before it can start repairs
early. If remote pricing could fail, the evaluator waits for remote
success before requesting the report. A failed cutoff leaves even a
faulting repair calculation untouched.

Try changing the last line to the following expression.

```give
return RecordMinutes(used, if (used >= jobs.minutes) { 0 } else { maintenance });
```

Now repairs depend on the remote outcome. At 289 minutes they run
after remote and still give 298. At 291 minutes, the 21st pick fits
exactly, the condition skips all repairs and the result is 291.
At 144 minutes the earlier local return skips all three other loops
in both versions. With a longer shift, Give can sometimes
[prove the condition early](#do-repairs-only-if-time-remains).

[The scheduling rules](../../Experiments/MapExecution/LoopReuse.md#overlapping-a-strict-report-with-the-consumer)
describe this opt-in checked experiment. Ordinary `./give run-plan`
continues to use sequential evaluation.

### Start repairs with three workers

Keep [Workshop.gv](../warehouse/Workshop.gv) unchanged. From the
checkout root run the same checks and look for **Three workers**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

The experiment gives the evaluator up to three workers including
the caller. Give decides whether it can start repairs with the local
queue and the delay tally. The test holds the first visit of each
loop open until all three are active on different managed threads.
It then holds repairs until the remote queue **finishes**.

| What happens at 289 minutes | Observed work |
| --- | --- |
| Local and delay finish in either order | 32 local visits cost 144 minutes. Three delays sum to 2. |
| The last of those workers starts remote immediately | 20 picks cost 140 minutes. Pick 21 is rejected. Three stay untouched. |
| Repairs finish and the final addition runs | 3 repair visits cost 14 minutes. Total **298**. |

Swapping the declarations of repairs and delays gives the same result
in both completion orders. The scheduling decision uses the input
lengths and arithmetic bounds. Even before reading the three delays,
Give knows they add at most `3 × 255 = 765`. Subtracting that much
from the equipment limit of 5 is safe. Local work costs at most 288,
so remote must open. Even if it stops early, the final expression
still needs repairs.

**When does Give wait?** Change the remote equipment limit to
`int.MinValue + 764`. Now the same three bytes could make the cutoff
overflow. Give waits for the delay tally. With `[1,0,1]`, repairs can
still overlap remote and the total is 158. With `[255,255,255]`, the
cutoff fails and repairs never start. At a budget of 144 the local
queue alone finishes the day.

An early repair failure also has to wait its turn. A check makes the
first repair divide by zero before either prerequisite finishes. Remote
still visits 21 picks before the caller sees the failure. The gates
demonstrate overlap and ordering, with no speed claim. If helpers are
busy, Give can do the same work with fewer workers. See the
[admission and handoff rules](../../Experiments/MapExecution/LoopReuse.md#starting-a-mandatory-sibling-early).

### Do repairs only if time remains

[Spare.gv](../warehouse/Spare.gv) changes the last line of Workshop.
The picking total decides whether to include the maintenance report.

```give
return RecordMinutes(used, if (used < jobs.minutes) { maintenance } else { 0 });
```

From the checkout root run the following command with .NET 10 and look
for **Conditional repairs**. The checks compare the editable Handling
library with a verified pin and reopen the same plan for different inputs.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Use eight repetitions of `[4,5,5,4]` locally, 24 threes remotely,
delays `[1,0,1]` and repairs `[2,0,4]`. Both equipment limits are 5,
safety is 4, and a pick costs `1 + 2 × count`. The evaluator has two
chances to prove that repairs will be needed.

1. **Before the first pick**, a safe upper bound on picking time is
   `(32 + 24) × 9 = 504`. At 505 minutes it can start repairs with
   local picks and delays on three workers. The last of those two
   prerequisites to finish takes remote picks immediately.
2. **After local and delays finish**, local spending is known to be
   144. The bound drops to `144 + 24 × 9 = 360`. Even a 480-minute
   shift now allows repairs and remote picks to overlap on two workers.

| Shift minutes | Earliest safe start for repairs | Picking | Returned |
| ---: | --- | ---: | ---: |
| 505 | Alongside local and delays | 312 | 326 |
| 504 or 480 | Alongside remote | 312 | 326 |
| 360 | After remote | 312 | 326 |
| 289 | After remote rejects pick 21 | 284 | 298 |
| 291 | Skipped on exact fit | 291 | 291 |
| 144 | Local alone exhausts the shift | 144 | 144 |

**Why strict inequality matters.** Fill both lists with fours and
raise the remote equipment limit to 6. Now every pick costs 9.
At 504 minutes even a failing repair calculation stays dormant. At
505 the single spare minute triggers the whole 14-minute report,
giving **518**. The rule asks whether any time remains. It doesn't
require the repair work to fit in that time.

The checks hold a repair visit open while remote finishes, swap the
two middle declarations, and let either prerequisite finish first.
With one worker the same program runs in order. The ordinary runner
remains sequential. See the [proof and limits](../../Experiments/MapExecution/LoopReuse.md#proving-a-conditional-report-will-run).

### Change the repair minimum at runtime

[Minimum.gv](../warehouse/Minimum.gv) adds an `int minimum` field to
the worklist. The last line asks for the repair report when at least
that many minutes remain after picking.

```give
return RecordMinutes(used, if (jobs.minutes - used >= jobs.minimum) { maintenance } else { 0 });
```

From the checkout root with .NET 10, look for **Runtime minimum**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

Use the same mixed queues as [Spare](#do-repairs-only-if-time-remains)
and set the shift to 600 minutes. Change just the minimum. The checks
link against the editable library and its verified pin, compare the
plan bytes, then reuse a single reopened plan for these requests.

| Minimum | Earliest safe start for repairs | Returned minutes |
| ---: | --- | ---: |
| 96 | With local picks and delay tally | 326 |
| 97 or 240 | With remote picks | 326 |
| 241 or 288 | After remote picks finish | 326 |
| 289 | Skipped | 312 |
| 96 again | With local picks and delay tally | 326 |

**Where do the boundaries come from?** Before anyone starts, 56 picks
at up to 9 minutes each leave at least `600 - 504 = 96` minutes. Once
local picks cost 144 and the delay tally succeeds, the guarantee rises
to `600 - (144 + 24 × 9) = 240`. Remote picks actually take 168, so
the final comparison sees `600 - 312 = 288`. Equality qualifies at
every stage. The test holds a real repair visit open while remote
finishes to verify the first two schedules. It observes the later
starts and skips separately.

**The minimum controls whether the whole report is included.** With
all fours, remote equipment limit 6 and 505 minutes, picking takes
504. Minimum 1 includes all 14 repair minutes for 518. Minimum 2
returns 504. Zero or a negative minimum allows an exact remote fit.
The earlier local exhaustion return still skips all later work,
whatever the minimum. The subtraction uses checked arithmetic.

The opt-in evaluator uses up to three workers including the caller.
Fewer available workers can reduce overlap. Ordinary `./give run-plan`
remains sequential. See the [threshold proof and limits](../../Experiments/MapExecution/LoopReuse.md#checking-a-runtime-minimum).

### Calculate the minimum in a library

[Allowance.gv](../warehouse/Allowance.gv) takes three runtime fields
instead of a single minimum. It calls [RepairPolicy.gv](../warehouse/RepairPolicy.gv)
in the same Handling library as the price and equipment helpers.

```give
public int RepairMinimum(int baseMinutes, int crew, int tools) {
    var allowance = if (crew > tools) { crew } else { tools };
    return baseMinutes + allowance;
}
```

From the checkout root run the checks with .NET 10. Find **Repair policy**.

```sh
dotnet run --project Experiments/ScalarActivationChecks -c Release -- --shifts
```

The checks compare source and pinned library plans, reopen the saved
plan, and vary the three fields on the same 600-minute shift.

| Base | Crew | Tools | Minimum | Earliest safe repair start | Result |
| ---: | ---: | ---: | ---: | --- | ---: |
| 80 | 16 | 8 | 96 | With local picks and delays | 326 |
| 80 | 16 | 17 | 97 | With remote picks | 326 |
| 200 | 40 | 40 | 240 | With remote picks | 326 |
| 200 | 41 | 40 | 241 | After remote | 326 |
| 200 | 41 | 88 | 288 | After remote | 326 |
| 201 | 41 | 88 | 289 | Skipped | 312 |
| 80 | 8 | 16 | 96 | With local picks and delays | 326 |

The guarantees are still 96 minutes before picking and 240 after
local picks and delays finish. The final remainder is 288. Give can
follow the comparison of the two allowance inputs and bound the sum.
The actual helper runs once when its result is needed. If local picks
exhaust the shift, the helper stays dormant even if its sum would
overflow.

**Try a policy change.** In a copy of the example, change `crew > tools`
to `crew < tools`. With inputs 80, 16 and 209, the original library
requires 289 minutes and skips repairs. The edited library requires 96
and lets all three loops start together. The checks run both versions
and then reuse the original pin.

This is the opt-in checked evaluator. A computed minimum can be harder
to prove than a supplied one, particularly with negative allowances.
Give can always leave the decision to the ordinary calculation.
See [how the scheduler handles a library result](../../Experiments/MapExecution/LoopReuse.md#bounding-a-library-result).

### When should Give decline to share?

- **Separate fields equal** gives two independently supplied divisors the
  value 3. Both divisions execute. Change just the second divisor to 2
  and the total becomes 180. Equal values alone cannot establish identity.
- **Moved division** puts one division at slot 9 and the other at slot 11.
  Both still use cost and rides. Give shares that division and calculates
  the new total of 160. **Adjusted product** shares a subtraction and its
  dependent multiplication with no division involved.
- **Inline left before right** opens only one loop. A zero divisor in
  the first loop can make the second unreachable. Explicit order, an
  unproven loop guard, a test on a computed value such as `early + 1`
  or uncertain arithmetic bounds keep this experiment sequential.

This is an opt-in checked experiment. Ordinary `./give run-plan` keeps its
sequential execution path. See [how expressions are matched](../../Experiments/MapExecution/LoopReuse.md#sharing-a-result-across-two-loops).

### One worker, two outstanding reads

In the [order](../collections/inventory/bins/supply/order/Order.gv), the
two missing bins can have outstanding quotes together. At the same
pending limit of two, the serial version waits for the first statement
before starting the next. Bin 8 twice still makes two separate requests.
The [worker checks](../../Experiments/WorkerChecks/README.md) explicitly
submit independent shelf rows as a control. Only the shifts experiment
discovers the pair inside the supplied program.

See the [admission rule and limits](../../Experiments/MapExecution/LoopReuse.md#when-two-loops-can-overlap).
