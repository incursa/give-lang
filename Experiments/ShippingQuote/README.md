# Shipping quotes

How much extra would you pay to send two parcels by express delivery?
Open [Shipping quote in the playground](https://givelang.org/playground/?example=Shipping)
and leave the parcel count at 2. The difference is 24 cents.

1. In `Carrier.gv`, change the rate for service 18 from 29 to 30. The
   difference goes up to 26 cents.
2. Change that rate to `2147483647`. The express price overflows.
3. Leave the rate alone. In `Desk.gv`, change `return Extra(n);` in `main`
   to `return Standard(n);`. The standard price is still 34 cents.

The browser compiles the two files together and uses local rates. The
[nested records example](#nested-records) uses a separate carrier module
and records which rates the program requests. The next example uses the
weight of a parcel to calculate postage.

## Try the two tariffs

[Counter.gv](Counter.gv) returns a ticket, an availability flag and a price.
If you only need to know whether the carrier serves an address, you can
ask for the flag without calculating the price.

From the checkout root with the .NET 10 SDK and Python 3, run

```sh
sh Experiments/ShippingQuote/verify.sh
python3 -IB Experiments/ShippingQuote/check.py --out tmp/shipping
```

The first command builds the required projects with an empty package feed,
runs the comparisons below and removes its temporary output. The second
keeps the example for the editor. Choose a new output directory each time.

Compare [the 500 g tariff](Weight.gv) with [the 250 g tariff](edited/Weight.gv).
At 17 cents per unit a 501 g package needs two units on the original tariff
and three on the edited tariff. The call to `Rate(17)` is identical. The
answer changes from **34 cents to 51 cents**.

Each folder below contains the same saved `Counter.gv` and project file, a
sealed `weight.json` module, the compiled `application.json` and a separate
`projections.json` exercise. Use the full digest for the matching module.

| Folder under `tmp/shipping` | SHA-256 of `weight.json` | Price |
| --- | --- | --- |
| `initial` | `565303b38469223a3c93ea1bcdc722d04fe405d90cec769ad9e6f6a3198adc1f` | 34 cents |
| `edited` | `0d183cd2930454b23bec8bf06c803c0ef86c5cbe4a9be5412ecf7b16261d55d5` | 51 cents |

## Inspect a quote in VS Code

This walkthrough uses a local build of the Give extension. Use a trusted
checkout with desktop VS Code 1.85 or later and .NET 10 on PATH. The bundled
in-memory host supports one read and no writes.

1. Open the checkout in Auto mode. Open `tmp/shipping/initial/Counter.gv`
   and keep it saved and open. Run **Give: Bind Library Consumer**. Choose
   **Add pinned modules**, select the adjacent `weight.json` and paste its
   digest from the table. Enter `Counter.Quote` as the record entry. Select
   only this `Counter.gv`.
2. Go to Definition on `Fee`. Check that the pinned source divides by 500.
   Return to `Counter.gv` and run **Give: Debug Local Request**. Enter
   `9007199254740992` as the ticket. The next picker defaults to **Cancel**.
   Choose **Quote 501 g in zone 17 at 17 cents per unit**.
3. Look under **Request** and **Providers**. The lookup is pending on the
   `Rate(zone)` expression. Launch a second quote with `9007199254740993`.
   Both tickets are exact decimal strings. Use positive IDs up to
   `9223372036854775807` with no leading zeros.
4. Select one session in Call Stack and check its ticket. Run
   **Give: Cancel Local Request**, then **Give: Finish Local Cleanup**.
   That request ends canceled. Select the other session and run
   **Give: Resolve Local Request…** to return the rate. **Result** shows
   **Available, 34 cents**. Step Back hides the final result. Continue
   returns to the end of the recorded history without a new lookup.
5. Stop the sessions, close the old source and repeat with the `edited`
   folder and its digest. Verify that `Fee` now divides by 250. Resolve
   the standard quote and check for **51 cents**.

Other choices exercise the local zone with no lookup, a missing rate,
a free service and a 30 kg price that overflows. Checking availability
alone for the same heavy parcel succeeds. The app represents an omitted
price as `-1`. A missing rate means unavailable, while zero means available
for free.

The launch checks saved sources, project files, module and compiled
application against the kit's [registrations](../Editor/client/localRequests.json).
Editing a member or changing a pin during inspection withdraws source
locations and blocks resolution for the rest of the session. Restoring the
original bytes does not reopen it. Cancel, finish cleanup and bind afresh.
Ordinary package Run supplies no provider. A workspace cannot choose the
host executable or supply grants. For a separate demonstration with an
explicitly authorized in-memory write, see [fulfillment](../Fulfillment/README.md).

## Demand through a helper

[Projections.gv](Projections.gv) is an alternative consumer. `Label`
projects the ticket from a call to `Quote`. It still checks the input
contract, but requires no carrier lookup. `Offered` projects availability
and needs one lookup outside zone 1. A host must link the correct
`host.Counter.Rate` signature even if this particular request needs no
lookup. The compiler retains the effect requirement while preserving the
caller’s choice of fields.

The script compares source and pinned models for both tariffs, checks
missing and changed pins, and runs 240 projection cases plus 14 local
requests and 28 refusals. The local host tests exercise the retained .NET
runner. The desktop checks run [separately](../Fulfillment/README.md#isolated-desktop-checks).
Expanded helper calls without unique source evidence stay unmapped.

## Nested records

[Carrier](Nested/Carrier.gv) offers two services. [Desk](Nested/Desk.gv)
selects fields, reuses one estimate and compares the prices. `Service`
can return the parcel service number 17 without either lookup. `Audited`
returns the same number on success but its serial declaration makes the
whole comparison mandatory. A failed lookup can therefore change its
outcome.

[The independent check](nested.py) compares eight exported entries against
a separately authored model and a Python calculation. It puts the provider
slots in different physical order and checks the returned value or failure,
calls, sharing and cancellation. The 5,568 observations include 1,536 held
or canceled cases. Four deliberately changed models must disagree with the
calculation. These cases complement the [bounded scheduler checks](../SuspensionChecks/README.md#nested-results).
