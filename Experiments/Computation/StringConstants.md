# A Unicode constant should cost one operation

**Decision implemented.** Give v3 now gives a quoted string one immutable `text` result with no inputs. Each occurrence keeps its source range, guards and success dependencies. The [production rules and migration guide](../ModelLanguage/Text.md) describe inline strict UTF-8 in a versioned checked model. This page records the [isolated design comparison](../StringConstants/), including the pooled alternative and the original failure.

## What a developer encounters

[The original Boxes program](../StringConstants/examples/Boxes.gv) prints four messages. One branch says `Enter a nonnegative box count.` and two branches use `" pencils."`. With `--legacy-text` the CLI reports `Boxes.gv(17,75): error MS5111: Data expansion exceeds 256 nodes.` The last suffix gets the underline. Changing only `"Invalid count."` in the [shortened lesson](../StringConstants/examples/short/Boxes.gv) to `"Check the number of boxes and try again, using a whole number."` reproduces the error at line 14, column 53. That edit happened on line 6.

[The legacy path](../../Compiler/DataCompiler.cs) decodes a JSON string, limits it to 85 Unicode scalars, constructs each scalar with `Const` and `CodePoint`, then emits a balanced concatenation tree. The cost for a nonempty literal of `n` scalars is `3n − 1`. Empty text costs three instructions to trim a space. [Expansion](../../Compiler/DataCompiler.Expansion.cs) charges all branches. The first over-budget instruction can occur well after the edit.

| Boxes source | File bytes | UTF-8 payload bytes across six sites | Expanded string slots | Whole body with expansion | Whole body with typed constants |
| --- | ---: | ---: | ---: | ---: | ---: |
| Short lesson | 549 | 58 | 168 | 197 | 35 |
| Original four messages | 574 | 83 | 243 | 272 | 35 |
| Only line 6 changed | 597 | 106 | 312 | 341 | 35 |

The short control in legacy mode has exactly 197 slots. The two larger totals are calculated full expansions, since the compiler stops at the limit. In all three cases the other 29 slots are identical. The trial checks the whole graph after omitting only the six text payloads. It also rejects a stale stdout chain or completion root. Raising the 256-slot limit would still make a wording change consume an unpredictable fraction of the available computation.

## Value and occurrence

1. Decode strict UTF-8 source, then interpret the existing quoted JSON escapes. Preserve the exact sequence of Unicode scalar values. Keep empty strings, embedded U+0000, combining marks, supplementary characters and a leading U+FEFF inside the quotes. Use no implicit normalization, case folding, replacement characters or final terminator. An escaped surrogate pair denotes one scalar. Reject an isolated surrogate or malformed input.
2. Treat `string` and `text` as the same built-in model type under today's [name resolution rules](../DeveloperPreview/Language.md). The value has no host dependency. A literal has no required effect. No implicit formatting, output or conversion happens when it is demanded.
3. Validate the whole artifact before linking. Check the type, UTF-8, lengths, references, guards, obligations and aggregate budget even in an unused local or an unselected arm. A well-formed dormant literal counts toward the static budget. It needs no evaluation or materialization at invocation. A reader may decode once during validation or retain strictly validated bytes.
4. Share immutable payload storage by exact equality only. Keep one occurrence per independently written use. Referencing a local twice shares one occurrence. Two messages that spell the same string still have independent writes. An earlier ordered failure can prevent a later write. A failing result must still drain independent completion roots.
5. Leave dynamic operations conditional. The trial concatenates a 524,289-unit value with itself. The negative branch still prints `ok`. The demanding branch fails the existing size check with no write. Folding that expression into an unconditional model error would change behavior. A mandatory source constant declaration may already require compile-time evaluation under its own contract.

## Count the right thing

[Letters.gv](../StringConstants/examples/Letters.gv) uses `"A💡e\u0301\u0000"` and `"\u0041\ud83d\udca1e\u0301\u0000"`. The two spellings are interchangeable as values. They are distinct pieces of source.

| Unit | First | Second | Consumer |
| --- | ---: | ---: | --- |
| Encoded source bytes, including quotes | 20 | 33 | Project reader and exact source hash |
| Source UTF-16 units, including quotes | 18 | 33 | Original editor range and diagnostic underline |
| Decoded UTF-8 bytes | 9 | 9 | Literal payload and encoded byte count |
| Unicode scalars | 5 | 5 | `CodePointCount` and `CodePointAt` |
| Decoded UTF-16 units | 6 | 6 | `Length` and runtime text limit |

One visual character can contain several scalars. The last two rows come from [scalar execution](../MapExecution/ScalarRunner.cs) and the [runtime library](../Runtime/Library.cs). Neither counts grapheme clusters. A file's initial UTF-8 BOM counts toward the [project reader's](../../Compiler/GiveProject.cs) 1,048,576-byte source cap before it is stripped. Measuring source bytes again after escape decoding would give incorrect answers.

**Trial budgets.** Keep the 256-slot body limit. Check a 16 MiB representation limit before decoding. Bound one decoded literal and the sum of payload bytes per occurrence in the trial's single body to 1,048,576 UTF-8 bytes. Apply the sum before deduplication to both forms. A repeated pool reference otherwise allows the accepted program to depend on the writer. Independently cap pool storage and check each length against remaining input before reading. No runtime limit changes. In particular, text concatenation limits UTF-16 units while conversion to bytes has its own limit.

**Production budgets.** The selected profile allows up to 1,048,576 decoded UTF-8 bytes per body and 8,388,608 across definitions. Charge a shared library once in its containing package. Count separately inlined occurrences each time they appear. Both sizes are independent of serialized representation limits. The [actual reader](TextConstants.cs) and [source tests](../LanguageChecks/TextConstantChecks.cs) cover these boundaries.

## Inline or shared storage

[The code](../StringConstants/model.py) uses the same typed program in every case. Both compact candidates use minimal unsigned base-128 lengths. Inline stores a UTF-8 payload following each `Text` tag. The pooled candidate stores distinct values in first-use order and uses a zero-based reference per occurrence. The listing always carries the actual value at the use. It remains usable without a separate table.

| Program | Readable bytes | Inline bytes | Pooled bytes |
| --- | ---: | ---: | ---: |
| Short lesson | 3,059 | 296 | 293 |
| Original four messages | 3,084 | 321 | 318 |
| Only line 6 changed | 3,107 | 344 | 341 |
| Letters | 1,494 | 132 | 127 |
| Two identical 256-byte messages | 998 | 547 | 292 |
| Two different 256-byte messages | 998 | 547 | 550 |

Boxes repeats one nine-byte suffix. Pooling removes its length and payload, then adds a count and six references. Net saving is three bytes. The two larger examples hold instruction shapes and lengths fixed and change only equality of the values. The shared form saves 255 bytes for identical messages and adds three for distinct messages. These are full artifact lengths under the trial grammar. They establish no runtime cost or typical distribution.

**Recommendation.** Prefer inline storage for a first implementation. It keeps each use editable without renumbering other payloads. Never require interning for equality or correctness. Reconsider a deterministic shared section when actual libraries show enough repetition to justify reference validation, edit sensitivity and an additional encoding. The choice does not affect the source spelling.

### Reproduce the representation

The [reader and writer](../StringConstants/model.py) and [independently specified greeting bytes](../StringConstants/test_model.py) define the exact trial grammar. A [hand-written listing](../StringConstants/examples/Greeting.glt) needs no compiler. No production reader uses these tags.

* `.glt` is strict UTF-8 JSON with `profile` equal to `literal.lab.0`. Specify a qualified `entry`, consecutive `steps` from 1, `result` and a `complete` array. Each slot specifies `id`, `type` and `op`. Only parameters, integers and text have a `value`. Omit absent input, guard, prerequisite and predecessor fields. Reject repeated or unknown members. A text value is a quoted JSON string.
* `.gli` starts with `47 4c 54 00 49`. `.glp` uses `47 4c 54 00 50`. Follow with the length and bytes of the entry name. For the pooled form, include the table count and length-prefixed UTF-8 strings. Reject duplicate, invalid, unused, reordered and missing entries. Then encode the slot count and slots. Finish with the result ID and a counted list of remaining completion roots. Reject trailing data.
* A slot tag has the operation in bits 0–4, the type in 5–6 and a dependency flag in bit 7. [The ordered signatures](../StringConstants/model.py) give the opcode and arity. Type codes are 0 for int, 1 for bool and 2 for text. The one leading int parameter has implicit index zero. Integer payloads and signed guard references use 32-bit ZigZag. Text carries its length and bytes or table index. Append operand IDs in declared order. If present, the mask flags a counted guard list, counted `after` list and a previous write ID in bits 0, 1 and 2 respectively, followed by those fields in that order. All integers are minimal unsigned base-128, low group first, after any ZigZag conversion.
* The sole ordered instruction is `WriteLine` on stdout. Validate its preceding write, guard visibility, operand types, successful prerequisites and completion roots. A single unguarded int exit and all remaining roots must settle. A lower bound or exact hash for a valid byte string cannot establish which program the sender intended. In the original example, 692 inline and 631 pooled single-bit edits still describe valid programs. Every accepted neighbor reproduced its own bytes and executed on five inputs.

## Diagnostics and migration

**Diagnostics.** The malformed literal diagnostic `GV2020` points to the first invalid escape in a quoted Give string. Legacy layouts retain the full token range. `MS5111` still reports excess slot expansion and the 85-scalar limit under `--legacy-text`. The current binder reports `GV2024` for a decoded byte overage. The [editor checks](../StringConstants/editor.py) cover the original and modified Boxes, escapes, supplementary characters, the earlier scalar boundary and unsaved repairs. The [combined checks](../StringConstants/check.py) compare both lowering modes. The trial's `build` report retains the old diagnostic and identifies line 6, column 27 as the start of the largest contributor in the original, 89 slots for 30 scalars.

**How to read an error.** First distinguish a source file's byte count from decoded data and slots. The compiler maps escapes to UTF-16 source positions and reports an invalid source byte by offset. A body that expands over the decoded limit reports the offending occurrence and cumulative byte count. A malformed compact value is identified by slot and document position. See the [full boundaries](../ModelLanguage/Text.md#which-limit-applies).

**Compatibility.** The new `Text` instruction carries its own string property. The integer immediate retains its original meaning. Rebuild an existing v3 source with `--legacy-text` to request the old expansion and its original limits. The compiler never chooses a representation by size. Keep published files intact. Rebuilding by default can change plan bytes and require new downstream pins even when a source module is unchanged.

The [combined check](../StringConstants/check.py) verifies the original short package at SHA-256 `7c9ecf1b100404cfc68c4ec85d8f8ade70be1e108703c858b454b6934f43f38a`, compares its owned conversion and rejects trial encodings in the model converter. [The adapter](../StringConstants/Program.cs) uses temporary typed calls and pure probes to compare two execution paths. The trial interpreter reads typed payloads directly. The [production controls](../StringConstants/migration.py) use the actual compiler, independently authored bytes and public runners without this adapter.
