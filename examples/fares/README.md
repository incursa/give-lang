# Charge several trips with one tariff

[Trip.gv](Trip.gv) decides whether a request qualifies. Only the eligible arm calls
the [fare library](Tariff.gv). Its ordinary Give code divides the cost by the
number of rides and multiplies by the requested quantity. Neither file says
what to cache.

For one ordinary Give call over many quantities, start with
[Let Give find the stable rate in a loop](Loop.md). The host supplies
the day’s data once. Give discovers the reusable calculation itself.
[Compare saved arithmetic, pending reads and overlapping loops](Loop.md#compare-three-kinds-of-progress)
with two commands. The rest of this page covers reuse across separate
calls with an explicit binding.

## Try it

Run these commands from the checkout root with the .NET 10 SDK.

```sh
f=examples/fares
./give explain-binding --source "$f/Tariff.gv" "$f/Trip.gv" "$f/trips.json"
./give explain-binding --run --source "$f/Tariff.gv" "$f/Trip.gv" "$f/trips.json"
```

The first command compiles the program and validates all of [trips.json](trips.json).
It predicts which calculations may be shared, with **zero request executions**.
Normal build-time constant checks still apply. The second command uses one
binding for three checked calls. Follow the division from the call in
[Trip.gv](Trip.gv) line 8 to `cost / rides` in [Tariff.gv](Tariff.gv) line 4.

| Call | Result | Division | Multiplication |
| --- | ---: | --- | --- |
| Ineligible, quantity 2 | 0 | Skipped by the eligibility guard | Skipped |
| Eligible, quantity 2 | 20 | First execution gives 10 | First execution gives 20 |
| Eligible, quantity 4 | 40 | Reused 10 | Recomputed with 4 |

Each operation has its own slot. The division depends on two fixed fields.
Eligibility still controls whether it runs. Changing the quantity can change
the product, so multiplication stays per-call. Two calls to the same helper
at different source sites keep distinct slots and counts.

Try a private copy of the input. Set `rides` to `"0"`. The first request
still returns 0. The next two each attempt division and fail with
`DivisionByZero`. Multiplication has zero executions because its prerequisite
failed. Set `rides` to `"2"` and run again to get 0, 30 and 60. Every command
starts a new binding.

## Compare independent batches from the terminal

Put several input sets for one program in a single file, as in
[batches.json](batches.json). Run the first command to inspect the work
without executing any requests. Then compare the same ten calls with one
and two workers.

```sh
f=examples/fares
./give explain-binding --batches --workers 2 --source "$f/Tariff.gv" "$f/Trip.gv" "$f/batches.json"
./give explain-binding --run --batches --workers 1 --source "$f/Tariff.gv" "$f/Trip.gv" "$f/batches.json"
./give explain-binding --run --batches --workers 2 --source "$f/Tariff.gv" "$f/Trip.gv" "$f/batches.json"
```

Look at the header first. Four independent batches could make progress.
The selected limit includes the caller. **Peak active evaluations** counts
how many checked calls were in progress at once. Inspection shows zero.
With one worker expect one. With two workers either one or two is valid,
since short batches can finish before the helper starts. This measures
overlapping call lifetimes. It cannot establish simultaneous CPU use or
a speedup.

Follow `Div` in each batch. Both runs should give the same rows in file order.

| Batch | Fixed inputs | Results in order | Division attempts | Reuses | Skips |
| --- | --- | --- | ---: | ---: | ---: |
| 1 | cost 30, rides 3 | 0, 20, 40 | 1 | 1 | 1 |
| 2 | cost 30, rides 2 | 30, 60 | 1 | 1 | 0 |
| 3 | cost 30 | 20, 40 | 2 | 0 | 0 |
| 4 | cost 30, rides 0 | 0, DivisionByZero, DivisionByZero | 2 | 0 | 1 |

In batch 3 each request supplies `rides`. Both happen to supply 3, but the
division depends on a varying input. In batch 4 the division is eligible
for reuse. The guard skips it once and neither attempt succeeds, so there
is no stored quotient. Try duplicating batch 1 in a copy of the file.
Both copies perform their own first division.

For your own program, wrap the [single inputs](#explain-your-own-program)
in an object with only a `batches` array. Each element contains the actual
`fixed` and optional `calls` data. Keep paths out of the file. Pass both
`--batches` and `--workers 1` or `--workers 2` before your usual source,
module or standalone arguments. With the [saved Transit pin](#check-one-request-in-the-terminal)
you can get the machine report in the same shell.

```sh
./give explain-binding --run --json --batches --workers 2 --module "$work/transit.json" "$pin" \
    examples/fares/Trip.gv examples/fares/batches.json
```

The CLI links one verified plan and validates the whole input before running
requests. Use 1–16 batches and at most 64 calls **total** within 1 MiB.
Inspection accepts empty call lists. A run needs at least one call in each
batch. The prediction report must fit in 4 MiB in the requested format,
and the complete report in 14 MiB. If a report is too large, split the
list between batches. Splitting a batch resets its reuse history.

Each batch owns a fresh binding and runs its calls in sequence. The
[bounded map](../../Experiments/Runtime/CollectionExecution.cs) schedules
whole batches. One long batch stays on one worker. A Give failure belongs
to its call, and later calls can still succeed. No binding state crosses
batch boundaries, even for identical inputs.

### Read the multi-batch JSON

The opt-in `give.binding-batches.v1` report shares one entry, verified
plan, input and output types, source hashes, projects and library or pin
identity. `inputsSha256` covers the entire file. Compare the worker setting
separately because it is a command argument.

- `batchCount`, `callCount` and `executedCalls` separate input size from work.
  Inspection leaves `executedCalls` and `observedPeak` at zero.
- `possibleConcurrency` counts independent batches with calls, before imposing
  `workerLimit`. `observedPeak` counts only active `TraceChecked` calls.
- `batches` retains input order. The one-based `index` distinguishes equal
  objects. `batchSha256` hashes the original UTF-8 from the opening brace
  through the closing brace, including internal whitespace. Each row uses
  the same `fixedFields`, `callCount`, `predictions`, `observations` and
  `totals` as a single-batch report. Call indices restart at one.
  Resolve operation origins against the shared documents.

[Open this same comparison in VS Code](#compare-worker-limits-in-vs-code).

## Run independent rider batches

What happens if the tariff changes while another rider still has trips left?
From the checkout root, run the comparison with the .NET 10 SDK.

```sh
dotnet run -c Release --project Experiments/WorkerChecks -- --riders
```

The [host exercise](../../Experiments/WorkerChecks/RiderChecks.cs) uses
the same [Trip.gv](Trip.gv), [Tariff.gv](Tariff.gv) and [trips.json](trips.json)
as the single-rider example. It links directly from source, then packs and
reopens the library against its SHA-256 pin. The plans must match. For each
route, compare one lane with two. Each lane runs one batch at a time.

The host pauses the original rider after the fare of 20. With one lane,
the revised tariff has to wait. With two lanes, the revised rider gets
30 for the same quantity and all five other batches finish while the
original rider is paused. On resuming, the original rider still pays 40
for four trips. Results are displayed in submission order.

| Batch | Tariff | Answers in trip order | Ordinary divisions → bound attempts | Reuses |
| --- | --- | --- | ---: | ---: |
| Original | 30/3 | 0, 20, 40 | 2 → 1 | 1 |
| Revision | 30/2 | 0, 30, 60 | 2 → 1 | 1 |
| Twin | 30/3 | 40, 0, 20 | 2 → 1 | 1 |
| Dormant | 30/0 | 0, 0 | 0 → 0 | 0 |
| Zero | 30/0 | 0, DivisionByZero, DivisionByZero | 2 → 2 | 0 |
| Large | 30/3 | Overflow, 20 | 2 → 1 | 1 |

**Eligibility** comes from the fixed inputs. The division can reuse a
successful answer. The multiplication still depends on quantity. **Observed
work** depends on demand. Across 16 trips the ordinary checked runs attempt
10 divisions. Six batch-local bindings attempt 6 and reuse 4. The two lane
limits change which batches can progress together, with identical counts
and answers.

- The twin rider computes a separate rate. Its middle trip skips division
  even after the rate is available.
- A dormant zero divisor is safe. Each demanded division by zero fails
  independently. That fault propagates through multiplication without
  executing it.
- The large quantity is `int.MaxValue`. Multiplication overflows, but the
  successful division still serves the next trip in that batch.

The host explicitly groups trips by rider and submits those batches to
the [shared bounded queue](../../Experiments/WorkerChecks/README.md#fare-batches-on-the-same-queue).
The compiler doesn't split a stream or share a cache across riders.
Peak counts live batches between calls. The gates demonstrate independent
progress without measuring throughput or simultaneous processor use.

## Compare worker limits in VS Code

Use the current development extension. The installed 0.14.40 release predates
Bound Work. If this checkout already has the editor's Node dependencies,
the following macOS commands open a private development window from the
repository root. They use the checkout CLI and a local build of the language
server. Leave the terminal open so you can find the temporary folder afterward.

```sh
editor="$PWD/Experiments/Editor"
profile=$(mktemp -d)
dev="$profile/give"
mkdir -p "$dev/server"
dotnet build "$editor/server" -c Release -m:1 -nr:false &&
  cp -R "$editor/client/node_modules" "$editor/client/"*.js "$editor/client/"*.json "$editor/client/icon.png" "$dev/" &&
  cp "$editor/server/bin/Release/net10.0/"*.dll "$editor/server/bin/Release/net10.0/"*.json "$dev/server/" &&
  "/Applications/Visual Studio Code.app/Contents/Resources/app/bin/code" --new-window \
    --user-data-dir="$profile/data" --extensions-dir="$profile/extensions" \
    --extensionDevelopmentPath="$dev" "$PWD" "$PWD/examples/fares/Tariff.gv" "$PWD/examples/fares/Trip.gv"
printf 'Temporary profile and extension in %s\n' "$profile"
```

1. In the trusted checkout, keep **Tariff.gv** and **Trip.gv** saved, open
   and in Auto. Choose **Give: Bind Library Consumer** → **Use sources only**.
   Leave record entries blank and select those two files.
2. From **Trip.gv**, choose **Give: Inspect Bound Work**, select
   [examples/fares/batches.json](batches.json), then **2 workers**.
   **Give · Bound Work** in Explorer should show four independent batches,
   a worker limit of two, zero peak and **0 calls executed · 10 validated**.
   Under **Batch 1** expand **Predictions** and compare `#10 Div` with
   **Batch 3**. In the third batch `rides` is a per-call input.
3. From **Trip.gv**, choose **Give: Run Bound Work**, select the same file
   and **1 worker**. Expect ten executed calls and peak one. Repeat with
   **2 workers**. The peak may be one or two. Both runs must match the
   [results in the terminal](#compare-independent-batches-from-the-terminal).
4. Expand **Batch 1 → Call 3 → #10 Div** to see reuse. **Batch 3 → Call 2**
   recomputes the same quotient. **Batch 4 → Call 3** retries after a failure.
   Under each division select **Call site 1** for the exact call in Trip or
   **Expression** for the division in Tariff. The selection uses the current
   report and makes no further requests.

Each choice replaces the previous view. Canceling the picker starts no work
and leaves no prior result selected. A changed or replaced file retires the
view, even for a replacement with identical bytes. Select **Give: Clear Bound
Work** to dismiss it. After closing this private window you can remove the
temporary directory printed above.

You can repeat the comparison with the [verified library pin](#inspect-the-trips-in-vs-code).
The worker picker appears only for files with a top-level `batches` array.
The single [trips.json](trips.json) batch still opens directly. A batch stays serial.
The peak describes checked calls in progress, without measuring processor
use or elapsed time.

## Inspect the trips in VS Code

Use the [development extension](../../Experiments/Editor/README.md#build-the-development-extension)
and matching checkout. The installed 0.14.40 extension predates these commands.
After building, open the checkout root in a separate development window. For
example, with `code` on PATH, run this from the repository root.

```sh
profile=$(mktemp -d)
code --new-window --user-data-dir="$profile/data" --extensions-dir="$profile/extensions" \
  --extensionDevelopmentPath="$PWD/Experiments/Editor/client" "$PWD"
```

1. In the trusted local checkout, open [Tariff.gv](Tariff.gv) and
   [Trip.gv](Trip.gv) in separate tabs. Keep both in Auto and save all files.
2. Choose **Give: Bind Library Consumer** → **Use sources only**. Leave
   record entries blank. Select those two open files. The record is the
   input to `main`. The entry prompt is for record **results**.
3. From **Trip.gv**, choose **Give: Inspect Bound Work** and select
   [trips.json](trips.json). In Explorer, **Give · Bound Work** shows
   **Predictions · 0 calls executed**. Expand `#10 Div`. Its value depends on
   `cost` and `rides`. The guard also requires `eligible`. Select **Call site 1**
   to see the call in Trip or **Expression** to see the division in Tariff.
4. Return to **Trip.gv** and choose **Give: Run Bound Work**. Choose the same
   JSON file. This runs one checked batch. Expand **Call 1 → 0** to see the
   guard skip the division. Compare **Call 2 → 20** with **Call 3 → 40**.
   The quotient is reused and the multiplication runs again. **Observed
   totals** shows one division attempt, one reuse and one skip.
5. Save a copy of the JSON beside the caller and set `rides` to `"0"`.
   Run that file. Both eligible calls report `DivisionByZero`. Expand the
   third call to see the retry after a prior failure. The multiplication
   carries the fault from its prerequisite and has zero executions.

To inspect a pin, [pack Transit](#check-one-request-in-the-terminal). Print
the path and digest with `printf '%s\n' "$work/transit.json" "$pin"`. Choose
**Give: Bind Library Consumer** → **Add pinned modules**, select that file,
enter its digest, leave record entries blank, and select only **Trip.gv**.
The same expression now opens in a read-only library document. This binding
can have zero service entries. Use the bound work commands on the caller.

The entry row shows the fixed values. Expand it for source paths and the
batch and plan digests. Each call shows its varying inputs. Hover for text
that does not fit. Expanding a row or following a site never runs another
call. Each explicit command replaces the previous view. A changed batch can
produce a different answer with the same plan. Edits, a rebind, closing a
member or replacing a selected file retire the view. Save, bind again and
rerun. **Give: Clear Bound Work** releases the selection and hides the view.

The editor requires one saved caller and one editable library or single-source
pin. Select a separate JSON input file inside the same workspace folder. Use the
CLI below for a standalone caller. The view uses local compiler reports and
can show input values. There is no shared cache across commands.

## Explain your own program

```text
./give explain-binding [--run] [--json] [--source LIBRARY.gv | --module FILE SHA256] CALLER.gv INPUTS.json
```

Use a saved caller with its adjacent Give v3 project. Omit the library option
for a self-contained caller, or supply one pure, self-contained scoped library.
An editable library can have an adjacent project, which is checked if present.
Use the same input names as the Give record. A complete inputs file looks like

```json
{
  "fixed": { "cost": "30", "rides": "3" },
  "calls": [
    { "eligible": false, "quantity": "2" },
    { "eligible": true, "quantity": "2" },
    { "eligible": true, "quantity": "4" }
  ]
}
```

Integers are decimal strings, including `long`. Booleans use JSON true and false.
Supply a `fixed` object, possibly empty. Each call supplies all remaining fields
exactly once. Inspection accepts an omitted or empty `calls` array. Execution
requires 1–64 calls. Input files are limited to 1 MiB. A bad pin, invalid project,
unsupported plan or malformed batch fails before the first call, with an error
on stderr and no report. A Give fault is a call outcome in a successful report.
Later calls still run.

## Compare with fresh evaluation

From the checkout root with the .NET 10 SDK, run

```sh
dotnet run -c Release --project Experiments/SpecializationChecks -- --fare
```

The [demo](../../Experiments/SpecializationChecks/FareDemo.cs) links directly
from the library source, then saves the module in memory, verifies its SHA-256
pin and reloads the linked plan. It requires identical plans and runs both.
The first lines describe which fields each operation depends on. The remaining
lines show what actually happened.

| Request | Answer | Divisions in this ordinary call | Divisions so far on this binding | Hits so far on this binding |
| --- | ---: | ---: | ---: | ---: |
| Bind 30 / 3, ineligible, quantity 2 | 0 | 0 | 0 | 0 |
| Eligible, quantity 2 | 20 | 1 | 1 | 0 |
| Eligible, quantity 4 | 40 | 1 | 1 | 1 |
| Bind 30 / 2, eligible, quantity 2 | 30 | 1 | 1 | 0 |
| Original binding, eligible, quantity 2 | 20 | 1 | 1 | 2 |
| Original binding, ineligible, quantity 2 | 0 | 0 | 1 | 2 |
| Bind 30 / 0, ineligible, quantity 2 | 0 | 0 | 0 | 0 |
| Eligible, quantity 2 | DivisionByZero | 1 | 1 | 0 |
| Eligible, quantity 4 | DivisionByZero | 1 | 2 | 0 |

Each ordinary call uses a fresh checked trace. The bound run counts invocations
of the arithmetic itself. The first three requests need two multiplications in
both runs. Only the bound run saves one division. These observations measure
work avoided, without estimating elapsed time.

## Choose a lifetime

Given the verified `ScalarPlan plan` from the demo, use
`Monad.MapExecution.ScalarBinding` in a .NET host.

```csharp
var tariff = new Dictionary<string, object> { ["cost"] = 30, ["rides"] = 3 };
var service = new ScalarBinding(plan, tariff);
int Charge(int quantity) => (int)service.RunChecked(new Dictionary<string, object>
{
    ["eligible"] = true,
    ["quantity"] = quantity
});

Console.WriteLine(Charge(2)); // 20
Console.WriteLine(Charge(4)); // 40
var division = service.Inspect().Single(row => row.Operation == "Div");
Console.WriteLine((division.Executions, division.Reuses)); // (1, 1)
```

The host chooses which **inputs** stay fixed for this binding. Construction copies
their values and performs no Give arithmetic. Supply exactly the other fields on
each call, using their declared names and types. To change the tariff, construct
a fresh binding. Mutating the original dictionary cannot change an existing one.
Letting the binding go releases its snapshot and stored values.

Try leaving `rides` out of `tariff` and adding `["rides"] = 3` to each call.
The compiler produced the same plan, but the division now depends on a per-call
input. Expect two executions and zero hits, even at the same numeric price.

## Read the prediction

The [binding](../../Experiments/MapExecution/ScalarRunner.Binding.cs) walks the
verified operations in dependency order. For each strict computation it reports

- `ValueFields` — fields that can change its successful value. The quotient
  depends on `cost` and `rides`. The multiplication also needs `quantity`.
- `RequiredFields` — the wider set including conditions and mandatory
  predecessors. Here `eligible` controls whether the division runs. If recovery
  turns an earlier failure into a value, those dependencies also count as data.
- `Eligible` — every value dependency is fixed. This conservative test includes
  both arms when a selection supplies an operand.
- `Executions` and `Reuses` — cumulative attempts, including faults, and hits on
  earlier successes. Reading them never forces a calculation. A skipped operation
  and an operation blocked by a failing operand add to neither count.

The [checked evaluator](../../Experiments/MapExecution/ScalarRunner.cs) still
visits the current call's guards, ordering edges and operands before a lookup.
A hit skips just the primitive calculation. A successful intermediate can
survive a later failure, but a failed operation never fills its slot. Distinct
slots stay separate.

## Check one request in the terminal

To check the ordinary pinned result independently, run the following in one shell.

```sh
work=$(mktemp -d)
./give pack Transit examples/fares/Tariff.gv > "$work/transit.json"
pin=$(python3 -c 'import hashlib, sys; print(hashlib.sha256(open(sys.argv[1], "rb").read()).hexdigest())' "$work/transit.json")
./give link "$work/transit.json" "$pin" examples/fares/Trip.gv > "$work/trip.json"
printf '%s' '{"type":"Trip","fields":{"cost":"30","rides":"3","eligible":true,"quantity":"4"}}' |
    ./give run-plan "$work/trip.json" -
```

Expect `"40"`. Each `run-plan` process starts fresh. To observe reuse on
the same pin, keep the shell variables and run

```sh
./give explain-binding --run --json --module "$work/transit.json" "$pin" \
    examples/fares/Trip.gv examples/fares/trips.json
```

The [command](../../Experiments/Library/BindingCommand.cs) emits one
`give.binding.v1` JSON report when you pass `--json`.

- `predictions` lists value fields, required fields, varying value inputs and
  reuse eligibility. The optional `inputs`, `guards` and `after` arrays give
  direct operand slots, signed guard slots and ordering prerequisites.
  Guard 6 requires a nonzero value in slot 6, while −6 requires zero.
  `observations` is empty in inspection mode. Each observed
  call has a one-based index and either a typed result or a failure.
- `work` is in plan slot order. `settlement` gives the one-based order in the
  full checked history including non-arithmetic steps, or null for an unvisited
  slot. `action` is `first`, `recomputed`, `reused` or `skipped`. `reason` explains
  the decision. A signed `guard` identifies an observed excluding condition.
  Propagation can report a failure on a skipped operation. `handledBy` records a
  recovery when present. `totals` counts attempts, hits and skips per slot.
- Each `origins` path runs from outer call to expression. Document 0 is the
  caller. Higher indices follow verified physical library order. An empty path
  withholds a location. Offsets and lengths use zero-based UTF-16 units,
  line and column are one-based and the end is exclusive. The human display
  quotes up to 160 UTF-16 units of each site.
- The report identifies the exact plan, input file, caller and project, plus
  the editable library and optional project or the module pin. `sources`
  hashes the decoded texts as UTF-8. A leading BOM changes a raw file digest
  without moving a decoded span. Equal plans alone cannot establish source
  identity. A saved report does not identify a live editor session or authorize
  opening a file. Treat reports as local data since they can include values.

## Scope and regression checks

This opt-in experiment accepts a pure, single-body scalar plan with a flat record
of up to 64 `int`, `long` or `bool` fields, using only those scalar types for
intermediates and the result. Each binding has at most one stored successful
value per computation slot (at most 256 plan activities). Overlapping use of
one binding is rejected. No state crosses a binding, plan or process boundary.

Loops, buffers, nested records and effectful entry packages stay on their ordinary
paths. Provider calls have their own occurrence identity. This experiment adds
no cache to generated code or the ordinary runner.

Run `dotnet run -c Release --project Experiments/SpecializationChecks` to include
the [other binding checks](../../Experiments/SpecializationChecks/BindingChecks.cs)
and the existing [package specialization tests](../../Experiments/SpecializationChecks/README.md).

To check both CLI modes, run the [regression suite](../../Experiments/LanguageChecks/explain_binding.py).

```sh
dotnet build Experiments/Library -c Release
python3 -IB Experiments/LanguageChecks/explain_binding.py
```

After building the development extension, run
`node Experiments/Editor/tests/bindingWork.cjs` for the [editor checks](../../Experiments/Editor/tests/bindingWork.cjs).
They exercise the real CLI with a simulated editor, including two separate
calls to a single expression. The [desktop test](../../Experiments/Editor/tests/bindingWorkHost.cjs)
runs with the existing isolated packaged extension suite.
