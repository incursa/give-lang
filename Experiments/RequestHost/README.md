# Serve an entry package

Run `./give serve PACKAGE.json [--workers N] [--checked] [--calendar] [--ceiling FILE ...]`. The [period example](../../examples/periods/) builds a complete package. The host references the model executor. It accepts validated artifacts, binds every public entry before reading any request and keeps the loaded definitions and lazy proofs for the process lifetime.

To require [reviewed effects](../EffectChecks/README.md), supply one `--ceiling FILE` for each public entry. The files may be in any order. Each contains one `give.effects.v1` contract. A new route, a new provider request, a change to its receiver or a previously dormant operation becoming possible fails startup before the first input byte. A review grants no access. The separate `--calendar` switch still controls calendar bindings. See [a complete service example](../../examples/reminders/README.md#check-a-rebuilt-service). This option requires an entry package.

Input and output are UTF-8 JSON lines. Each request has a string `id` (1–128 UTF-16 units), a qualified `entry` and a positional `args` array. Use JSON Booleans, decimal strings for signed and unsigned integers, `"0"` or `"1"` for a bit, one Unicode scalar in a JSON string for a character, JSON strings for text, base64 strings for bytes and arrays of strings for lines. Each frame is at most 1 MiB excluding LF. An oversized input is drained through LF and produces one rejection. An unterminated last frame is accepted at EOF. Unknown properties, duplicate keys and invalid arguments fail. The answer includes the id when available, an owned value or failure, an ordered list of observed host calls and an optional publication. Use distinct ids for outstanding requests. They are correlation labels only.

The default single worker emits answers in order. With 2–64 workers answers may interleave across requests. The input queue holds up to twice the worker count before applying backpressure. Each invocation owns its arguments, cells, failure state and staged value. Publication sequence numbers reflect the commit order, which can differ from response order. A single link shares its [resource scopes](../Computation/Resources.md).

By default there are no host providers. `--calendar` adds just the following explicit bindings from `host.Calendar.Api`.

| Name | Type and effect | Behavior |
| --- | --- | --- |
| Admit | `() → bool` ordered on calendar | Request `policy` is `allow`, `deny` (default) or `cancel`. The last cancels during admission. |
| Header | `() → long` read | Parse the optional `header` string on demand, only after approval. |
| Publish | `(long) → long` ordered on calendar | Stage one approved value and acknowledge with zero. |

A failed invocation discards its stage. The host commits a successful stage to an in-memory sequence after all roots settle and cancellation is checked. The sequence is local to this process. A lost reply does not undo a publication. This mode demonstrates effect ordering. It provides no authentication, durable ledger or deduplication. The host contains no time-domain rules.

The earlier [store](../../examples/service/) and [billing](../../examples/billing/) drivers keep their original protocols. Run `python3 -B Experiments/RequestHost/preview.py` for the concurrent JSON service or `python3 -B Experiments/RequestHost/check.py` after building the library and host for the store regression.

All input fields are validated before invoking an entry, even if a field stays unused. An out-of-range input is an `InvalidRequest`. A demanded conversion inside the program can instead return `Overflow` or `InvalidValue`. [HighBit](../ModelLanguage/Format.md#primitive-values) shows the `ulong` maximum, an owned record and a supplementary-plane character. `give.entries.v10` keeps the same explicit public-result contract as v9 when the program uses the primitive types or operations.

## Serve a single scalar plan

A caller can return the complete record from a pinned library. For example, the [window source](../../examples/periods/Window.gv) constructs a `Period` containing two `Instant` records. Run these commands from the repository root.

```sh
mkdir -p tmp/window
./give pack Incursa.Time examples/periods/Periods.gv examples/periods/Instants.gv > tmp/window/time.json
pin=$(shasum -a 256 tmp/window/time.json | cut -d' ' -f1)
./give link tmp/window/time.json "$pin" examples/periods/Window.gv > tmp/window/plan.json
printf '%s\n' '{"id":"one","entry":"Calendar.Window","args":["25"]}' |
  ./give serve tmp/window/plan.json --scalar Calendar.Window
```

`value` is the same owned object as in the scalar runner. Its `type` is `Period`. The two values under `fields.start.fields.ticks` and `fields.end.fields.ticks` are `"25"` and `"125"`. A negative start fails with `Contract` and no value. Text fields may contain newlines. No delimiters inside the field affect request framing.

`--scalar` goes immediately after the plan path. The operator grants exactly one qualified route name to one validated scalar plan. Imported functions remain unavailable as routes. A nullary plan takes `[]`. A unary plan takes a single value. Record arguments have the same nested `type` and `fields` representation with exactly the declared names and types. Both modes validate every input, demand the complete result including required validators, and commit a single reply only after successful encoding. Use `--checked` to keep all dynamic checks. The worker, input frame and iteration limits apply normally. This mode accepts no providers, entry proof budget, named call limit, catalog, or retained transform.

`--result-bytes N` sets a positive byte limit on the encoded JSON value, excluding the response envelope. The default for this route is 16 MiB. Exceeding it returns `ResultLimit` and a null value. It bounds the delivered value, not the total working memory of a computation. Run `python3 -B Experiments/RequestHost/records.py` after building the Release library, record runner and host to check linked and direct records, malformed input, whole-result demand, quotas and recovery.

## Publish a record from a retained entry

`--record-entry` selects a public application function whose parameters are owned scalar values and whose result is a public record from that namespace. All nested field types must be public and owned. A pinned library can supply a helper. It cannot grant an external route. The [FastId example](../../examples/fastid/#keep-the-parse-result-typed) returns a record directly. A caller wrapping a foreign record can declare its own public result and construct it from the fields it wants to expose.

```sh
mkdir -p tmp
./give package --record-entry Incursa.Time.FromTicks \
  examples/periods/Instants.gv examples/periods/Periods.gv >tmp/periods.json
./give inspect-route tmp/periods.json Incursa.Time.FromTicks
printf '%s\n' '{"id":"one","entry":"Incursa.Time.FromTicks","args":["25","125"]}' |
  ./give serve tmp/periods.json --checked
```

The reply has the same `Period` value as the single-plan example. Inspect `recordResult` to see the verified input types, ordered layout and defining unit. Decimal strings preserve 64-bit integers. Boolean, bytes, text and lines use the input encodings above. A named selection replaces default exports. Repeat `--entry` and `--record-entry` to expose a mix. Without selectors the earlier scalar-only defaults and encodings remain in force.

A complete result demands its fields in declaration order, including nested fields and mandatory validators. Each producer still runs at most once per invocation. Internal projections can skip fields they do not need. Faults retain the first failure and drain independent roots. Cancellation and host quotas can interrupt work. The host publishes owned copies of mutable leaves only after success. An observed ordered callback may already have run when a later field fails. No pending calendar stage is committed on that failure or on `ResultLimit`.

The [v9 package](../ModelLanguage/Format.md#owned-record-results) carries an explicit result signature for each record route. The host verifies it before reading requests. Deploy a trusted package and select only intended exports when linking. The declaration inside the package does not authenticate its author. The same positive `--result-bytes` limit applies to each JSON result in this package, defaulting to 16 MiB. Catalogs, retained transforms and numeric deployments do not accept this profile. Use `./give model records` for the complete model.

After building the Release library, host and model tool, run `python3 -B Experiments/RequestHost/retained_records.py`. The checks cover actual FastId calls, linked callers, nested validators, publication, stale pins, bad layouts, checked and guided modes, and direct model authoring.
