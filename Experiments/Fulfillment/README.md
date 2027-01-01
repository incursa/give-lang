# Fulfill an order with two pending lookups

[Orders.gv](Orders.gv) validates a binary order and computes a price.
[Api.gv](Api.gv) requests stock and unit price. Only a valid order with enough
stock reaches the ordered `Publish` operation. [Gateway.gv](Gateway.gv) lets
the host check the original request identity before looking up a receipt.

The example supplier keeps all state in one process. It makes no network calls.
You can try an ordinary submission, lose a reply, and inspect a held request in
VS Code. The [language contract](../DeveloperPreview/Async.md) explains which
calls may start, how failures compete and what cancellation guarantees.

## Build the example

Run from the checkout root with the .NET 10 SDK, Python 3.10 or later and
Node.js 22 or later. Choose a new directory under `tmp`. The generator refuses
to overwrite a previous experiment.

```sh
sh Experiments/Fulfillment/verify.sh
python3 -B Experiments/Fulfillment/check.py --out tmp/fulfillment
tool=Experiments/LocalRequests/bin/Release/net10.0/GiveLocalRequests.dll
app=tmp/fulfillment/application.json
```

The verification script builds the local tools, runs the compiled examples
and checks the three-integer quote on the checked, JIT and Wasm hosts.
The second command saves the source files, adjacent project manifests,
pinned libraries and application models used below.

## Submit and check a receipt

```sh
dotnet "$tool" "$app" <<'END'
submit AAAAAAAAABEABwAD
status 17
submit AAAAAAAAABEABwAD
END
```

The frame carries order 17, SKU 7 and three units. The supplier has five
units at 9 cents each. The first result is `{"result":"101"}`. Status shows
the original order, the 27-cent charge and receipt `101`. Repeating the same
order returns that receipt. Changing SKU or units while keeping this ID
produces `DifferentOrder`.

The command format is one ASCII line per request, terminated by LF or CRLF.
Submit uses canonical base64 for exactly 12 bytes. The first eight bytes are
a positive signed 64-bit operation ID. Two positive unsigned 16-bit values
follow for SKU and units. All three fields are big-endian. IDs and receipts
travel as decimal strings in replies to preserve their full range. A shortage
returns `-1` without publishing. A zero price still earns a receipt.

## When a reply goes missing

```sh
for mode in --lose-reply --drop-write
do
    dotnet "$tool" "$app" "$mode" <<'END'
submit AAAAAAAAABEABwAD
status 17
submit AAAAAAAAABEABwAD
reconcile 17
status 17
END
done
```

| Observation | `--lose-reply` | `--drop-write` |
| --- | --- | --- |
| First response | `OutcomeUnknown` | `OutcomeUnknown` |
| Status before reconciliation | `Unknown` | `Unknown` |
| Duplicate while uncertain | `MissingReceipt` | `MissingReceipt` |
| Reconcile with supplier | `Confirmed` with receipt 101 | `Unknown` |
| Number of publication attempts | 1 | 1 |

An absent receipt cannot prove a write failed. Query the original receiver
by operation ID. A later quote or a debugger event cannot confirm the
outcome. [OrderService](Host/OrderService.cs) reserves the ID before either
read, rejects conflicting or concurrent use, checks the receipt against the
original payload and charge, and keeps up to 4,096 reservations by default.
It rejects another new ID when full. **Exiting discards this journal and the
supplier's receipts.** A production receiver needs durable storage and a
recovery policy across restarts.

## Inspect a held request in VS Code

Use desktop VS Code 1.85 or later with .NET 10 on PATH, a trusted local
checkout and the matching Give extension. The walkthrough uses the fixed
`Give.Fulfillment.Local` host bundled with that extension. Its only grants
are `Available` and `UnitPrice` reads and the ordered, in-memory `Publish`.
The host verifies the saved source, manifests, both library pins and compiled
model before admitting order 17. A binding alone grants no provider access.

1. Open the checkout root. In Auto mode, open `tmp/fulfillment/Api.gv` and
   `tmp/fulfillment/Gateway.gv` in separate tabs. Keep both saved and open.
2. Run **Give: Bind Library Consumer**. Choose **Add pinned modules** and
   select `binary.json` and `orders.json` from that same directory. Supply
   the matching pins below. For the record entry enter
   `Fulfillment.Gateway.InspectOrder`. Select exactly the two open sources.
3. In `Api.gv`, Go to Definition on `Charge` opens the pinned library. Return
   to `Api.gv`, run **Give: Debug Local Request**, and choose
   **Hold two lookups for SKU 7, 3 units. Publishing needs separate approval.**
   Cancel is the default.
4. Inspect **Providers** and the logical occurrences in Call Stack. Both
   lookups should be pending at their own source expressions. They are peers.
   **Request** shows the current event. **Publication** shows the current
   journal, independently of the selected event.
5. Run **Give: Cancel Local Request**. Stock reports cancellation while
   price is still pending. Run **Give: Finish Local Cleanup** to let
   the price reply arrive. The request ends canceled. Publication is absent.
   Step Back shows the late settlement. Continue returns to the end of the
   recorded history. Neither control invokes a provider.
6. Stop inspection. Start another held request and explicitly choose
   **Give: Resolve Local Request…** followed by **Allow one in-memory
   publication**. This releases the reads and records one local receipt. The
   journal stays confirmed when you step back to a time before publication.

| Library | Expected SHA-256 |
| --- | --- |
| `binary.json` | `23f34ba9ebad76226f4bbcead7c4a7b0cd73a4d1172e83dc7cbfa18c45425dea` |
| `orders.json` | `5a71b0dde17fd70f6dcd70904cb2705a1e61da0e2a332e987d232f6007ed0591` |

Stop or detach during a hold requests cancellation and drain. Work may
continue while the host cleans up. Disconnection cannot establish a write
outcome. The command is a one-use launch for this saved example. No
`launch.json`, arbitrary process or remote attach is supported. Opening the
source in ordinary Run does not give the runner these grants.

Locations use a unique direct provider call in the same compiled body.
Ambiguous or stale locations remain unmapped. Editing a member or changing
a pin withdraws locations and blocks publication for the rest of that
session, even if you restore the bytes. You can still cancel and finish
cleanup. Stop and bind a fresh project before trying again. A capped log
shows only its recorded prefix and cannot support full replay.

### Isolated desktop checks

From source, `sh Experiments/Editor/build.sh` builds the development extension
and runs its component checks. `sh Experiments/Editor/tests/localRequestDesktop.sh`
runs that extension in a disposable VS Code profile. For a matching packaged
kit, use `python3 -IB Experiments/Editor/tests/packaged.py /path/to/extension.vsix`.
It verifies the extracted tools and runs in separate restricted and trusted
test profiles. The trusted case loads the extension from the VSIX and counts
four orders and four [shipping quotes](../ShippingQuote/README.md).
Both tests use separate profiles and leave your installed profile alone.

## Which artifacts can run where?

| Artifact from `check.py` | Entry points and host |
| --- | --- |
| `application.json` | Submit and InspectOrder on the dedicated .NET host |
| `service.json` | Submit and Quote used for controlled provider tests |
| `pure.json` | Validate and Quote on the request service without external providers |
| `portable.json` | Binary frame plus supplied stock and price on the scalar runner |
| `numeric.json` | Integer quote on the checked host, CIL JIT, Native AOT or standalone Wasm |

The numeric artifact receives `units,stock,price` and returns the charge.
It has no I/O capability. To check Native AOT separately with the platform
toolchain and matching runtime packs, use a new output directory.

```sh
./give publish tmp/fulfillment/numeric.json aot tmp/fulfillment/compiled
python3 -B Experiments/Fulfillment/targets.py --plans tmp/fulfillment --aot tmp/fulfillment/compiled
```

See [native linking requirements](../NumericHost/README.md). A local build
may depend on libraries installed on the build machine.
