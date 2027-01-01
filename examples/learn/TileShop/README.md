# Share a library between a warehouse and a till

[The packing library](Packing.gv) knows how many tiles fit in a box. [The warehouse](Warehouse.gv) needs the number of boxes. [The till](Till.gv) charges 725 cents per box. Both callers import `TileShop.Packing`. A small private change will affect them both.

The whole example runs on your computer. It uses no supplier, read table, credentials or `--allow-read` option. You need a POSIX shell, Python 3.10 or later and a .NET 10 SDK. Start at the root of the Give checkout. Use one shell throughout the exercise and a new `tmp/tiles` directory.

## Understand the API

| Function | Input | Result or failure |
| --- | --- | --- |
| `TileShop.Packing.BoxesFor(int tiles)` | Whole tiles, 0 through 2,147,483,647 | Whole boxes, rounding a partial box up. A negative count fails `Contract`. |
| `TileShop.Warehouse.main(int tiles)` | Same count | The value returned by `BoxesFor`. |
| `TileShop.Till.main(int tiles)` | Same count | Cost in cents. The checked multiplication fails `Overflow` above 2,147,483,647 cents. |

The files have three different namespaces. Each has a `.gv.json` sibling selecting Give v3 and naming the source file. The callers also have [warehouse cases](Warehouse.gv.tests.json) and [till cases](Till.gv.tests.json). Each saved case specifies one value or one expected failure. Integer strings keep the value exact.

## Copy and pin the library

```sh
d=tmp/tiles
mkdir -p tmp
mkdir "$d"
cp examples/learn/TileShop/*.gv* "$d/"
cat "$d/Packing.gv" "$d/Warehouse.gv" "$d/Till.gv"
./give check --pack TileShop.Packing "$d/Packing.gv"
./give pack TileShop.Packing "$d/Packing.gv" > "$d/v1.json"
shasum -a 256 "$d/v1.json"
```

Look at `BoxesFor`. For a positive box size `s`, adding `s − 1` before integer division rounds the box count up. `Widen(tiles)` runs **before** that addition so even the largest input survives. The final cast checks the narrower result. A partial box changes the bill just as much as a full box.

Compare the hash with the value below. On systems with `sha256sum` you can use that command instead. A pin is the SHA-256 of the exact packed library bytes. Editing the source leaves the old packed file intact.

```sh
pin=b29493a0a2dc9664a479eff3b2997262b958b6b45bf0601ebe93222af2a0c67c
module="$d/v1.json"
```

## Run both callers

`./give test tmp/tiles/Warehouse.gv` by itself reports `GV4012` because it cannot choose an import. Use `--package` to name the entry and supply the module and pin together. `inspect` reports the package identity. `test` checks the saved cases on two execution paths. `run` takes one input from a file or, with `-`, from standard input.

```sh
for app in Warehouse Till
do
  file="$d/$app.gv"
  set -- --package --entry "TileShop.$app.main" --module "$module" "$pin"
  ./give inspect "$@" "$file"
  ./give test "$@" "$file"
  printf '12\n' | ./give run "$@" "$file" -
done
```

Expect six warehouse cases, five till cases and the answers `"1"` and `"725"`. Try 13 tiles to check the rounding. The answers become `"2"` and `"1450"`. For 2,147,483,647 tiles the warehouse returns 178,956,971 boxes and the till reports `Overflow`.

## Compare source with the pin

```sh
for app in Warehouse Till
do
  file="$d/$app.gv"
  entry="TileShop.$app.main"
  ./give package --entry "$entry" "$d/Packing.gv" "$file" > "$d/$app.source.json"
  ./give package --entry "$entry" --module "$module" "$pin" "$file" > "$d/$app.sealed.json"
  cmp "$d/$app.source.json" "$d/$app.sealed.json"
done
```

Both comparisons should be silent. This checks the entire compiled package, including the library implementation used by each caller.

## Change the box size

Change only `return 12;` inside `TilesPerBox` to `return 10;`. This command applies that edit to the working copy for you. Run it once on the original files.

```sh
python3 - "$d/Packing.gv" <<'PY'
from pathlib import Path
import sys
p = Path(sys.argv[1])
old = p.read_text()
assert old.count("return 12;") == 1
p.write_text(old.replace("return 12;", "return 10;"))
PY
./give pack TileShop.Packing "$d/Packing.gv" > "$d/v2.json"
shasum -a 256 "$d/v2.json"
```

The new library should have the digest below. Keep the original module and digest together so you can still reproduce the first bill.

```sh
oldpin=$pin
pin=a67c5aa6f15996f57cf8a3e2e3cbbead0411663a03129352944454aec61c0ea5
module="$d/v2.json"
for app in Warehouse Till
do
  file="$d/$app.gv"
  set -- --package --entry "TileShop.$app.main" --module "$module"
  if ./give test "$@" "$oldpin" "$file"
  then echo "Unexpected acceptance of the old pin"
  fi
  if ./give test "$@" "$pin" "$file"
  then echo "Unexpected acceptance of the old answer"
  fi
  printf '12\n' | ./give run "$@" "$pin" "$file" -
done
```

**Four failures are expected.** Each caller refuses the new bytes paired with the old pin. With the correct new pin the two callers run, but the saved answers disagree. The warehouse expected 1 and got 2. The till expected 725 and got 1,450. Both make sense for twelve tiles in boxes of ten.

Update the affected expectations after checking the arithmetic. The largest example also changes, because dividing 2,147,483,647 tiles by ten requires 214,748,365 boxes.

```sh
python3 - "$d" <<'PY'
import json, sys
from pathlib import Path
for app, replacements in [
    ("Warehouse", {"12": "2", "2147483647": "214748365"}),
    ("Till", {"12": "1450"})
]:
    file = Path(sys.argv[1]) / (app + ".gv.tests.json")
    saved = json.loads(file.read_text())
    for case in saved["cases"]:
        if case["input"] in replacements:
            case["value"] = replacements[case["input"]]
    file.write_text(json.dumps(saved, indent=2) + "\n")
PY
for app in Warehouse Till
do
  ./give test --package --entry "TileShop.$app.main" --module "$module" "$pin" "$d/$app.gv"
done
```

All eleven cases should pass again. Repeating **Compare source with the pin** should still give identical packages for the updated callers.

## Execute generated CIL

These two pure numeric callers can also be linked to a scalar plan. Link each one using the revised pin. The `jit` command creates a new local directory containing a .NET program. Use a fresh output path each time. Nothing is uploaded.

```sh
printf '0\n12\n13\n-1\n2147483647\n' > "$d/inputs.csv"
for app in Warehouse Till
do
  plan="$d/$app.plan.json"
  ./give link "$module" "$pin" "$d/$app.gv" > "$plan"
  ./give batch "$plan" < "$d/inputs.csv" > "$d/$app.checked"
  ./give publish "$plan" jit "$d/$app-jit"
  "$d/$app-jit/GiveApp" < "$d/inputs.csv" > "$d/$app.actual"
  cmp "$d/$app.checked" "$d/$app.actual"
  cat "$d/$app.actual"
done
```

The warehouse returns `0,0`, `0,2`, `0,2`, `4,0` and `0,214748365`. The till returns `0,0`, `0,1450`, `0,1450`, `4,0` and `1,0`. The [numeric contract](../../../Experiments/NumericHost/README.md) uses the first column for status and the second for the result. Status 4 means a contract failed. Status 1 means overflow. Only a successful row has a meaningful result.

To inspect your edit in VS Code, bind the saved caller to `v2.json` with the new pin, then use Go to Definition on `BoxesFor`. The pinned module opens as a read-only source. Bind each caller separately. For editable definitions select the caller and `Packing.gv` as sources together. [Try a temperature conversion](../Temperature/README.md) next, then [return to Language 101](../Language%20101.md).
