# Totality acceptance cases

Run from the checkout root with Python 3.10+ and the .NET 10 SDK.

```sh
python3 -B Experiments/TotalityCases/check.py
```

The script builds Library and RequestHost offline, compiles five independent
packages and uses the same requests with `--checked` and the default prepared
runner. It compares each reply to an independent expectation, including
failures, ordered callback names and publication sequence. It ignores the
wording of quota diagnostics. No external providers or example edits are
needed.

Here, success means returning a value for every admitted input under the
stated assumptions. Contract rejection, arithmetic failure, a malformed
request and exhaustion of a host budget are separate observations. The
arguments below concern the Give source semantics. They are hand derivations.
A passing run supplies finite regression evidence. It establishes no
compiler inference, universal runner equivalence or machine-checked proof.

## Division

[Division.gv](Division.gv) takes signed 32-bit integers. The success domain
of `Raw` and `Exact` is every pair with a nonzero divisor except
`(-2147483648, -1)`. Only `Exact` checks the full domain at entry.
`OrZero` admits every pair and returns zero outside that domain.

**Arithmetic argument.** Truncation toward zero with a nonzero integer
divisor cannot increase the magnitude of the dividend. The only input of
magnitude 2³¹ is the minimum integer. Only division of that value by −1
can yield positive 2³¹. The guard computes the minimum as `-2147483647 - 1`
without negating it. The Python oracle uses unbounded magnitudes and
restores the sign after division.

**Counterexamples and demand.** `Raw(7, 0)` fails with `DivisionByZero`.
`Nonzero(-2147483648, -1)` satisfies its declared domain and still yields
`Overflow`. `Exact` rejects both inputs with `Contract`. With a false
selector, `Demand` returns 7 for either pair even with one named call
available. With a true selector the second call needs a larger budget.
The tests cover 56 pairs across six paths and three call-budget controls.

## Weekly savings

[The original main](../../examples/learn/Savings.gv) accepts all signed
32-bit counts. With sufficient visits, success requires
`weeks <= 429496729`. Nonpositive counts return zero.

**Arithmetic argument.** For positive counts the initial balance is zero.
After k successful visits the balance is 5k by induction. In mathematical
integers, floor((2³¹ − 1) / 5) = 429496729. Through that visit both the
counter and balance fit. Visit 429496729 gives 2147483645. Visit 429496730
(index 429496729) attempts 2147483650 and overflows. No wrapped product
is used in this argument.

**Boundary evidence.** [Tail.gv](Tail.gv) is a separate package. The
script compares its private compiled step to the original step. The step
ignores the index, so restarting the counter preserves this transition.
Starting with 2147483640 after 429496728 visits, one more update succeeds
and two give `Overflow`. Starting at 2147483645 fails on the first update.
The original receives both exact large counts with a zero visit budget.
These two replies demonstrate only `IterationLimit`. Actual complete
original loops cover up to 100 visits. The 16 cases include the minimum
integer, −1 and zero.

## FastId

The only exported route in this test package is
[Incursa.Ids.FromGuid](../../examples/fastid/Generation.gv). Its public
requirement checks exactly 16 input bytes. The additional success condition
is `0 <= limit <= 17179869183` for the signed 64-bit limit. The tests
exercise private `Constrain` by choosing the bytes. A request naming that
helper directly is rejected.

**Arithmetic argument.** Offsets 0 and 8 with indices 0 through 7 access
exactly bytes 0 through 15. The shifts use counts 0 through 56. XOR of the
two little-endian words can supply every 64-bit pattern by setting the
second word to zero. Logical shift by 30 gives a value in [0, 2³⁴ − 1].
The allowed limit makes `limit + 1` lie in [1, 2³⁴], so remainder is
defined and lies in [0, limit]. This satisfies `Compose`. The final shift
and mask combine 34 and 30 bits under Give's fixed-width bit semantics.
A set sign bit is a valid signed result.

**Counterexample and bounds.** Sixteen zero bytes and limit −1 satisfy the
public length requirement and fail the private contract. With zero visits
both invalid lengths and invalid limits yield `Contract`. A valid all-zero
case takes 16 visits and fails at a budget of 15. Nine synthetic byte
patterns and five valid limits plus ten controls give 55 requests.

## Callbacks and dormant work

[Visits.gv](Visits.gv) accepts a Boolean and a signed 32-bit count.
Its local callback reads a header for each demanded visit. The host's
in-memory calendar adapter controls admission, header parsing and staged
publication. Denial returns −1. On approval a false selector returns 7
without demanding the loop. A true selector with a nonpositive count
returns zero. These approved paths still require a successful publication.

**Conditional result.** For a positive demanded count n, assume successful
admission, n available visits, no cancellation, a valid fixed signed
64-bit header h and successful publication. Each prefix is kh, so the
sum is safe exactly when the mathematical product nh fits a signed 64-bit
integer. With varying callback results every prefix would need a bound.
Totality under arbitrary providers is unknown without contracts for their
results, termination and failures.

**Checked witnesses.** For two visits with the maximum header the second
addition overflows. A malformed header causes `InvalidValue` only when
read. With a false selector and the maximum count the same header remains
untouched even at a zero visit budget. An out-of-range public argument
still fails validation before admission. Twelve cases cover these paths,
cancellation, quota exhaustion, exact callback order and publication
after previous failures. The visit budgets are zero and two.
