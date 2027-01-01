# Move a meeting without losing the original

A meeting occupies `[2, 5)`. Move it to start at 8 while keeping its length. The result must show both `[2, 5)` and `[8, 11)`. Their overlap is zero. Changing the start of the old meeting first would briefly create `[8, 5)`, which violates the contract on [Period](Periods.gv).

The [CLI](Move.gv) and [service](Agenda.gv) use one ordinary function. It computes the length from the original and passes both replacement endpoints to the same constructor.

```gv
private Period Move(Period original, long start) {
    var length = original.end.ticks - original.start.ticks;
    return FromTicks(start, start + length);
}
```

## Run the CLI

From the repository root, pack [Instant](Instants.gv) and [Period](Periods.gv) together. Keep the shell variables for the following examples. The pin is the SHA-256 of the exact module bytes in this checkout.

```sh
d=examples/periods
work=$(mktemp -d)
./give pack Incursa.Time "$d/Instants.gv" "$d/Periods.gv" > "$work/time.json"
pin=$(python3 -c 'import hashlib,sys; print(hashlib.sha256(open(sys.argv[1],"rb").read()).hexdigest())' "$work/time.json")
./give link "$work/time.json" "$pin" "$d/Move.gv" > "$work/move.json"
printf '%s' '{"type":"Request","fields":{"start":"2","end":"5","newStart":"8"}}' |
    ./give run-plan "$work/move.json" -
```

Expect this result. The wire uses decimal strings to preserve signed integers. Change `newStart` to `"4"` to get an end of 7 and one shared tick.

```json
{"type":"Change","fields":{"oldStart":"2","oldEnd":"5","newStart":"8","newEnd":"11","shared":"0"}}
```

## Get all five fields in C#

With .NET 10 and the same `work` directory, generate a DLL from the linked plan. Choose a fresh output directory for each build.

```sh
./give build-record "$work/move.json" "$work/change"
dotnet run --project Experiments/RecordConsumer -c Release -p:KernelDir="$work/change"
```

The [C# consumer](../../Experiments/RecordConsumer/Program.cs) prints `Change(2, 5, 8, 11, 0)`. Both `Request` and `Change` come from the DLL. One call computes the whole change, including the overlap.

```csharp
using Give.Generated;
using Give.Generated.Values;

var request = new Request(start: 2, end: 5, newStart: 8);
int status = Records.Run(request, out Change change);
if (status != 0) throw new InvalidOperationException($"Move failed with status {status}.");
Console.WriteLine($"The new end is {change.newEnd}. Shared ticks = {change.shared}.");
```

Try `newStart: 4` for one shared tick. An inverted period gives status 4 and clears the entire output. Always check the status before reading fields. To use this in your own project, copy the [assembly reference](../../Experiments/RecordConsumer/RecordConsumer.csproj) and set `KernelDir` to the absolute path of the generated directory. See the [record export limits](../../Experiments/NumericHost/README.md#typed-record-results-in-net).

## Run both service calls

```sh
./give package --module "$work/time.json" "$pin" "$d/Move.gv" "$d/Agenda.gv" > "$work/agenda.json"
./give inspect-route "$work/agenda.json" Planner.Finish
./give serve "$work/agenda.json" --checked < "$d/move.jsonl"
```

Look for the call to `Planner.Move` under the Boolean guard. The `if` supplies one of two valid period values. Reading `selected.end.ticks` requires the chosen period and its checks. The [seven requests](move.jsonl) make the difference visible.

| Request | What should happen |
| --- | --- |
| `move` | Finish at 11. |
| `overlap` | Share one tick. `Shared` calls the same `main` as the CLI and projects `shared` from the resulting `Change`. |
| `empty` | An empty meeting stays empty. |
| `decline` | Finish at 5. The proposed negative tick is a valid signed integer. No new instant is needed. |
| `accept` | The same negative tick now fails the instant contract. |
| `inverted` | Declining the change still requires the original meeting to be valid. |
| `past-limit` | The new start is valid. The calculated end exceeds the permitted instant range. |

A malformed argument cannot use this guard to bypass host validation. For instance, `"9223372036854775808"` exceeds the signed 64-bit input range and causes `InvalidRequest` even on the declined branch. With a selected start of `"9223372036854775807"`, the input fits but the instant contract fails before the end calculation.

## Try a two-step change

Copy the four sources into a separate directory. This also gives the editor a package of open files without adjacent CLI manifests.

```sh
mkdir "$work/edit"
cp "$d/Instants.gv" "$d/Periods.gv" "$d/Move.gv" "$d/Agenda.gv" "$work/edit/"
```

In the copy of `Move.gv`, replace the last line of `Move` with these two lines.

```gv
var first = Period(Instant(start), original.end);
return FromTicks(first.start.ticks, start + length);
```

```sh
./give package "$work"/edit/*.gv > "$work/two.json"
./give serve "$work/two.json" < "$d/move.jsonl"
```

The `move` case now fails with `Contract`. The intermediate period has to be valid before the code can use `first.start`. The `overlap` case still works. Undo the edit. The proposed `with` spelling in [R06](../../Experiments/LanguageBreadth/Surface.md) would need to preserve the single-construction behavior. It is still a syntax proposal.

In the [development extension](../../Experiments/Editor/), open the four copies in Auto and choose **Give: Bind Open Package**. Request completion on `Move` in the true arm of `Finish`. Follow `Move` to the other file, `end` to `Period` and `ticks` to `Instant`. Replace `newStart` in that call with `accept`. The editor should report `MS5108` on the Boolean argument. Undo to restore navigation.

## Why an imported result behaves differently

Use the exact same [Window.gv](Window.gv), module and pin with both commands. The last command is an intentional rejection.

```sh
./give link "$work/time.json" "$pin" "$d/Window.gv" > "$work/window.json"
printf 25 | ./give run-plan "$work/window.json" -
./give package --module "$work/time.json" "$pin" "$d/Window.gv"
```

`link` builds one application. It can publish the complete validated period containing instants 25 and 125. The [package binder](../../Compiler/DataCompiler.Package.cs) instead checks which types a namespace can expose in its public signatures. It currently accepts built-ins and the namespace's own public records. `Window.gv` returns a record owned by `Incursa.Time` from the `Calendar.Tools` namespace. The package check reports `GV4011` on `Period`. Its visibility rule applies before deciding which functions a host can call.

`Move.gv` keeps the imported record in a private helper. Its public `Request` and `Change` belong to `Planner`. Code in a second namespace importing `Planner` may call `main` and inspect the result. It cannot call `Move`. Within the same namespace, `Agenda.gv` can call both. Only `Planner.Finish` and `Planner.Shared` take and return built-in values and become request entries. A host cannot call `Planner.main` just because its source declaration is public.

**Open design question.** Should a namespace be allowed to expose an imported public type without changing its identity? Preserve its original owner, exact dependency, validator and nested layout. Treat access by another source file and eligibility for a host entry as separate decisions. Today the [tests](../../Experiments/LanguageBreadth/periods.py) pin the existing behavior of each path.

## Inspect the retained program

```sh
./give model owned "$work/agenda.json" "$work/agenda.gasm"
./give model owned "$work/agenda.gasm" "$work/agenda.gmb"
./give model owned "$work/agenda.gmb" "$work/restored.json"
./give serve "$work/restored.json" < "$d/move.jsonl"
```

Look for the private `Planner.main` in the [assembly](../../Experiments/ModelLanguage/Owned.md). Here `private` means the body is internal to the executable package. The source binder has already resolved its callers. The model retains qualified local type identities and validation bodies. The compiler verified the module pin at the source boundary. The retained program has no live dependency on the module file. Keep the original module and its pin for any future build.

Run `python3 -B Experiments/LanguageBreadth/periods.py` for both execution modes, the [independent JavaScript reader](../../Experiments/LanguageBreadth/periods.cjs), visibility, input limits, swapped file order, the two-step change and both round trips. The script uses only local files and programs.
