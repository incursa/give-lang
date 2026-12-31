# Price a grocery order file

This offline .NET 10 example prices one SKU per order. C# reads CSV and supplies stock, unit prices and delivery fees. The compiled [order rules](Rules/Orders.msf) apply [case discounts](Rules/Discounts.msf) and decide when to ask for delivery. The sample never reserves stock, charges a customer or connects to a service.

## Run it

From the repository root with a .NET 10 SDK and a POSIX shell, run the checks and four sample orders.

```sh
sh Experiments/BatchPilot/run.sh
```

The script builds the library tool, emits `Grocery.dll` and `Monad.Runtime.dll` into a fresh temporary directory, and builds the [C# host](Host/BatchPilot.csproj) against those files. It uses an empty local package feed and removes the temporary build on exit. Only JSON Lines go to stdout. The build, checks and summary go to stderr.

```jsonl
{"line":2,"orderId":"G100","totalCents":1399,"error":null}
{"line":3,"orderId":"G101","totalCents":5130,"error":null}
{"line":4,"orderId":"G102","totalCents":3897,"error":null}
{"line":5,"orderId":"G103","totalCents":4049,"error":null}
```

The summary is `4 accepted, 0 rejected, 14475 cents`. To run only the checks, price your own file, or exercise errors, use these commands separately.

```sh
sh Experiments/BatchPilot/run.sh --test
sh Experiments/BatchPilot/run.sh "/path to/my orders.csv" --jobs 8 > report.jsonl
sh Experiments/BatchPilot/run.sh Experiments/BatchPilot/fixtures/mixed.csv --jobs 1
```

The last command intentionally exits 2 with `2 accepted, 6 rejected, 8660 cents`. A bad quote on line 8 leaves line 9 available. Rejections have a null total and an error code, for example `{"line":4,"orderId":"G203","totalCents":null,"error":"unknown_sku"}`. The report omits customer names and provider exception messages.

| Exit | Meaning |
| --- | --- |
| 0 | All orders accepted or checks passed |
| 1 | Usage, file, header, encoding or batch limit error |
| 2 | At least one row rejected, full report available |
| 130 | Host canceled by Ctrl+C during processing |

## Prepare a file

```csv
order_id,customer,sku,quantity,zone
G100,"Ramos, Eli",APPLES,4,local
G101,Harper,OATS,12,rural
```

Use UTF-8 with an optional BOM, the five headers above in order, and one physical line per order. The host uses .NET `TextFieldParser` for comma delimiters, quoted commas, doubled quotes and whitespace trimming. Multiline fields are unsupported. Blank lines are ignored but still count in line numbers. Files over 1 MiB or 10,000 nonblank data rows fail before pricing. A nonblank record over 4,096 UTF-16 units, malformed quoted field or wrong field count yields `invalid_csv`.

| Field | Rule | Rejection |
| --- | --- | --- |
| order_id | 1–40 ASCII letters, digits, hyphens or underscores. The first valid ID in a five-field row claims it, even if another field fails. Case matters. | `invalid_id`, `duplicate_id` |
| customer | 1–100 UTF-16 units without control characters | `invalid_customer` |
| sku | 1–32 uppercase ASCII letters, digits or hyphens | `invalid_sku` |
| quantity | Decimal 1–999 without signs or leading zeros | `invalid_quantity` |
| zone | `pickup`, `local` or `rural`, even if shipping will be free | `invalid_zone` |

Each rejected row reports its first error. An unreadable row or invalid ID has a null order ID.

## How pricing crosses the C# boundary

[OrderBatch](Host/OrderBatch.cs) calls the generated method directly with the three binary callbacks declared in [Grocery.msproj.json](Rules/Grocery.msproj.json).

```csharp
total = await Grocery.TotalCents(row.Sku, row.Quantity, row.Zone,
    FetchQuote, UnitCents, DeliveryCents, token);
```

1. `FetchQuote(sku, quantity, token)` returns a `Task<string[]>` containing the SKU and unit cents as decimal text. The sample stock snapshot applies independently to every order. An unavailable item yields `unknown_sku` or `insufficient_stock`.
2. `UnitCents(quote, sku)` validates the two entries, matching SKU and canonical price of 1–100,000 cents. A malformed result yields `invalid_quote`. The rules multiply by quantity. At 12 or more units they subtract 5% of gross, rounding the **discount** down to whole cents.
3. Below a discounted subtotal of 5,000 cents the rules demand `DeliveryCents(zone, subtotal, token)`. Pickup costs 0, rural 899 and local 499 below 2,500 or 299 otherwise. At 5,000 or more the delivery callback never runs. A fee outside 0–100,000 yields `invalid_delivery`. These bounds keep arithmetic within signed 32-bit integers.

| SKU | Unit cents | Stock per order |
| --- | ---: | ---: |
| APPLES | 225 | 60 |
| OATS | 450 | 48 |
| RICE | 1,299 | 40 |
| MILK | 375 | 16 |

For G101, twelve units of OATS cost 5,400 cents before a 270-cent discount. The remaining 5,130 cents qualifies for free delivery.

## Reuse and limits

Construct `OrderBatch` with thread-safe quote and delivery delegates. Call `RunAsync(stream, jobs, cancellationToken)` with a separate input stream per invocation. The caller owns the stream. The host buffers and validates the entire file, then runs up to `jobs` rows per invocation (1–32, default 4). Results occupy their original positions regardless of completion order. The CLI writes them after the batch settles.

Provider exceptions, including unrelated cancellation, become `provider_error` for that row. Caller cancellation stops admission and awaits started workers. Providers must honor the supplied token and finish cleanup before returning. There is no forced timeout, retry, inventory reservation or shared limit across invocations. For deterministic pricing, use a stable stock and price snapshot.

[Checks.cs](Host/Checks.cs) compares fixture reports at one and four workers, rejects invalid files before provider admission, checks price boundaries and callback errors, and uses explicit gates to test overlap, ordering and cancellation cleanup.

## Trace one batch

Run `sh Experiments/BatchPilot/run.sh Experiments/BatchPilot/fixtures/orders.csv --jobs 4 --trace`. The optional final flag adds a separate array of callback transitions to each JSON row. Look up the slot number under the named export in the matching api.json. G101 has no DeliveryCents start because the discounted subtotal qualifies for free delivery. No callback arguments, response bodies or error text are logged. A rejected input row that never calls the library has an empty trace.
