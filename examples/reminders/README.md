# Schedule one reminder from pasted text

A user pastes `PT1S` twice. Schedule one reminder one second after the start. A blank paste turns reminders off. An explicit `PT0S` schedules one immediately. Two different lines leave the request unresolved and publish nothing.

[ReadDelay.gv](ReadDelay.gv) handles the paste. [Schedule.gv](Schedule.gv) uses it for a preview and an admitted write. Try either from the repository root with the [Give prerequisites](../../Experiments/DeveloperPreview/README.md).

## Read a delay

Keep the shell variables for the next step.

```sh
set -eu
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/reminder.XXXXXXXX")
app=examples/reminders
./give compose "$app/Parts.json" > "$work/delays.json"
printf ' PT1S \nPT1S\n' | ./give run-entry "$work/delays.json" Reminders.ReadDelay -
./give inspect-entry "$work/delays.json" Reminders.ReadDelay
```

Expect this record before the inspection output. The integer strings preserve every tick in a JSON reader.

```json
{"type":"Delay","fields":{"supplied":true,"error":"0","ticks":"10000000"}}
```

[Parts.json](Parts.json) connects the source to the [calendar library](../../Experiments/TypesBcl/Calendar.gv). The parser handles [fixed elapsed time](../../Experiments/TypesBcl/README.md) in units of 100 nanoseconds. `PT1M` means one minute. `P1M` needs a calendar month and is rejected here.

Try replacing `Distinct(entries)` with `entries` in a copy. The first command still compiles, but the duplicate paste becomes a two-line duration and returns error 4. Restore the call and try `pt1s` and `PT1S` on separate lines. Each parses alone. Together they are distinct because duplicate removal happens before parsing and compares the trimmed strings exactly.

Two calls to `Resolve` make the difference between missing input and failed parsing visible. The first selects `NoReminder()` for an absent string. The second selects `Rejected(int code)` for a failed duration. Swap the handlers and the compiler reports `GV2013`. The two callbacks have different arguments.

## Preview and schedule

The [instant](../periods/Instants.gv) and [period](../periods/Periods.gv) module is pinned to the exact bytes of this version. A changed module requires deliberate review of its new identity.

```sh
time=examples/periods
pin=704b19c4f8ab23ae25c839fa4b5ca59ca8a8345679780215f5be07182d340548
./give pack Incursa.Time "$time/Instants.gv" "$time/Periods.gv" > "$work/time.json"
./give package --library "$work/delays.json" --module "$work/time.json" "$pin" \
    "$app/Schedule.gv" > "$work/service.json"
./give inspect-route "$work/service.json" Calendar.Api.Schedule
./give serve "$work/service.json" --calendar --checked < "$app/requests.jsonl"
./give serve "$work/service.json" --calendar --workers 4 < "$app/requests.jsonl"
```

Use the `id` in [requests.jsonl](requests.jsonl) to match replies with four workers. The checked run uses a single worker by default.

| Request | Result | Calls and publication |
| --- | --- | --- |
| `check` | `ready` | Preview calls no provider. |
| `blank` | `off` | Admission only. |
| `now` | `scheduled` | Admit, Header, Publish. Commit tick 25. |
| `later` | `scheduled` | The repeated second adds 10,000,000 ticks once. Commit 10,000,025. |
| `mixed`, `past`, `too-big` | `error 4`, `past`, `error 1` | Admission only. These are a bad duration, a negative delay and parser overflow. |
| `no-start`, `too-late` | `InvalidValue`, `Contract` | Admission and read. A missing header or invalid end tick prevents the write. |
| `no`, `cancelled` | `denied`, `Cancelled` | Admission returns false or cancels. No calendar read or write. |

The [host](../../Experiments/RequestHost/) validates the request envelope before the program runs. `Header` parses the start only when requested. The instant contract permits 0 through 3,155,378,975,999,999,999. A successful write is staged in memory until the invocation succeeds. The receipt sequence is local to this process.

### Check a rebuilt service

Use the same `work` and `app` as above. Preview needs no provider. Schedule has three requests named Admit, Header and Publish. Inspect both reports. The commands below assume this is the revision you reviewed.

```sh
./give inspect-effects "$work/service.json" Calendar.Api.Preview
./give inspect-effects "$work/service.json" Calendar.Api.Schedule
./give inspect-effects "$work/service.json" Calendar.Api.Preview --contract > "$work/preview-ceiling.json"
./give inspect-effects "$work/service.json" Calendar.Api.Schedule --contract > "$work/schedule-ceiling.json"
./give serve "$work/service.json" --calendar --checked \
    --ceiling "$work/preview-ceiling.json" --ceiling "$work/schedule-ceiling.json" \
    < "$app/requests.jsonl"
```

Keep those files when rebuilding the service. An edit that introduces a new host operation or allows a dormant call to run fails startup. Try omitting either file. The host rejects an incomplete review before it reads any requests. Keep `--calendar` in place to bind the providers. The [contract](../../Experiments/EffectChecks/README.md) records possible operations. Each request still follows its own demand and admission policy.

### Follow the decision

In `inspect-entry`, `Reminders.ReadDelay` calls `Delay.Decode`. The [source](ReadDelay.gv) uses `Optional` to keep an absent paste out of the parser. In the composed model the first `OptionalValue` carries text. The byte fold over `DurationStep`, the result error and the long payload all depend on the supplied-input guard. A zero payload alone cannot tell absence, rejection and immediate scheduling apart.

In `inspect-route`, find `Reminders.ReadDelay` under the admission guard. Both `Header` and `Publish` also require a ready delay. `Publish` follows `Admit` on the calendar resource and is a completion root. The function can return `"scheduled"` without reading its acknowledgement, yet successful completion still requires that write. Change just that return to `return FormatInt(1 / Narrow(acknowledgement));` in a copy. The host acknowledges with zero. The selected call now reaches `Publish` and fails with `DivisionByZero`, so no staged tick becomes visible.

## Edit the entire application

Use the [Give extension](../../Experiments/Editor/README.md) from this checkout in a trusted local workspace. Keep [Parts.json](Parts.json) and all five source tabs open. Use Give language mode and Auto for the sources.

1. Open [ReadDelay.gv](ReadDelay.gv), [Calendar.gv](../../Experiments/TypesBcl/Calendar.gv), [Schedule.gv](Schedule.gv), [Instants.gv](../periods/Instants.gv) and [Periods.gv](../periods/Periods.gv).
2. Run **Give: Bind Open Application**. Pick `Parts.json` and select the five sources. You can also check the parser alone by selecting just `ReadDelay.gv` and `Calendar.gv`.
3. In `Schedule` follow `ReadDelay` to `main` and `delay.supplied` to its field. In `ReadDelay` follow `TryParseFixed` to the calendar library. Try completion at `DurationStep` in `FoldBytes`.
4. Replace `tail` in `FoldBytes(tail, …)` with `false`. The editor reports `MS5108` in the library. It withdraws imported definitions while the application is invalid. Undo to restore them.
5. Editing the application manifest detaches the group. Bind it again to accept the new selection. **Give: Detach Open Package** returns to individual projects.

The editor checks open sources. Use the CLI above for pinned artifacts and service execution. Run `python3 -B Experiments/LanguageBreadth/reminders.py` for the [parser and request checks](../../Experiments/LanguageBreadth/reminders.py), including the [independent JavaScript reader](../../Experiments/LanguageBreadth/reminders.cjs), the edits, cancellation and the failed publication.
