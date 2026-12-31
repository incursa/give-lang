# Billing with typed Give calls

[Billing.gv](Billing.gv) contains the entire request handler. It imports
[Limits.gv](Limits.gv) and the four public entries in [Money.json](Money.json).
The latter builds [Parse](../../Experiments/RecordInputChecks/Parse.gv),
[Fee](../../Experiments/RecordInputChecks/Fee.gv),
[AddFee](../../Experiments/RecordInputChecks/Add.gv) and
[Format](../../Experiments/RecordInputChecks/Format.gv) against the same
[Decimal definitions and constraints](../give/Decimal.gv).

## Run from the checkout root

```sh
mkdir -p tmp
./give compose examples/billing/Money.json >tmp/money.json
./give package --library tmp/money.json examples/billing/Limits.gv examples/billing/Billing.gv >tmp/billing.json
./give inspect-route tmp/billing.json Store.Billing.Charge
./give inspect-route tmp/billing.json Store.Billing.Tax
./give inspect-route tmp/billing.json Store.Billing.AnyTax
dotnet run -c Release --project Experiments/RequestHost -- --billing tmp/billing.json <examples/billing/requests.txt
dotnet run -c Release --project Experiments/RequestHost -- --billing-checked tmp/billing.json <examples/billing/requests.txt
```

The two runs should print identical JSON lines. The second keeps every check.
The [host](../../Experiments/RequestHost/Billing.cs) links once and processes
the [six lines](requests.txt) in order. Its policy and ledger are local test
fixtures. The application computes a fee of 7.5%, rounds the fee to cents
with ties to even, and adds it to the original amount.

| Input | Outcome | Total successful posts |
| --- | --- | ---: |
| 1.345 | 1.445 | 1 |
| deny | 0, only Admit ran | 1 |
| invalid | Money.Parse failed its contract | 1 |
| -1.345 | -1.445 | 2 |
| 9223372036854775807 | Money.Fee overflowed | 2 |
| 100 | 107.50 | 3 |

The host supplies only Admit, Amount and Post. An unselected branch never
reads the amount. A selected scalar call must finish its stages, including
input refinements. The private WithFee helper accepts and returns a Decimal.
Scale demonstrates a single field projection. Record identity includes the
ordered field layout and any module pin. A compatible layout alone cannot
substitute a different pin. Public package routes and host hooks still use
built-in values. The .NET runner reads the embedded library from the package.

Post claims charges and totals on the ledger together. The claim lasts for
one callback. The preceding read and arithmetic hold no ledger claim. See
[shared resource rules](../../Experiments/Computation/Resources.md) for
concurrent hosts and independent application links.

## Compare the two calls to Increase

Tax calls Increase only for inputs below 101. Its requirement that the input
be below 1000 follows from the branch. The largest successful sum is 105.
AnyTax calls exactly the same function for arbitrary inputs. It keeps the
requirement at runtime. Once that succeeds the sum cannot exceed 1004.
Inspect the Require and Add decisions under `proof.checks` for each route.
A proven requirement still evaluates its predicate and propagates faults.
