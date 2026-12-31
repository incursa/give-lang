# Shared time in two periods

[Instants.gv](Instants.gv) and [Periods.gv](Periods.gv) implement a subset of
[Incursa.Types](../../Experiments/IncursaTypes/). An instant is a UTC tick in the
DateTime range. A period includes its first tick and excludes its end. Two
periods with touching endpoints share zero ticks. The application computes
the duration of an overlap without local calendar conversion. Its transport
uses decimal strings for integers.

Run from the repository root with .NET 10, Python 3 and a POSIX shell.

```sh
mkdir -p tmp
d=examples/periods
./give pack Incursa.Time "$d/Instants.gv" "$d/Periods.gv" >tmp/time.json
pin=$(python3 -c 'import hashlib; print(hashlib.sha256(open("tmp/time.json","rb").read()).hexdigest())')
./give link tmp/time.json "$pin" "$d/Intersection.gv" >tmp/intersection.json
printf '%s' '{"type":"Query","fields":{"start":"2","end":"12","otherStart":"5","otherEnd":"14"}}' |
    ./give run-plan tmp/intersection.json -
```

Expect `"7"`. Reverse the endpoints of either period and the application
fails its requirement. Change the call in [Intersection.gv](Intersection.gv)
to `Later(q.start, q.end)` and linking fails because the helper is private.
Use a separately reviewed SHA-256 pin for a distributed module.

[Publish the same program for JIT, Native AOT and standalone WebAssembly](../../Experiments/NumericHost/).
To exercise a nested handoff with the pin above, run the following commands.

```sh
./give link tmp/time.json "$pin" "$d/Window.gv" >tmp/window.json
./give link tmp/time.json "$pin" "$d/Length.gv" >tmp/length.json
printf '25' | ./give run-plan tmp/window.json - | ./give run-plan tmp/length.json -
```

Expect `"100"`. The first program publishes a Period containing two Instant
records. The second checks both Instants and the order of the endpoints
before computing duration. The [record tests](../../Experiments/RecordInputChecks/)
include malformed and stale input controls.

[Move a meeting](Reschedule.md) to see an immutable update, a failed intermediate record and two uses of the same library. It also shows why the linked CLI can return a `Period` when that exact public signature fails package validation.

## Run the same module in a long-lived service

Keep `d`, `pin` and `tmp/time.json` from the first example. The package command verifies the exact module bytes. The service does not need access to the module or sources after compilation.

```sh
./give package --module tmp/time.json "$pin" "$d/Calendar.gv" "$d/Booking.gv" >tmp/calendar.json
./give inspect-route tmp/calendar.json Calendar.Api.Book
./give serve tmp/calendar.json --calendar <"$d/requests.jsonl"
./give serve tmp/calendar.json --calendar --checked --workers 4 <"$d/requests.jsonl"
```

[Calendar.gv](Calendar.gv) exposes overlap, containment and duration. [Booking.gv](Booking.gv) adds conditional admission and publication to the same namespace. Send [one JSON request per line](requests.jsonl). With multiple workers use the returned `id` for correlation. Leave stdin open to send more requests. The default runner uses proofs, and `--checked` retains all dynamic checks.

| Request | Result | Observed calls | Publication |
| --- | --- | --- | --- |
| overlap | `"7"` | none | none |
| edge | `false` at the exclusive end | none | none |
| length | `"10"` | none | none |
| accepted | `"7"` | Admit, Publish | 7 |
| bad-range | Contract | Admit | none |
| denied | `"-1"` | Admit | none |
| cancelled | Cancelled | Admit | none |

In the inspected booking plan, admission at slot 5 supplies the guard at 6. Slot 9 declares an optional read. It still needs a valid binding, but `Quote` never requests that argument. Slot 11 requires the guard, the computed ticks and the successful settlement of the previous operation on `calendar`, slot 5. The result at 14 does not use the acknowledgement. Roots 14 and 11 both have to settle. An admission failure, rejected interval or cancellation cannot leave a publication in this host.

The optional [calendar host](../../Experiments/RequestHost/) supplies test capabilities. A caller's policy string is a fixture. The application does not authenticate requests or store bookings durably. Run `python3 -B Experiments/RequestHost/preview.py` for checked, proof-guided, parallel and recovery tests against the CLI and a separate interval oracle.

## Book by duration

The [timed service](TimedBooking.gv) combines two kinds of library. The [calendar parts](DurationParts.json) parse text into an owned `FixedDuration`, report a [typed failure](CheckElapsed.gv) or print a canonical month. [Calendar.gv in the BCL](../../Experiments/TypesBcl/Calendar.gv) implements those operations in Give using UTF-8 bytes, a bounded fold and checked arithmetic. The service passes the duration to a private helper and uses the same pinned `Instant` and `Period` library as the CLI. Only the service has authority to request publication.

```sh
./give compose "$d/DurationParts.json" >tmp/elapsed.json
printf PT1S | ./give run-entry tmp/elapsed.json Elapsed.ParseElapsed -
./give package --library tmp/elapsed.json --module tmp/time.json "$pin" \
    "$d/Calendar.gv" "$d/Booking.gv" "$d/TimedBooking.gv" >tmp/timed.json
./give inspect-route tmp/timed.json Calendar.Api.BookFor
./give serve tmp/timed.json --calendar <"$d/timed.jsonl"
```

One second is 10,000,000 ticks. [The first request](timed.jsonl) starts at 10 and the available period starts at 20. The overlap is 9,999,990 ticks. The second request publishes 10,000 ticks. `P1M` is a calendar month and fails the fixed-duration contract. Denial skips the same malformed input. `Validate` observes a typed result and returns its code as data. The three examples yield 0 for success, 4 for contract failure and 1 for overflow. `BillingMonth` formats `2026-4` as `2026-04`.

The [duration grammar](../../Experiments/TypesBcl/) allows negative components. A negative total passes parsing but fails the ordered-period check. The end tick can also overflow or fall outside the supported calendar. All three failures prevent publication. The independent [JS check](../../Experiments/RequestHost/calendar.cjs) runs the three pure scalar parts. The retained package, scheduling and publication run on .NET.
