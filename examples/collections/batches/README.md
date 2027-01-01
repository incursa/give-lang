# Pass a report between modules

[Station](Station.gv) returns one report. Inside it, a batch holds two typed
arrays. Each reading has a time window that checks its own start and end.
[Review](Review.gv) accepts the report, corrects one reading and returns a
new report. [Office](Office.gv) uses both versions.

```give
public record Batch {
    Reading[] rows;
    Warning[] warnings;
}

public record Report {
    int revision;
    Batch batch;
}
```

## Try it from source

From the checkout root with .NET 10, run the [six cases](Office.gv.tests.json)
and try two inputs in the same terminal.

```sh
b=examples/collections/batches
set -- --package --entry Office.main --source "$b/Station.gv" --source "$b/Review.gv"
./give test "$@" "$b/Office.gv"
printf '4\n' | ./give run "$@" "$b/Office.gv" -
printf '0\n' | ./give run "$@" "$b/Office.gv" -
```

- With `4`, the original reading is `120 / 4`, or 30. The corrected reading
  is 99 and the time span is 20. The printed result is `"149"`.
- With `0`, Office only asks how many readings and warnings there are.
  Two readings plus one warning give `"3"`. The division stays unevaluated.

Try replacing `Size(original)` in the zero branch with `First(original)`.
Run the cases again. The first case should now report `DivisionByZero`.
Restore the original expression before continuing.

Another way to observe the difference is to mark `main` as `serial`.
That asks Give to finish the whole report at the assignment to `original`
before it reaches the branch. Even the count-only path now sees the failure.
Remove `serial` before packing the libraries.

## Pack the libraries separately

Keep the same terminal. Each module file describes a library. The digest
ties Review to that exact version of Station. The report itself stays a
Give value throughout the call.

```sh
d=$(mktemp -d)
batch_pin() {
    shasum -a 256 "$1" | cut -d' ' -f1
}
./give pack Station "$b/Station.gv" > "$d/station.json"
set -- --module "$d/station.json" "$(batch_pin "$d/station.json")"
./give pack "$@" Review "$b/Review.gv" > "$d/review.json"
./give test --package --entry Office.main "$@" \
    --module "$d/review.json" "$(batch_pin "$d/review.json")" "$b/Office.gv"
```

The same six cases should pass in checked and prepared execution. If you
change Station, pack it again and rebuild Review against the new digest.

[The compiler checks](../../../Experiments/ArrayChecks/BatchRecords.cs)
also use a second caller to select a warning, inspect a time window and
try competing failures. See [record arrays between modules](../../../Experiments/LanguageChecks/Modules.md#record-arrays-between-modules)
for the supported types and entry points.
