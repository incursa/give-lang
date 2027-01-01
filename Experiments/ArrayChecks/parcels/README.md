# Carry collections inside alternatives

[Loads.gv](Loads.gv) builds a route with four stops. Each
`Consignment` has exactly one of four forms.

| Case | Payload | Rule in [Price.gv](Price.gv) |
| --- | --- | --- |
| `PickUp` | An array of validated parcels | Double the sum of their units |
| `Closed` | No fields | Charge zero |
| `Drop` | A stop with its own parcel array and fee | Add the units and the fee |
| `Adjust` | An array of signed integer corrections | Take the first correction |

With input 12 the pickup carries 12 and 4 units. The drop carries
just the original 12. The correction is 3 and the drop fee is 7.
[Travel.gv](Travel.gv) computes `2 * (12 + 4) + 0 + 3 + (12 + 7)`
for a total of 54. A pickup with no parcels contributes zero.
An empty correction has no first entry and fails with `Bounds`.

## Run the example

Use the development checkout and the .NET 10 SDK.

```sh
src=Experiments/ArrayChecks/parcels
./give inspect --component Loads.Build "$src/Loads.gv"
./give test --component Travel.main --source "$src/Loads.gv" --source "$src/Price.gv" "$src/Travel.gv"
printf '"12"\n' | ./give run --component Travel.main --source "$src/Loads.gv" --source "$src/Price.gv" "$src/Travel.gv" -
```

Expect eight passing cases and `"54"`. The Give caller passes the complete
route to the price function in memory. To see the actual value at the CLI
boundary, call the producer separately.

```sh
printf '"12"\n' | ./give run --component Loads.Build "$src/Loads.gv" -
```

The result includes a `Loads.Route` with an array of alternatives.
The first `goods` array has two entries. The third stop is an adjustment
and the fourth contains a separate `freight` array with one entry.
The empty case exposes only its type, case name and an empty field map.

## Change just one collection

A host can supply a complete route in an input file or on standard input.
This request uses an empty pickup and a signed correction. It returns
`"-2"` in two visits.

```sh
./give run --component Price.Cost --source "$src/Loads.gv" --iteration-limit 2 "$src/Price.gv" - <<'INPUT'
{"type":"Loads.Route","fields":{"stops":[
  {"type":"Loads.Consignment","case":"PickUp","fields":{"goods":[]}},
  {"type":"Loads.Consignment","case":"Adjust","fields":{"entries":["-2"]}}
]}}
INPUT
```

Host input validation visits the selected fields of every supplied stop
before pricing. A parcel with zero units fails its own `Valid` check.
Inactive cases introduce no parcels and incur no validator calls.
The public type, field names and element types must match exactly.

The [host checks](../TypedParcels.cs) run both evaluation modes,
cross storage page boundaries, change the original arrays after
publication, and test limits during the inner traversal. The
[command checks](../components.py) compare source, mixed and two pinned
libraries, including specialized plans. Capacity also depends on the
total size of the data in each column. The row count alone cannot
guarantee that a route fits.
