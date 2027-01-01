# Reading a GIVETB01 table

Load `frozen.js` as a browser script in a secure context or with
`require("./frozen.js")` in Node 20+. It installs `globalThis.GiveFrozen`
and uses Web Crypto for SHA-256. It runs independently of the scalar executor.

```js
async function openLookup(frame, approvedPin, approvedId) {
    const ref = {id: approvedId, typeId: GiveFrozen.rawBytesTypeId};
    const table = await GiveFrozen.load(frame, approvedPin, [ref]);
    const bytes = table.resolve(0, ref);
    return index => bytes.at(index);
}
```

For standalone table access obtain the pin and **all** ordered `{id, typeId}` pairs from a trusted deployment
bound to the plan. Deriving them from the incoming frame would approve whatever
the sender supplied. All three identifiers use 64 lowercase hex digits. The pin
covers the header and directory. The reader verifies each typed window identity
and each whole payload digest. The host authenticates the deployment, checks
type semantics and authorizes use.

Pass one complete `Uint8Array` frame (including Node Buffer views) and keep it
stable until the promise settles. The reader checks every slot, including
repeats and dormant uses. After loading, discard or reuse the input. Each
distinct blob has one private resident copy. Views retain their entire blob.

## Access

The frozen table exposes `pin`, `blobCount`, `bindingCount`, `storedBytes`,
`referencedBytes`, `referenceAt(slot)` and `lengthAt(slot)`. Calling
`resolve(slot, ref)` rechecks both identifiers and returns an immutable byte
view. Use integer JavaScript numbers for slots, indices, offsets and lengths.

* `count` is the window length. Both `at(i)` and `byteAt(i)` return octets.
  Bounds errors throw `RangeError` with `code` equal to `3n` for bracket
  access via `at` and `5n` for direct `byteAt`.
* `slice(offset, length)` checks against the current window (code `3n`).
  A zero-length slice at the end is valid.
* `toArray()` returns a detached copy for windows up to 1 MiB.
  `copyTo(destination)` writes into a caller's sufficiently large `Uint8Array`.

## Admission

The optional fourth argument to `load` overrides individual `GiveFrozen.defaults`
using nonnegative safe integers. Byte limits are in bytes.

| Key | Default | Format ceiling |
| --- | ---: | ---: |
| blobs | 1,024 | 4,096 |
| bindings | 65,536 | 65,536 |
| blobBytes | 16 MiB | 256 MiB |
| storedBytes | 32 MiB | 1 GiB |
| referencedBytes | 256 MiB | 256 GiB |

Count checks precede directory allocation. Metadata, policy, pin and identity
checks precede payload copies. Repeated windows count toward `referencedBytes`.
A local policy refusal raises `GiveFrozen.LimitError` with `resource`, `required`
and `limit`. Unknown keys and invalid limits raise `TypeError`. Bound incoming
frame size separately and allow memory for metadata and digest operations.
This API reads a complete frame in memory.

## Binding a scalar reader

Load `frozen.js` **before** `scalar.js` in the same realm. The second script
adds `GiveFrozen.bind` and keeps `GiveScalar.read` restricted to ordinary
inputs. An application consuming a `give freeze` directory can use this
Node example.

```js
require("./frozen.js");
require("./scalar.js");
async function openLookupReader(directory, approvedReaderPin) {
    const file = name => require("node:fs").readFileSync(require("node:path").join(directory, name));
    const source = {frame:file("table.gtb"), tablePin:file("table.sha256").toString("utf8")};
    return GiveFrozen.bind(file("reader.json"), source, approvedReaderPin);
}
```

Pass the **independently approved reader pin**. The directory contents,
including `table.sha256`, are untrusted. Use the original UTF-8 bytes of
`ScalarPlan.Write()` with no added newline or JSON reserialization.
`GiveFrozen.openReader` verifies the commitment and table before `bind`
validates the scalar graph. The SHA-256 commitment covers length-prefixed
UTF-8 `give.frozen.reader.v1`, plan bytes and raw table digest, then slot
count and each length-prefixed raw reference ID and type digest in order.
All lengths and the count are unsigned little-endian 32-bit integers.

The second argument may also be a table already verified by `GiveFrozen.load`.
The optional fourth argument accepts scalar options such as `{proof:false}`
and, when loading a frame, a `limits` object for table admission. Bound
incoming sizes before reading files. Each successful binding returns a
reusable synchronous function. For Lookup, `run([65536n])` returns `1n`.

Every bytes leaf of the single parameter takes one raw slot, including
unused leaves. A parameter can be bytes or a record with bytes. Remaining
leaves form the frozen `run.inputs` type list in depth-first declaration
order. Pass one array of [scalar values](Scalar.md) for these numeric,
bit, character or Boolean arguments. All entries are validated on each
call. Use `run()` when no dynamic arguments remain.

The reader admits pure plans, including root `IterateBytes` calls.
Frozen values may pass through selection, guards, copies, recovery and
optional values. They support byte counts, indexing and slices. A bounded
`Retain` produces owned bytes. Retaining more than 1 MiB fails with code
`5n`. Admission checks dormant paths and rejects raw escape or unsupported
uses. Both proof modes account for large frozen windows.

### Byte loops

A loop reads one octet at a time from an owned or frozen byte sequence
or slice. Captures are lazy. If any caller of a shared step supplies a
frozen capture, all uses of that parameter must be safe for frozen data.
This check includes dormant calls and branches. The seed and the next
state must be owned. A step may retain a bounded slice for that purpose.
Nested iteration, count or text iteration, lazy loop state and folds are
outside this reader.

Pass `maxIterations`, `signal` (an AbortSignal) and `observeIteration`
as optional binding options. Each call starts with a fresh visit quota
shared across its loops. The observer receives `{step, phase, visits, count}`.
The phases are `open`, `visit` and `close`. The count is the entire window
length. Both `continue` and `break` consume one visit. A break leaves the
remaining octets unread. Quota exhaustion, cancellation and observer
errors propagate through language recovery.

## Checks

From the source root run `node Experiments/PipelineJS/frozen-check.cjs`.
The test encodes its own fixtures and re-pins malformed directories. To
compare with the .NET FrozenTableChecks output and create a self-contained
browser probe, supply the captured stdout and a fresh HTML path.

```sh
node Experiments/PipelineJS/frozen-check.cjs checks.log probe.html
```

The comparison covers the full five-slot frame and the pins, reference IDs
and read sums of the 4 MiB and 16 MiB fixtures. Open the page in a Web Crypto
context and check for `PASS GIVETB01` on the five-slot probe.

Run `node Experiments/PipelineJS/frozen-loop-check.cjs` for byte iteration,
shared captures, failure handling and large-window arithmetic checks.

Run `node Experiments/PipelineJS/frozen-reader-check.cjs` for the binding
tests, including two fixed .NET reader pins and an escaped text constant.
With the frozen CLI available, also run the independent page checks.

```sh
d=$(mktemp -d)
./give freeze examples/tables/Lookup.gv "$d/lookup"
node Experiments/PipelineJS/frozen-reader-check.cjs "$d/lookup"
```
