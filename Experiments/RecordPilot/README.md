# Delivery records across a generated CLR library

Run from the repository root with the .NET 10 SDK and a POSIX shell.

```sh
sh Experiments/RecordPilot/run.sh
```

Use `demo` or `test` as the last argument to run just one part. All rates are local fixtures. Each run builds [Delivery.msf](Delivery/Delivery.msf) with the [library CLI](../Library/README.md) in a fresh `tmp/record-pilot/run.*/lib` directory. It copies the [C# consumer](Consumer/) into a sibling directory and compiles it with just `DeliveryRules.dll` and `Monad.Runtime.dll` as local references. To try the consumer separately, keep those two directories together and run `dotnet run -c Release --project Consumer` from their parent.

## Caller contract

```csharp
using Pilot;

var shipment = new Shipment("W1", 3);
var standard = await Delivery.OfferAsync(shipment, Lookup);
var free = await Delivery.OfferAsync(shipment with { OverrideCents = 0 }, Lookup);

static Task<int> Lookup(string zone, CancellationToken token) => Task.FromResult(125);
```

| Request | Supplier reads | Outcome |
| --- | ---: | --- |
| Three parcels, omitted override | 1 | Approved for 375 cents at 125 cents each |
| Three parcels, explicit zero | 0 | Approved for zero cents |
| Two parcels, 30,000 cents each | 0 | Rejected with OverLimit and the 60,000 cent quote |
| Zero parcels | 0 | Rejected with InvalidQuantity and no quote |
| Absent override, supplier offline | 1 | Faulted task with the supplier exception |

[Delivery.OfferAsync](Consumer/Delivery.cs) returns a `Task<Decision>`. Approval carries a reconstructed `Quote`. A rejection carries a reason and, when pricing succeeded, the quote. The optional override is an `int?`. Passing null and omitting it both mean use the supplier. A supplier returning zero leaves the override absent. The provider delegate is required on every call. Exceptions propagate to the caller and cooperative cancellation produces a canceled task.

The facade rejects a missing shipment, a zone outside 1–32 ASCII letters, digits or hyphens, a parcel count outside 1–10,000 or an override outside 0–100,000 cents. A supplier rate outside that range faults the task. These bounds cap the product at 1,000,000,000 before the generated integer multiplication. The rule in MonadSharp approves totals through 50,000 cents.

## Boundary and limitations

The C# records and validation belong to the facade. The generated `Offer` accepts a zone, parcel count, presence flag and integer override payload followed by a unary asynchronous rate lookup and cancellation token. Only the flag indicates presence. The graph selects the supplier rate on demand and shares that result across the calculation and receipt.

The emitted method returns a `lines` value as six strings in order. They carry the status (0 approved or 1 over limit), zone, parcel count, presence flag (0 absent or 1 present), unit cents and total cents. The zone restriction ensures exactly one cell. The decoder rejects incorrect layout, unknown tags, noncanonical numbers, inconsistent totals and mismatched request data. It trusts the library's policy decision. The facade and library must agree on this positional schema.

[Checks.cs](Consumer/Checks.cs) exercises the emitted methods, independent overlapping invocations, invalid input, supplier faults, cancellation and malformed receipts. Calling the primitive export directly bypasses the facade's domain bounds. For production, version the receipt schema and generate both adapters from a shared declaration. The shared language and compiler have no new record or nullable ABI from this pilot.
