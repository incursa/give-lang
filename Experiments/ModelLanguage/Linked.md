# Take the parser with the application

A [reminder](../../examples/reminders/README.md) needs its duration parser. A list of entry bodies alone loses the parser's byte fold, private state and typed output. The experimental `linked` profile carries the complete checked package. It also works without Give source. [Quota.gasm](examples/Quota.gasm) was written by hand. [Python](author.py) builds the same program directly from bytes.

## Run a model with two routes

Start in the repository root with .NET 10 and Python 3.10+. Each conversion creates a new file. Run these blocks in the same shell.

```sh
set -eu
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/linked.XXXXXXXX")
lab=Experiments/ModelLanguage
python3 -B "$lab/author.py" --quota > "$d/python.gmb"
./give model linked "$lab/examples/Quota.gasm" "$d/quota.gmb"
cmp "$d/python.gmb" "$d/quota.gmb"
./give model linked "$d/quota.gmb" "$d/quota.json"
./give model linked "$d/quota.json" "$d/read.gasm"
printf '%s\n' '{"id":"a","entry":"Quota.Count","args":["1"]}' \
  '{"id":"b","entry":"Quota.Project","args":["2"]}' |
  ./give serve "$d/quota.json" --checked
```

`Count.Advance` starts at 2,147,483,646 and adds one per iteration. `Quota.Count` passes the resulting record to a second library part. `Quota.Project` reads its field in the entry itself. Request a returns 2,147,483,647. Request b reaches the same checked limit on the second addition and fails with `Overflow`. No provider is involved. The ascending pin bytes are a synthetic record identity for the example.

Edit the seed in the regenerated listing. The same count now fits. A different pin on just the consumer makes the handoff invalid before either entry can run.

```sh
sed 's/2147483646/-2/' "$d/read.gasm" > "$d/edit.gasm"
./give model linked "$d/edit.gasm" "$d/edit.json"
printf '%s\n' '{"id":"b","entry":"Quota.Project","args":["2"]}' |
  ./give serve "$d/edit.json"
sed 's/input "00/input "ab/' "$d/read.gasm" > "$d/wrong.gasm"
if ./give model linked "$d/wrong.gasm" "$d/wrong.json"; then exit 1; fi
test ! -e "$d/wrong.json"
```

The edit returns 0. The [second hand-written example](examples/Share.gasm) splits twelve items. With zero people, one route reports absence without running a division. Two routes report typed division failure with no payload. Others recover with twelve. A nested shipment has two leaves under `contents`. The scalar part reads leaf 2, while the entry reads the direct member `count`. Both yield the recovered share.

## Reopen a complete service

The [service exercise](linked.py) builds fresh checked applications, tests both encodings in each direction, removes the temporary parser inputs and checks requests against the restored packages. It leaves the library definitions **inside** the application. Use the same shell as above.

```sh
python3 -B "$lab/linked.py" --keep "$d/apps"
cmp "$d/apps/schedule.json" "$d/apps/schedule-decoded.json"
./give model linked "$d/apps/schedule.gmb" "$d/reopened.gasm"
cmp "$d/apps/schedule.gasm" "$d/reopened.gasm"
./give model text "$d/apps/typed-schedule.gmb" "$d/typed.gasm"
cmp "$d/apps/typed-schedule.gasm" "$d/typed.gasm"
for app in schedule-decoded paste late-decoded typed-schedule-decoded typed-late-decoded; do
  printf '%s\n' '{"id":"p","entry":"Calendar.Api.Schedule","args":["PT1S\nPT1S"],"policy":"allow","header":"25"}' |
    ./give serve "$d/apps/$app.json" --calendar
done
```

| Program | What changes | Observed calls and result |
| --- | --- | --- |
| `schedule-decoded` | Distinct pasted lines before parsing | Admit, Header, Publish. Returns `scheduled` and commits 10,000,025 ticks. |
| `paste` | Change only `lines.distinct(%4)` to `copy(%4)` in the listing | Admit only. The two identical lines now reach the one-line check. Returns `error 4` and commits nothing. |
| `late-decoded` | A division by the zero acknowledgement follows the staged write | Admit, Header, Publish. Returns `DivisionByZero` and commits nothing. The calendar host controls the commit. |

The exercise builds both the original `--legacy-text` plans and the default [text constant](Text.md) plans. Both versions of Schedule and late failure run 979 requests per mode at both one and four workers. The checks require 173 and zero committed writes respectively. [Timed booking](../../examples/periods/TimedBooking.gv) adds a three-part library with a real record origin. Its checks cover admission, denial, failed validation, parse results, a month and two mismatched identities. These checks keep the [Period module](../../examples/periods/) pin fixed.

## What travels

[Framing and grammar](Format.md#linked-entry-extension) specify the parts, route call lists, fold bodies, port descriptors and module pins. The [scalar verifier](../Computation/ScalarPlan.cs) checks step signatures and prevents a borrowed view or private state escaping. [Composition](../Computation/ScalarComposition.cs) checks the direction and identity of every connection. The [entry registry](../Computation/EntryRegistry.cs) verifies helpers, typed handoffs and host obligations. A scalar handoff consumes its input. An ordinary helper may leave an argument untouched. Dropping the distinction changes which failures occur.

| Complete example | Normalized package bytes | Canonical UTF-8 listing bytes | Compact bytes |
| --- | ---: | ---: | ---: |
| Quota | 3,706 | 968 | 427 |
| Share | 9,506 | 2,055 | 739 |
| Schedule, legacy | 96,655 | 25,937 | 5,644 |
| Schedule, typed | 81,673 | 22,235 | 4,949 |
| Late failure, legacy | 92,857 | 25,015 | 5,460 |
| Late failure, typed | 82,164 | 22,370 | 4,965 |
| Timed booking | 168,115 | 44,109 | 9,510 |

These are artifact lengths. A smaller representation says nothing about execution cost. The package preserves the resolved computations, including dormant parts and obligations. It cannot reconstruct the original source modules, infer trust in a pin, grant access, commit a transaction or resume an active request. The [numeric](Profile.md) and [owned](Owned.md) profiles still reject embedded libraries. Choose `linked` for the original library profile and `text` for an entry or library containing a typed string constant.

## Repeat the checks

```sh
python3 -B Experiments/ModelLanguage/standalone.py
sh Experiments/ModelLanguage/check.sh
```

The [isolated check](standalone.py) uses an empty package feed without the source compiler. The [linked cases](Checks/LinkedChecks.cs) exercise both readers and both execution modes. They vary the count, seed, order, repeated calls, private step, pin, guard and completion. All 427 proper prefixes fail. Of 3,416 single-bit edits to Quota, 3,271 fail validation and 145 describe valid programs. Each accepted edit must reproduce its own bytes. Verify exact artifact identity independently when it matters.
