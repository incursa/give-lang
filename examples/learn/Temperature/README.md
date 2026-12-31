# Convert readings and temperature differences

A thermometer reads −0.1 °C. A second instrument reports that the temperature **fell** by 0.1 °C. Both give us the integer `-1` in tenths of a degree. Only the first conversion adds 32 °F.

| Caller | Input record in [ThermalUnits.gv](ThermalUnits.gv) | Output for `-1` |
| --- | --- | --- |
| [Reading.gv](Reading.gv) | `CelsiusReadingTenths` | `318`, or 31.8 °F after truncation |
| [Difference.gv](Difference.gv) | `CelsiusDifferenceTenths` | `-1`, or −0.1 °F after truncation |

Each program accepts one signed 32-bit integer. The caller decides what the number means and constructs the appropriate record. After that choice, the compiler can catch a difference used in place of a reading, even though both records have a single field named `amount`.

## Check the arithmetic

The library widens to 64 bits before multiplying by nine. For a reading it computes `(9 × input + 1600) / 5`. The division drops the fractional part **toward zero**, then `Narrow` checks the signed 32-bit result. Moving the offset past the division would change answers near zero. At `-1`, dividing 1,591 by five gives 318. Dividing −9 by five first and then adding 320 would give 319.

| In tenths of °C | Reading in tenths of °F | Difference in tenths of °F |
| ---: | ---: | ---: |
| −179 | −2 | −322 |
| −178 | 0 | −320 |
| −177 | 1 | −318 |
| 0 | 320 | 0 |
| 10 | 338 | 18 |

The [reading tests](Reading.gv.tests.json) include the inclusive limits −1,193,046,649 and 1,193,046,293. The [difference tests](Difference.gv.tests.json) have symmetric limits of ±1,193,046,471. The adjacent inputs outside each range must fail with `Overflow`.

Why those limits? Dividing by five drops the fractional part toward zero, so the numerator must be strictly between −10,737,418,245 and 10,737,418,240. Substitute `9 × input + 1600` for a reading or `9 × input` for a difference. The [range check](../../../Experiments/LanguageChecks/thermal_range.py) verifies the steps the compiler emitted for these two programs and solves those inequalities. The [deployment checks](../../../Experiments/LanguageChecks/thermal_build.py) separately compare selected inputs on .NET, CIL and WebAssembly.

## Pack once and run both programs

Use a POSIX shell, Python 3.10 or later and a .NET 10 SDK. Start at the root of the Give checkout. Use a new scratch directory and keep the same shell for the rest of the lesson. The `.gv.json` files tell the tools which sources use Give v3. Copy them with the code.

```sh
d=tmp/temperature
mkdir -p tmp
mkdir "$d"
cp examples/learn/Temperature/*.gv* "$d/"
module="$d/ThermalUnits.module.json"
./give pack ThermalUnits "$d/ThermalUnits.gv" > "$module"
shasum -a 256 "$module"
```

For these exact files the SHA-256 is `0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9`. If your file differs, check the source and its project file before continuing. Identical public names can hide different implementations.

```sh
pin=0982eb6f21bdf6ea2756e85b480dc98814a06b31bf12213f63816f4c16770dc9
for app in Reading Difference
do
  file="$d/$app.gv"
  entry="${app}NominalClient.main"
  ./give package --entry "$entry" "$d/ThermalUnits.gv" "$file" > "$d/$app.source"
  ./give package --entry "$entry" --module "$module" "$pin" "$file" > "$d/$app.sealed"
  cmp "$d/$app.source" "$d/$app.sealed"
  set -- --package --entry "$entry" --module "$module" "$pin" "$file"
  ./give test "$@"
  printf '%s\n' -1 | ./give run "$@" -
done
```

Expect two silent comparisons, ten reading cases, nine difference cases and the values `"318"` and `"-1"`. The quotation marks preserve the integer exactly in JSON. See the [packing lesson](../TileShop/README.md) for an edit, failed pin and migration of both callers.

## Catch a swapped unit

Make two small callers that construct the wrong argument. Each compilation below should fail. The original files and their passing tests stay intact.

```sh
mkdir "$d/wrong"
python3 - "$d" <<'PY'
from pathlib import Path
import shutil, sys
d = Path(sys.argv[1])
for name, other in (("Reading", "Difference"), ("Difference", "Reading")):
    doc = d / (name + ".gv")
    wrong = d / "wrong" / doc.name
    source = doc.read_text()
    a, b = "Celsius" + name + "Tenths", "Celsius" + other + "Tenths"
    assert source.count(a) == 1
    wrong.write_text(source.replace(a, b))
    shutil.copy(doc.with_suffix(".gv.json"), wrong.with_suffix(".gv.json"))
PY
for app in Reading Difference
do
  entry="${app}NominalClient.main"
  if ./give package --entry "$entry" --module "$module" "$pin" "$d/wrong/$app.gv"
  then
    echo "Unexpected acceptance of swapped units"
    exit 1
  fi
done
```

Expect `MS3058` on line 5 of each file. The underlined argument starts at column 36 in `Reading.gv` and column 39 in `Difference.gv`. Repair the value where you construct it. Changing the variable name cannot change the record type.

## Compare a plan and a local CIL program

```sh
printf '%s\n' -179 -178 -177 -1 0 10 1193046294 > "$d/rows.csv"
for app in Reading Difference
do
  plan="$d/$app.plan"
  ./give link "$module" "$pin" "$d/$app.gv" > "$plan"
  ./give batch "$plan" < "$d/rows.csv" > "$d/$app.checked"
  ./give publish "$plan" jit "$d/$app-jit"
  "$d/$app-jit/GiveApp" < "$d/rows.csv" > "$d/$app.actual"
  cmp "$d/$app.checked" "$d/$app.actual"
  cat "$d/$app.actual"
done
```

This creates two local .NET programs. Each line has a [status and result](../../../Experiments/NumericHost/README.md). The last reading returns `1,0` for overflow. The same difference succeeds with `0,2147483329`. Only a zero status makes the result meaningful.

## Try it in VS Code

Open the three working files `ThermalUnits.gv`, `Reading.gv` and `Difference.gv` in the same trusted local workspace. Keep their tabs open. Use Auto for the language profile.

1. Choose **Give: Bind Library Consumer**, then **Use sources only**. Leave the record entry prompt blank. Select just those three source files. Each caller exposes a scalar `main`.
2. In `Reading.gv`, hover over `ReadingFahrenheitTenths`, use signature help inside its parentheses, then Go to Definition. Find All References on the library function includes the caller. In the library, request completion after `reading.` to see `amount`.
3. Change `CelsiusReadingTenths` to `CelsiusDifferenceTenths` at the call site. Problems should mark the entire argument expression. Undo the change. Choose **Give: Run Open Package**, select `ReadingNominalClient.main` and enter `["-1"]`. Expect `318`. The other entry returns `-1`.
4. In the library, temporarily replace `reading.amount` with `reading.absent`. Keep it unsaved. The compiler reports the problem and cross-file navigation is withdrawn. Repair it, try changing the private `1600L` to `1605L` and run the reading with `["0"]`. The answer changes from 320 to 321. Undo this artificial edit and save. Keep 1600 for real conversions.
5. Detach with **Give: Detach Open Package**. Bind again with **Add pinned modules**. Choose the module and supply its hash. Leave record entries blank. This time select only the two callers. Definition opens the read-only library for that pin. Rebind after changing a module.

A valid bound caller supports semantic highlighting of its parameters and the imported types and functions. A broken sibling withdraws these classifications until the package binds again.

## Replay two calls into a pinned library

A thermometer warms from 0.5 °C to 1 °C. How does the first reading compare with the second? Keep the shell from the packing step. Create a caller that subtracts the second converted value from the first.

```sh
cat > "$d/Compare.gv" <<'GIVE'
namespace TemperatureComparison;
import ThermalUnits;

public int main(int n) {
    var first = ReadingFahrenheitTenths(CelsiusReadingTenths(n));
    var second = ReadingFahrenheitTenths(CelsiusReadingTenths(n + 5));
    return first - second;
}
GIVE
printf '%s\n' '{"schema":"give.project.v3","source":"Compare.gv"}' > "$d/Compare.gv.json"
printf '5\n' | ./give trace --module "$module" "$pin" "$d/Compare.gv" - > "$d/replay.json"
python3 - "$d/replay.json" <<'PY'
import json, sys
with open(sys.argv[1]) as f:
    trace = json.load(f)
for event in trace["events"]:
    if event["operation"] == "Narrow":
        call, library = trace["origins"][event["slot"] - 1]
        print("caller line", call["line"], "library line", library["line"], "value", event["value"])
print("result", trace["output"])
PY
```

Both calls reach line 14 of the library. Line 5 of the caller gives 329. Line 6 gives 338. The result is −9 tenths of a degree Fahrenheit.

1. In VS Code, detach the earlier package. Open the saved `Compare.gv`. Choose **Give: Bind Library Consumer** and **Add pinned modules**. Select the packed library, enter its SHA-256 and leave record entries blank. Select just `Compare.gv`.
2. Go to Definition on `ReadingFahrenheitTenths`. On line 14 of the read-only library, press F9 to set a breakpoint. Set another one on line 7 of `Compare.gv`.
3. With `Compare.gv` active, choose **Give: Replay Linked Scalar** and enter `5`. Continue to the library. The division runs before `Narrow` on the same line. Continue to `Narrow`. **Variables** shows the value 329 and **Lexical site 1** points to the first call.
4. Choose **Give: Show Recorded Call or Operation** to select that call. Choose it again to return to the library. Continue through the second division and narrowing. The value is now 338 and the call includes `n + 5`. Continue to the subtraction. **Result** is `-9`. Reverse Continue visits the same operations in reverse order. These steps use the recording and never rerun the program.
5. Clear both breakpoints and stop. Record again with `1193046294`. Continue to the first narrowing fault, then step once. The subtraction reports a propagated failure. The second conversion never ran. Try `1193046290` to make only the second narrowing fail.

The compiler inlines both calls into one `main` frame. Each recorded operation keeps the expressions that led to it. Editing the caller, changing its project or replacing the library expires the recording. Rebind and record again with the intended versions. See [linked scalar replay](../../../Experiments/Editor/README.md#replay-a-pinned-scalar) for the exact limits.

## See which value the compiler evaluated

The commands below create one standalone file for each caller. The added private constant `Probe` evaluates the conversion at 10 during compilation. The original `main` accepts a different input at runtime. The comparison checks the scalar instructions. Each replay uses the standalone file's own source locations.

```sh
python3 - "$d" <<'PY'
from pathlib import Path
import json, sys
d = Path(sys.argv[1])
library = (d / "ThermalUnits.gv").read_text()
for name in ("Reading", "Difference"):
    client = (d / (name + ".gv")).read_text()
    body = client[client.index("public int main"):]
    probe = f"private const int Probe = {name}FahrenheitTenths(Celsius{name}Tenths(10));"
    doc = d / (name + "Solo.gv")
    doc.write_text(library + "\n" + probe + "\n\n" + body)
    doc.with_suffix(".gv.json").write_text(json.dumps(dict(schema="give.project.v3", source=doc.name)))
PY
for app in Reading Difference
do
  solo="$d/${app}Solo.gv"
  ./give plan "$solo" > "$d/$app.solo"
  cmp "$d/$app.plan" "$d/$app.solo"
  ./give build-trace "$solo" > "$d/$app.build.json"
  printf '5\n' | ./give trace "$solo" - > "$d/$app.run.json"
done
```

Detach the package. Open `ReadingSolo.gv` and choose **Give: Replay Compiler Evaluation**. Step to the multiplication on line 13. It produces 90 for `Probe`. The compiler freezes 338 on line 22. End the session, then use **Give: Replay Scalar Trace** with input `5`. This time the multiplication gives 45 and the result is 329. Step backward to inspect the calculation again. In `DifferenceSolo.gv` the multiplication is on line 18, with results 18 during compilation and 9 at runtime.

Neither recording supplies a source map for the pinned package. The standalone files make it possible to inspect the arithmetic on both sides of the build boundary.

[Back to Language 101](../Language%20101.md).

## Send a reading from another process

[The HTTP guide](../../../Experiments/Web/README.md) builds a local service from `Reading.gv` and one from `Difference.gv`. Send both the same integer, `-1`. The reading returns `318` and the difference returns `-1`. Try an out-of-range reading and then a valid one without restarting the process.
