# Keep the latest meter reading

A meter has a saved reading of 42 at minute 15. A nonnegative input supplies a second reading at minute 30. A negative input means the meter did not report. Zero is a valid reading.

[History.gv](History.gv) and [Station.gv](Station.gv) form one library named `Readings`. Station owns the private `Reading` record. History imports [Series](../../../Experiments/ArrayExamples/Series.gv) and walks its stored values with a private helper.

```give
private T LastOr<T>(Series<T> samples, T fallback) {
    var latest = fallback;
    foreach (T sample in samples.values) {
        latest = sample;
    }
    return latest;
}
```

Station calls `LastOr<Reading>` with the updated series and an empty-history fallback. Only `Latest` and `Minute` are public. [Display.gv](Display.gv) imports just `Readings`. The linker still needs both modules to check the exact version of `Collections` used by the library.

## Build a display

From the checkout root with the [preview tools](../../../Experiments/DeveloperPreview/README.md) built, run the following in one shell. The two pins identify the files built from the sources in this checkout. A changed library needs a fresh review of its pin and a rebuild of its dependents.

```sh
d=$(mktemp -d)
p=examples/collections/readings
series=d1d7dd399c112d5efadecef9003c458c98e6677682bf86fd9eefc0895e4d5335
readings=ed42674457e3ef7e8df61017e556816106346375f449c6ebcff582bf4d3f454c
./give pack Collections Experiments/ArrayExamples/Series.gv > "$d/series.json"
./give pack --module "$d/series.json" "$series" Readings \
    "$p/History.gv" "$p/Station.gv" > "$d/readings.json"
./give link --module "$d/series.json" "$series" \
    "$d/readings.json" "$readings" "$p/Display.gv" > "$d/display.json"
./give serve "$d/display.json" --scalar Display.main --checked <<'INPUT'
{"id":"offline","entry":"Display.main","args":["-1"]}
{"id":"online","entry":"Display.main","args":["0"]}
INPUT
```

Expect `42` for `offline` and `0` for `online`. Removing the `--module` argument from the link leaves a missing `Collections` dependency.

## Offer both readings and timestamps

Build a service from the same two files. Each request selects one entry.

```sh
./give package --entry Readings.Latest --entry Readings.Minute \
    --module "$d/series.json" "$series" "$p/Station.gv" "$p/History.gv" > "$d/service.json"
./give serve "$d/service.json" --workers 2 <<'INPUT'
{"id":"saved","entry":"Readings.Minute","args":["-1"]}
{"id":"new","entry":"Readings.Minute","args":["99"]}
{"id":"value","entry":"Readings.Latest","args":["99"]}
INPUT
```

Match replies by ID. Expect `15` for `saved`, `30` for `new` and `99` for `value`. Each call starts from the same saved reading. These entries do not persist changes between requests.

## Edit the library

The [VS Code walkthrough](../../../Experiments/Editor/README.md#follow-a-helper-across-files) shows how to follow `LastOr` across files, run with an unsaved change and use the two modules with only Display open.

The [command checks](../../../Experiments/ExpressionChecks/peer_sources.py) compare both source orders, build a package using only sealed libraries and the display source, and replay the service and display on both execution paths.
