# Try full-length messages in Boxes

The [original lesson](../../examples/learn/Boxes.gv) now prints its full messages with [typed constants](../ModelLanguage/Text.md). The earlier expansion rejected the last `" pencils."`. This comparison keeps an [exact copy](examples/Boxes.gv) and the [short wording](examples/short/Boxes.gv) to demonstrate why. It runs them through a small independent model with one operation per string. The inline and pooled trial formats are isolated from the preview's checked model.

## Try it

Use the checkout root with .NET 10 and Python 3.10+. The first failure below is intentional. The trial leaves the input files alone. The trial reports the program's raw integer result in `exit`. The [preview console host](../RecordRunner/Program.cs) separately restricts process statuses to 0 through 125. The experiment itself exits successfully when it reproduces a modeled failure.

```sh
set -eu
mkdir -p tmp
work=$(mktemp -d "$PWD/tmp/literals.XXXXXXXX")
lab=Experiments/StringConstants
./give test examples/learn/Boxes.gv
if ./give test --legacy-text "$lab/examples/Boxes.gv"; then exit 1; fi
python3 -B "$lab/lab.py" build "$lab/examples/Boxes.gv" "$work/long"
python3 -B "$lab/lab.py" run "$work/long/Boxes.glt" -1 0 1 7 2147483647
python3 -B "$lab/lab.py" run "$work/long/Boxes.gli" 7
python3 -B "$lab/lab.py" run "$work/long/Boxes.glp" 7
```

| Input | Trial writes | Exit or failure | String occurrences read |
| --- | --- | --- | --- |
| −1 | Enter a nonnegative box count. | 1 | 4 |
| 0 | No boxes. | 0 | 10 |
| 1 | One box holds 6 pencils. | 0 | 19, 21 |
| 7 | 7 boxes hold 42 pencils. | 0 | 26, 29 |
| 2,147,483,647 | No write | Overflow | 26, 29 |

`.glt` is a readable program, `.gli` stores each string inline and `.glp` shares identical payloads. `sites.json` maps the occurrences to zero-based UTF-16 positions in the original input and counts source and decoded units separately. When the legacy path reports `MS5111`, the trial also shows the actual error position, the largest string contributor and the estimated breakdown. Compare occurrences 21 and 29. They have different guards even in the shared form. The overflow row reaches both text occurrences while settling strict operands. Its write cannot succeed.

## Edit a model directly

The [hand-written greeting](examples/Greeting.glt) has no Give source. The reader and interpreter need only Python. In the same shell, edit the message, read the compact version back and then try deleting the required write from the completion list.

```sh
sed 's/Hello, /Welcome, /' "$lab/examples/Greeting.glt" > "$work/Welcome.glt"
python3 -B "$lab/lab.py" convert "$work/Welcome.glt" "$work/Welcome.glp"
python3 -B "$lab/lab.py" convert "$work/Welcome.glp" "$work/Read.glt"
cmp "$work/Welcome.glt" "$work/Read.glt"
python3 -B "$lab/lab.py" run "$work/Read.glt" 0
sed 's/"complete": \[3\]/"complete": []/' "$work/Read.glt" > "$work/Broken.glt"
if python3 -B "$lab/lab.py" run "$work/Broken.glt" 0; then exit 1; fi
```

The first invocation writes `Welcome, 🌍!`. The second fails validation before any write. The reference interpreter returns writes as an array, so embedded NULs and newlines remain unambiguous.

## Check Unicode and demand

[Letters.gv](examples/Letters.gv) contains a literal and an escaped spelling of the same five scalars. Two of the scalars form `e` followed by a combining acute accent. The final scalar is NUL. The first spelling takes 20 source bytes with quotes. The second takes 33. Both values take nine UTF-8 bytes and six UTF-16 units.

```sh
./give test "$lab/examples/Letters.gv"
python3 -B "$lab/lab.py" build "$lab/examples/Letters.gv" "$work/letters"
python3 -B "$lab/lab.py" run "$work/letters/Letters.glp" -1 0 1
```

Negative input prints an empty line. Zero and one produce the same text, with exit values 6 from `Length` and 5 from `CodePointCount`. Slot 4 is present and validated. No input forces it.

## What the trial establishes

Run the [standalone checks](test_model.py) with Python alone. The [combined checks](check.py) add the real project compiler, existing checked and proof-guided runners, CLI failures, older readers, a second independent edit and [unsaved editor checks](editor.py).

```sh
python3 -B Experiments/StringConstants/test_model.py
python3 -B Experiments/StringConstants/check.py
```

For the examples that fit the legacy expansion, a separate [expansion check](check.py) reconstructs the old checked console package from each decoded trial form. It compares the whole package byte for byte, including signed guards, result, ordered predecessors and completion roots. This is a test for the small accepted programs. The trial has no export command that bypasses the preview's limits.

The [source adapter](Program.cs) accepts a single namespaced `public int main(int n)` importing `Give.Console`. It uses Give's syntax tree, validates every quoted token and binds a fresh private text call at each site in memory. It checks that every site survives once, then substitutes a typed constant into the trial program. For the two existing execution controls only, private pure probes record demanded sites and return the corresponding values. No placeholder body executes. The [independent interpreter](model.py) reads each constant directly. It has no resolver, provider or compiler dependency.

This is a bounded comparison of representations. The trial accepts only the listed scalar operations, ordered stdout and one input. Ordinary helper calls, packages, library constants, production emission and source debugging of the trial are outside its scope. The editor checks cover the current preview diagnostics and recovery. Read the [design comparison](../Computation/StringConstants.md) for the rationale and [migration checks](migration.py) for the implemented contract.
