# One string, one value

Give v3 now stores each quoted string as one typed constant. Keep the same `give.project.v3` manifest. The original [Boxes lesson](../../examples/learn/Boxes.gv) uses 35 slots, including six literals holding 83 UTF-8 bytes. The earlier compiler needed 272 slots for this wording and stopped at the 256-slot limit. The limit still applies.

**Rebuilding a source that uses literals can change its plan digest even if the result is identical.** Keep published artifacts and their pins. [Rebuild with the original expansion](#keep-or-migrate-an-existing-build) to compare them. A literal-free project needs no migration.

## Run the same program from source, text and bytes

Open [Words.gv](../../examples/learn/Words.gv) and its independently authored [Words.gasm](examples/Words.gasm). The program prints `Hi, 💡!` and returns status 0. The listing names the write as a separate completion obligation. Run these commands from the checkout root with .NET 10, Python 3 and a POSIX shell.

```sh
set -eu
mkdir -p tmp
d=$(mktemp -d "$PWD/tmp/words.XXXXXXXX")
./give test examples/learn/Words.gv
./give plan examples/learn/Words.gv > "$d/source.json"
./give model text "$d/source.json" "$d/source.gmb"
./give model text Experiments/ModelLanguage/examples/Words.gasm "$d/words.gmb"
cmp "$d/source.gmb" "$d/words.gmb"
./give model text "$d/words.gmb" "$d/words.json"
./give model text "$d/words.json" "$d/words.gasm"
cmp "$d/words.gasm" Experiments/ModelLanguage/examples/Words.gasm
./give run-plan "$d/words.json" - </dev/null
```

The converter requires a new destination. It reads back the output and compares the whole normalized entry package before saving. The canonical listing is 254 bytes, the binary 118 and the normalized JSON 726. The CLI normally terminates `plan` output with a newline. That byte belongs to the redirected file. The model converter writes normalized JSON without that terminator.

To change the application, edit the string in the listing without touching its references, import or completion. Both lines of output below come from the model.

```sh
sed 's/Hi, /Welcome, /' "$d/words.gasm" > "$d/welcome.gasm"
./give model text "$d/welcome.gasm" "$d/welcome.json"
./give run-plan "$d/welcome.json" - </dev/null
./give plan examples/learn/Boxes.gv > "$d/boxes.json"
./give model text "$d/boxes.json" "$d/boxes.gasm"
./give model text "$d/boxes.gasm" "$d/boxes.gmb"
./give model text "$d/boxes.gmb" "$d/reopened.json"
printf 7 | ./give run-plan "$d/reopened.json" -
```

Expect `Welcome, 💡!` and `7 boxes hold 42 pencils.` The [Python writer](../StringConstants/migration.py) emits the Words binary directly, independently of the code for parsing and compiling Give. It also covers an empty string, combining marks, U+0000 and the 127, 128 and 16,384 byte length boundaries.

## Keep or migrate an existing build

1. Keep the old source, module bytes, application manifest, artifacts and exact hashes together. Use `./give verify ARCHIVE.zip` to verify a bundle. Use `./give run-plan PLAN.json -` to run a supported existing plan. Neither action rewrites the original.
2. Build to new paths. `--legacy-text` explicitly requests the old expansion and all its limits. No build chooses a mode by length. A source using a new named text constant may have no legacy representation. A caller selecting the earlier mode will get a diagnostic.
3. Compare tests, results, failures and effects. Check compatibility of every consumer before updating an application. Hash the actual file bytes, including any trailing newline. The CLI omits its usual terminator only when it would take the document over its reader's byte cap.
4. Update downstream **plan** pins deliberately after review. A stale plan hash fails the build. A packed source module keeps its exact source identity. A change to a source file, even to a comment or escape spelling, can change that module pin. Recompiling the same pinned sources can produce different plan bytes under the two modes.

Compare the [short Boxes control](../StringConstants/examples/short/Boxes.gv) with itself in both modes. Input 7 prints `7 boxes, 42 pencils.` in both. Both ZIPs verify through the same command.

```sh
short=Experiments/StringConstants/examples/short/Boxes.gv
./give plan --legacy-text "$short" > "$d/old.json"
./give plan "$short" > "$d/new.json"
printf 7 | ./give run-plan "$d/old.json" -
printf 7 | ./give run-plan "$d/new.json" -
./give bundle --legacy-text "$short" "$d/old.zip"
./give bundle "$short" "$d/new.zip"
./give verify "$d/old.zip"
./give verify "$d/new.zip"
python3 - "$d" <<'PY'
from hashlib import sha256
from pathlib import Path
import json, sys
for name in ("old", "new"):
    data = (Path(sys.argv[1]) / (name + ".json")).read_bytes()
    doc = json.loads(data)
    print(doc["schema"], len(doc["bodies"][0]["exports"][0]["plan"]["steps"]), sha256(data).hexdigest())
PY
```

Expect `give.entries.v1` with 197 slots and `give.entries.v4` with 35. To reproduce the earlier `MS5111` at line 17, column 75, use `./give check --legacy-text examples/learn/Boxes.gv` on the full wording.

| Source operation | How to reproduce earlier builds |
| --- | --- |
| Check, plan, test or bundle a v3 file | Put `--legacy-text` immediately after `check`, `plan`, `test` or `bundle`. |
| Check imported declarations | Use `./give check --legacy-text --link MODULE.json SHA256 CLIENT.gv` or `./give check --legacy-text --package UNITS...`. |
| Link, retain separate bodies or compose | Put `--legacy-text` immediately after `link`, `package` or `compose`, before other options. The switch applies to all source compiled by that command, including pinned source modules. |
| Inspect or run an earlier plan | Emit the earlier plan explicitly, then use the matching plan consumer. The editor, `run`, source inspection and source replay use the new default. |
| Embed an existing plan or scalar library | Preserve the embedded artifact's version. Both modes can mix a pinned old plan with a new one. A mode never translates a pinned plan into another representation. |

## Versions and boundaries

For literal-only changes the table below gives the smallest enclosing formats. [Runtime formatting of a 64-bit integer](Format.md#formatting-signed-64-bit-integers) requires the next checked profile, even when mixed with literal fragments. Raw and interpolated syntax requires `give.bundle.v3` to rebuild from source. Empty text is still a text constant. Unchanged older envelopes remain readable. Missing payloads, unsupported versions and a version inconsistent with the contents fail validation.

| Layer | Version when required | Meaning |
| --- | --- | --- |
| [Computation](../Computation/PlanDocument.cs) | `monad.computation.v3` | An activity carries a `Text` constant. Other definitions can keep v1 or v2. |
| [Checked scalar](../Computation/ScalarPlan.cs) | `give.scalar.v9` | The main graph or a fold step contains a text constant. |
| [Scalar composition](../Computation/ScalarComposition.cs) | `give.composition.v3` | At least one part uses v9. A library retains each part and any module identities on its ports. |
| [Entry package](../Computation/EntryPackage.cs) | `give.entries.v4` | A retained body or its embedded library contains a text constant. |
| [Source bundle](../DeveloperPreview/tools.py) | `give.bundle.v2` | Rechecking the source uses the new rules, even for a private uncalled helper or a number folded from text. Its final plan can still use an older schema. v1 verification requests legacy expansion. |
| [Checked model converter](Tool/Program.cs) | `checked.text.1` | Select `./give model text` for a v4 **entry package**, with or without a library. Choose [numeric](Profile.md), [owned](Owned.md) or [linked](Linked.md) for their existing subsets. |

A bare plan alone does not establish arithmetic semantics. The converter requires the checked entry contract and its [profile limits](Profile.md#experimental-subset). A scalar plan by itself is a different input. The [independent JavaScript scalar reader](../PipelineJS/Scalar.md) accepts v9 and v10. The checked and guided .NET evaluators support the new values. The numeric deployment subset rejects an unsupported plan before generating code (`GV3010`). Text never changes the overflow rules of an older wrapping consumer.

## Meaning and representation

A `Text` occurrence produces one pure immutable `text` value with no operands. Keep its ID, signed guards and successful prerequisites. Referencing a local twice shares one producer. Two independently written literals remain two occurrences, even if their bytes are identical. A reader validates malformed or over-budget text in an unused local or untaken branch. Invocation demands only the chosen work. A literal cannot cause an implicit console write. An ordered write has its own resource and completion obligation.

The same first activity in JSON and in a listing is shown below. `literal` is the existing integer field. Only `Text` carries the additional `text` property, which must be a string. Omit it entirely on other operations. An empty string and an absent property have different meanings.

```json
{"id":1,"form":"constant","name":"Text","type":"text","inputs":[],"guards":[],"after":[],"effect":"pure","resource":null,"literal":null,"text":"Hi, \uD83D\uDCA1!"}
```

```text
%1: text = text "Hi, 💡!"
```

The listing uses JSON escapes. The compact instruction below has an opcode, result type, byte count and nine UTF-8 payload bytes. The message contains six Unicode scalars and seven UTF-16 units. No terminator is stored. No normalization, replacement, interning or ambient encoding is required. An unpaired surrogate or ill-formed UTF-8 fails.

```text
4e 03 09 48 69 2c 20 f0 9f 92 a1 21
```

[Format details](Format.md#text-constant-extension) describe the optional library, length and dependency encoding. The listing and compact format remain experiments. Keep original source files and hashes for exact provenance. A valid edit can describe a different program.

## Which limit applies?

| Limit | Count and failure |
| --- | --- |
| Source | The project reader counts up to 1,048,576 UTF-8 bytes, including escapes, comments and quotes. Invalid source bytes report their offset. Malformed escapes in quoted strings report `GV2020` at the first invalid escape. Legacy quoted strings use the full token range. |
| Work per body | The compiler targets 256 slots when splitting entry bodies. Verified entries can retain wider bodies. Only legacy mode has the separate 85-scalar literal limit and the expansion cost `3n − 1` for a nonempty literal. |
| Decoded constants | [Count](../Computation/TextConstants.cs) UTF-8 bytes at every occurrence, up to 1,048,576 per body and 8,388,608 across definitions, including the embedded library. Count a retained body once. Inlining the same helper twice can charge two occurrences. Source overages report `GV2024`. |
| Named constants | [Compile-time evaluation](../LanguageChecks/Language.md#named-constants) checks unused declarations too. The same byte limits bound a folded string and the collection of folded declarations. Concatenation and trimming can create up to 8,388,608 intermediate UTF-16 units per initializer, with at most 1,048,576 per value. |
| Encoded files | Scalar v1–v8 allow 1 MiB. Scalar v9 and v10 and compositions allow 16 MiB. Entry packages and checked models use host byte buffers. Escapes in JSON can use more bytes than the decoded value. The compact form must also fit when converted to the normalized package. |
| Bundles | A v1 plan may occupy up to 3 MiB in a 6 MiB ZIP. Later bundles allow a host byte buffer for the plan and 3 MiB of additional archive space. The source, test and manifest caps remain in force. |

For executable checks, run `python3 -B Experiments/StringConstants/migration.py` and `sh Experiments/ModelLanguage/check.sh`. The [full comparison](../StringConstants/) also retains the earlier isolated inline and pooled trials. Their files are separate from the production model.
