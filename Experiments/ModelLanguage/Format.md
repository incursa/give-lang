# Two encodings of checked entry profile 1

Read the [semantic profile](Profile.md) first. Both encodings are prototypes. An unknown format version, arithmetic profile, type, operation or obligation fails before linking. Decode from bounded input, validate every declaration and derive all proofs again. Never infer checked arithmetic from a bare PlanDocument.

## Text

[Quote.gasm](examples/Quote.gasm) is the complete listing for the Python example. Use strict UTF-8 without a byte order mark. ASCII spaces, tabs, CR and LF separate tokens. A `#` comment extends to the end of a line. Canonical output uses LF, no comments and ordinal import and definition order. Keywords are case sensitive. Identifiers use ASCII letters, digits and underscores, with no leading digit. Qualified names require at least two nonempty identifiers separated by dots. Host imports begin with `host.`.

```text
file        = "give.model.0" "checked.entries.1" import* definition+
import      = "import" qualified list(type) "->" type effect
effect      = "pure" | "read" | "ordered" identifier [list(identifier)]
definition  = ("private" | "export") qualified list(parameter) "->" type
              instruction* "result" slot ["complete" list(slot)] "end"
parameter   = slot ":" type
instruction = slot ":" type "=" expression
              ["when" list(guard)] ["after" list(slot)] ["previous" slot] ["join" list(slot)]
expression  = "const" signedDecimal | ("call" | "invoke") qualified list(slot)
              | intrinsic list(slot)
type        = "i32" | "i64" | "bool"
guard       = ("+" | "-") slot
slot        = "%" positiveDecimal
list(x)     = "(" [x ("," x)*] ")"
```

Parameters come first, then instructions with consecutive IDs. Each operand names a previously declared typed slot. The checked registry validates the referenced signature. The call target is a definition name. Invoke targets a declared host import. Every import must occur and match the inferred signature. A guarded producer is visible only in scope or to its matching Select arm. Guard order is outermost first. After is a distinct success prerequisite. For an ungrouped resource only a noninitial ordered occurrence has a previous slot. Grouped accesses always have a join, even an empty one. The completion list excludes the result. Check every redundant predecessor and root against the plan.

## Compact framing

Read the following fields in order. The magic is five bytes `47 4D 4C 00 01` (GML, experiment version 0, checked profile 1). Readers reject trailing data.

| Symbol | Bytes |
| --- | --- |
| B | One unsigned byte. |
| U | Minimal unsigned little-endian base-128 integer, at most 32 bits. Each byte contains seven payload bits. The high bit means another byte follows. |
| S | Signed i32 as U using ZigZag. Zero maps to 0, −1 to 1, +1 to 2. |
| N | B length, then that many ASCII name bytes. Full qualified names keep references stable across body edits and insertions. |
| T | B with 0 for i32, 1 for i64, 2 for bool. |
| V(X) | U count, then that many X values. Local references are U, starting at 1. |

After the magic, read V(import) and V(definition). Each list is in strictly ascending ordinal name order. There is no global assignment of operation occurrence IDs.

* An import has N name, V(T) inputs, T output and B effect (0 pure, 1 read, 2 ordered). Ordered appends N resource and V(N) groups. Zero groups means exclusive use of the ungrouped receiver.
* A definition has N name, B visibility (0 private, 1 export), V(T) parameters, T result type, V(instruction), U result, V(U) additional completion roots. Parameters correspond to the leading argument activities. The rest of the IDs follow by ordinal within that body.
* An instruction starts with a B tag. Bits 0–4 identify the operation. Bits 5–6 encode its type. Bit 7 marks an obligation section. A constant carries S instead of inputs. A call or invoke carries N target before its V(U) inputs. All other instructions carry V(U) inputs.
* When the obligation bit is set, a nonzero B mask follows the payload. Append the selected fields in this order. Mask bit 0 means nonempty V(S) signed guards, bit 1 means nonempty V(U) After, bit 2 means U previous and bit 3 means V(U) join. Other bits must be zero. A present empty join differs from an absent join.
* Counts and names are checked before field allocation. The [profile limits](Profile.md) apply, together with at most 16 incoming group predecessors and 255 additional roots. Structural checks bound decoding. Whole-program execution can still create many dynamic call frames.

| Code | Text | Contract |
| --- | --- | --- |
| 0 | const | Signed i32 literal |
| 1 | select | i32 predicate and two values of the declared type |
| 2 | call | Typed, demand-driven pure helper |
| 3 | invoke | Typed host operation with explicit effect |
| 4 | copy | One operand of the result type |
| 5, 6, 7 | add.checked, sub.checked, mul.checked | Both inputs and result have one signed width |
| 8, 9 | widen, narrow.checked | i32 to i64, or checked i64 to i32 |
| 10 | require | i32 predicate and a payload of the result type |
| 11 | less | Same-width signed pair to i32 truth flag |
| 12, 13, 14 | greater, atleast, atmost | Same-width signed pair to bool |
| 15, 16 | truth, flag | Nonzero i32 to bool, or bool to i32 zero or one |

See [the independent 35-byte fixture](author.py) for field-by-field construction. The two checked formats preserve all fields in the declared subset, including group sequence, dormant operations and explicit guards. They do not encode comments, source spans, schedules, observations, proofs, bindings or provider identity. A model exposes behavior and offers no confidentiality.

## Identity and comparison

SHA-256 of an artifact identifies its exact bytes, including presentation choices. Existing pins continue to refer to those exact bytes. Tests compare normalized checked packages using EntryPackage.Write after reading each representation, then separately require deterministic canonical text and binary re-encoding. Changing whitespace or declaration order can leave a normalized package unchanged. Two different graphs can also happen to produce the same observations. Neither normalized equality nor a finite set of observations proves general behavioral equivalence.

## Owned entry extension

Use this separate [experimental profile](Owned.md) for local records and all six owned primitives. The original text grammar and compact framing above still describe `checked.entries.1`. Both representations of the new profile retain the existing checked [entry semantics](../Computation/ApplicationBoundaries.md).

Text adds declarations before imports. The new alternatives below extend the old grammar except for the replacement file header.

```text
file        = "give.model.0" "checked.owned.1" record* import* definition+
record      = "record" qualified list(field)
field       = identifier ":" type
type       += "text" | "bytes" | "lines" | qualified
expression += "make" list(slot) | "field" identifier list(slot)
```

A record's final name and each field name are single identifiers of up to 200 characters. The preceding owner is one or more dot-separated identifiers of at most 200 characters in total. Dotted owners are valid. A record type reference can therefore occupy 401 characters. Other qualified symbols keep the original 200-character limit. `make` consumes exactly the declared fields in order. `field` consumes one earlier receiver of the correct type. A nested type must be declared first and have the same owner. Each local name has one layout. Unused declarations fail. The [layout verifier](../Computation/RecordLayout.cs) checks nesting depth. Record tables and expanded descriptors must fit host storage. Readers check expanded types and the normalized package against the available byte buffer.

Read the magic `47 4D 4C 00 02`, then `V(record)`, `V(import)` and `V(definition)`. Apply the compact framing rules above with these changes.

* A record contains `N owner`, `N simple-name` and `V(field)`. Each field contains `N name` and `T type`. Sort records by increasing tree depth, starting at one for records with only primitive fields. Break ties by ordinal qualified name. A reference to a record must use an earlier table entry.
* Every `T` is a minimal `U`. Types 0 through 5 are `i32`, `i64`, `bool`, `text`, `bytes` and `lines` in that order. A record uses 6 plus its zero-based table index. Each unqualified child descriptor inherits the exact local owner when reconstructed as a slot type.
* Every instruction begins with `B tag` followed by `T result-type`. The low seven tag bits encode the opcode. Bit 7 marks the same obligation section as before. `field` carries a `U` leaf offset before its `V(U)` inputs. The offset counts preceding primitive leaves in a depth-first, left-to-right traversal. In [Send.gasm](../../examples/invoice/Send.gasm), `Item` occupies the first two leaves. `Note` starts at 2, although it is the second field. Only offsets of direct fields of this receiver are valid. No byte offset or machine layout is implied.
* Opcodes 0 through 16 keep their names and behavior. The table below completes the vocabulary in code order. Use the [intrinsic signatures](../Computation/ScalarPlan.cs), [entry restrictions](../Computation/EntryRegistry.cs) and [checked integer rules](../Computation/CheckedInteger.cs). For example, `const64` takes high and low i32 operands. Only `const` has an immediate literal.

| Codes | Spellings in order |
| --- | --- |
| 17–21 | `not`, `same`, `different`, `nonzero`, `const64` |
| 22–28 | `div.checked`, `mod.checked`, `rotate.left`, `rotate.right`, `shl`, `shr`, `ushr` |
| 29–31 | `bit.and`, `bit.or`, `bit.xor` |
| 32–36 | `byte.checked`, `byte.at`, `byte.count`, `byte.replace`, `bytes.concat` |
| 37–42 | `utf8`, `utf8.decode`, `hex`, `unhex`, `base64`, `unbase64` |
| 43–50 | `scalar`, `scalar.at`, `scalar.count`, `utf16.length`, `trim`, `concat`, `i32.parse`, `i32.format` |
| 51–59 | `lines.split`, `lines.trim`, `lines.nonempty`, `lines.distinct`, `lines.sort`, `lines.reverse`, `lines.join`, `lines.append`, `lines.count` |
| 60–61 | `make`, `field` |

The [Python producer](author.py) constructs the compact guest list from individual bytes. A byte change can still yield a different valid program, including a change to a name, constant or demanded input. Validate exact artifact identity separately when a consumer depends on it.

## Linked entry extension

[The complete service exercise](Linked.md) selects `checked.linked.1`. This separate profile requires an embedded scalar composition. It extends the owned type and instruction tables. Its normalized JSON uses the existing `give.entries.v2` or `give.entries.v3` as determined by [EntryPackage](../Computation/EntryPackage.cs). Scalar and composition versions are derived and checked independently. The profile cannot be used to relabel a plain entry package.

```text
file        = "give.model.0" "checked.linked.1" record* descriptor*
              part+ route+ import* definition+
descriptor  = "type" identifier "=" quotedPort
part        = "part" key ["input" pin] ["output" pin]
              "main" body ("step" stepKey body)* "end"
body        = list(parameter) "->" type instruction*
              "result" slot ["complete" list(slot)] "end"
route       = "route" key list(key)
key         = identifier ("." identifier)*
type       += identifier
expression += "use" key list(slot)
              | ("fold.count" | "fold.bytes") stepKey list(slot)
              | "field" unsignedDecimal list(slot)
```

* A descriptor declares a nonprimitive port that is outside the local record table. Quote the exact checked spelling between ASCII double quotes with no escapes. The alphabet is ASCII letters, digits, `_ . ( ) @`. The spelling must satisfy the existing scalar or entry verifier at every occurrence. Examples include `"state.int.long"`, `"view"`, `"option.int"` and `"record.Counter.total.int"`. A module-qualified entry port uses the suffix `@` and its lowercase SHA-256 identity. Pin clauses quote the 64 lowercase hexadecimal digits alone. Unpinned and pinned records have distinct identities. A scalar record within a part uses just its layout. Its module identity belongs to the corresponding port on that part.
* A descriptor label is a single identifier of at most 200 characters. It cannot shadow a primitive. The writer assigns `t0`, `t1` and so on in ordinal order of the raw descriptors. Unused, duplicate or locally owned descriptors fail. Declare local records as in the owned profile. Descriptive aliases and comments in the input text have no effect on the compact representation.
* Part and route keys have at most 200 characters each and can be unqualified. Step names are local to their part and contain 1–200 ASCII letters, digits or underscores, including a possible leading digit. The name `main` is reserved here. Use a numeric field index inside a part to read a zero-based primitive leaf or state component. Use the direct field name in an entry. A route calls the specified parts in order, including repetitions. `use` invokes that route. `call` still targets an ordinary private or public pure definition. Scalar publication instructions construct results, without an implicit host effect.
* Require 1–256 parts, 1–256 routes, 1–64 calls per route and 0–16 distinct fold steps per part. The normalized package includes every entry, part and step once, including parameters and unused bodies. Readers reject expansions that cannot fit even the fixed JSON framing, then verify the normalized encoding. Body and operand counts follow available storage.

Read magic `47 4D 4C 00 03` followed by `V(record)`, `V(descriptor)`, `V(part)`, `V(route)`, `V(import)`, `V(definition)`. Use the owned framing with these additions.

* Each descriptor has a minimal `U` byte count followed by exactly that many ASCII bytes. Sort by ordinal port spelling. Type codes continue immediately after the last local record code, starting at 6 when the record table is empty.
* Each part has `N key`, `B flags`, optional input pin, optional output pin, one main body and `V(step)`. Flags bit 0 selects input and bit 1 selects output. All other bits must be zero. Each selected pin contributes 32 raw bytes in hex-pair order. A step is `N stepKey` followed by one body. A body is exactly the suffix of the owned definition following name and visibility, beginning with `V(T)` parameters and ending with completion roots.
* Each route has `N key` and `V(N partKey)`. Sort part, step and route declarations independently by ordinal name. Never sort a call list. Codes 62–64 carry `N` for the target before the operand list. The scalar variant of code 61 carries the leaf or state index as `U`. Other new instructions have an operand list, with the existing optional obligation section. The surrounding verifier restricts which operations may occur in each kind of body.

| Codes | Spellings in order |
| --- | --- |
| 62–64 | `use`, `fold.count`, `fold.bytes` |
| 65–67 | `pack`, `record.error`, `record.recover` |
| 68–71 | `error`, `optional.value`, `value.default`, `recover` |
| 72–73 | `slice`, `retain` |
| 74–77 | `publish.option`, `publish.result`, `publish.record`, `publish.record.result` |

See [the independent producer](author.py) for one complete program, including the five-byte encoding of the signed seed. [Quota.gasm](examples/Quota.gasm) uses the same pin on a producer and its consumer and on a separate entry projection.

## Text constant extension

[Run the same message three ways](Text.md) with `./give model text`. The profile requires a checked `give.entries.v4` package, including at least one text constant in a body or embedded scalar library. The earlier profiles reject it. A text argument alone never requires this extension.

```text
header      = "give.model.0" "checked.text.1"
expression += "text" jsonString
```

Use the [linked grammar](#linked-entry-extension) with an optional library. Keep records, named ports, parts, routes, imports, private definitions and completion obligations. The literal token is a single JSON string delimited by ASCII double quotes. A space, comment marker or parenthesis inside the string belongs to its value. Escapes must decode to Unicode scalar values. Canonical text retains visible Unicode and escapes quotes, backslashes, controls, U+2028, U+2029 and U+FEFF. Preserve the exact scalar sequence.

* Binary framing begins `47 4D 4C 00 04`. The six vectors follow in linked order. Always encode the descriptor, part and route counts, even when all three are zero. A part and its routes must form a valid scalar composition if present.
* Instruction 78 (`4E`, or `CE` with a dependency section) has result type 3 (`text`). Write a minimal unsigned base-128 byte count `U`, then exactly that many strict UTF-8 bytes, with no trailing zero or operand vector. Use zero bytes for the empty string. Any guard or `after` section follows the payload in the usual order. The operation is pure. It has no resource or effect predecessor.
* Validate all occurrences. Reject invalid UTF-8, unpaired surrogate escapes, an inconsistent type, truncated or overlong counts, a text operand vector or a missing payload. Check the [decoded and representation limits](Text.md#which-limit-applies) before accepting the program. Count repetitions by occurrence, including values that an invocation might never demand.

[The Python example](../StringConstants/migration.py) constructs every byte of [Words](examples/Words.gasm). [The reader and writer tests](Checks/TextChecks.cs) cover bad prefixes, changed bytes, guards and completion. The old opcode, type and profile numbers are unchanged.

## Formatting signed 64-bit integers

Write [Balance.gasm](examples/Balance.gasm) directly or package `namespace Ledger; public string Balance(long n) { return $"Balance: {n}"; }`. Both routes describe one public entry. Its input is a signed 64-bit integer. Its output is text. The [independent Python writer](../StringConstants/migration.py) constructs the same 54 bytes as the converter.

```sh
out=$(mktemp -d)
./give model format Experiments/ModelLanguage/examples/Balance.gasm "$out/balance.gmb"
./give model format "$out/balance.gmb" "$out/balance.json"
./give model format "$out/balance.json" "$out/again.gasm"
cmp "$out/again.gasm" Experiments/ModelLanguage/examples/Balance.gasm
```

- Select `give.model.0 checked.format.1` with `./give model format`. Binary header `47 4D 4C 00 05` keeps the profile-4 sections, including the optional library. Admit instructions 0–79. Instruction 79 (`4F`, or `CF` with obligations) is `i64.format(%n)`. Use result type 3, an ordinary vector of exactly one slot of type 1, then any obligations. A text constant is optional. At least one `FormatLong` instruction must occur in the package or library, even if dormant.
- `FormatLong` is a pure `apply`. Render base ten with ASCII digits, a leading minus only for a negative value and no leading zeroes. Zero is `0`. The smallest value prints `-9223372036854775808`. Preserve failure and demand on the input. `i32.format` retains its 32-bit contract. An interpolated `bool` uses `flag`, two guarded literals and `select`. A string hole reuses its ordinary text value.
- A body needs no new generic edges. Its computation schema remains the one selected by the graph, including v3 for an actual `Text` payload. An occurrence of `FormatLong` selects `give.scalar.v10` for its scalar, `give.composition.v4` for the containing composition and `give.entries.v5` for a retained definition or linked library. Those documents have the same 16 MiB bound. A folded constant can keep the existing typed text schema. The checker rejects a mismatched profile in either direction.
- The [source bundle](../DeveloperPreview/README.md#test-and-share-a-standalone-project) tracks the syntax needed for rebuilding. Raw and interpolated strings select v3, even in uncalled helpers. The source and module formats continue to carry literal source spelling. `--legacy-text` rejects the new syntax. The earlier converter profiles and previously released instructions retain their numbers and behavior.

[Checks](Checks/FormatChecks.cs) exercise signed limits through direct and linked definitions, wrong operand types, older tags, every truncated prefix and all single-bit edits. [The source tests](../ExpressionChecks/StringTemplates.cs) compare four repeated holes and separate expressions. Four repeated occurrences need 14 slots including separators and concatenations. The original arithmetic expansion exceeded 256.

## Local byte views

Select `give.model.0 checked.views.1` with `./give model views`. [Window.gasm](examples/Window.gasm) accepts owned bytes, an offset and a length. It borrows a range and returns an owned copy. The [independent byte writer](../ExpressionChecks/indexing.py) constructs all 50 bytes from the field values. The [model checks](Checks/ViewChecks.cs) cover round trips, mixed linked code, old profile refusals, malformed inputs, invalidated prefixes and all single-bit edits.

```sh
out=$(mktemp -d)
./give model views Experiments/ModelLanguage/examples/Window.gasm "$out/Window.gmb"
./give model views "$out/Window.gmb" "$out/Window.json"
./give model views "$out/Window.json" "$out/Window.gasm"
cmp Experiments/ModelLanguage/examples/Window.gasm "$out/Window.gasm"
```

- The binary header is `47 4D 4C 00 06`. Keep the profile-5 layout, opcodes 0–79 and obligations. For a package without records the first descriptor is type 6. Window declares one descriptor with length 4 and bytes `76 69 65 77` for `view`, then zero parts, routes and host imports. The descriptor table is independent of the presence of linked code.
- `slice` (72) takes `bytes` or a live `view` followed by two `i32` values. Both start and length must be nonnegative and the entire interval must fit within the current receiver. A zero length at its end is valid. `retain` (73) takes one view and returns independent bytes. `byte.at` and `byte.count` read the current view. An unchanged read, a guarded choice or a requirement can carry a view within its frame.
- [Block operations](Blocks.md) select `give.entries.v8`. Otherwise [loops](Loops.md) select `give.entries.v7`. Otherwise select `give.entries.v6` exactly when a retained body contains a `view` slot, including an unused one. It takes precedence over profiles 4 and 5. Entry parameters, results, record leaves, host calls and scalar handoffs remain closed to views. A view entirely inside a linked scalar was already representable and imposes no new version. The other profile numbers and their encodings stay fixed.

## Owned record results

`give.model.0 checked.records.1` uses profile byte 9. Choose this profile when a retained export returns a public owned record and the package needs no [primitive extension](#primitive-values). It includes the checked instruction vocabulary through blocks. Record layouts keep the existing field order, nominal owner and nesting. The exported signature in the listing and the equivalent type references in the compact body declare the result. A private function returning a record alone requires no new profile.

The [Next example](examples/Result.gasm) returns `Reader.Pair` from `Reader.Next`. It adds one with checked arithmetic. An input of 41 publishes fields 41 and 42. The maximum signed 32-bit input fails on the second field and publishes nothing. To run it, choose new output paths and use the following commands from the checkout root.

```sh
mkdir -p tmp
./give model records Experiments/ModelLanguage/examples/Result.gasm tmp/next.gmb
./give model records tmp/next.gmb tmp/next.json
printf '%s\n' '{"id":"a","entry":"Reader.Next","args":["41"]}' | ./give serve tmp/next.json
```

The compact example is 71 bytes. The model requires no callback, library, source file or implementation-specific projection. The [independent test](../RequestHost/retained_records.py) builds the bytes without the writer and compares the listing and the result of compiling the separate source.

For deployment, `give.entries.v9` adds a nonempty `recordResults` array to the ordinary package. Each object carries `name`, `inputs` and `output`. Every published product needs exactly one matching contract. The output descriptor includes its `@unit.` owner. The reader compares every signature with the verified plan, checks that the defining namespace owns the result, and rejects borrowed or hidden edges at the applicable boundary. Source binding checks public visibility. The standalone model has only its declared exports, type identities and checked dependencies. Existing versions reject the additional declaration. Version 9 takes precedence over wide records, blocks, loops, views and text. Field completion uses the existing product demand mechanism. It adds no opcode and grants no provider permissions.

## Primitive values

Use `give.model.0 checked.primitives.1` with profile byte 10 and magic `47 4D 4C 00 0A`. [HighBit.gasm](examples/HighBit.gasm) takes the high bit of a 64-bit word and returns both the bit and a new unsigned value. A second export checks an integer code point. Start with the listing or use the [independent byte writer](../ExpressionChecks/primitives.py).

```sh
mkdir -p tmp
out=$(mktemp -d tmp/words.XXXXXXXX)
./give model primitives Experiments/ModelLanguage/examples/HighBit.gasm "$out/words.gmb"
./give model primitives "$out/words.gmb" "$out/words.json"
./give model primitives "$out/words.json" "$out/words.gasm"
cmp Experiments/ModelLanguage/examples/HighBit.gasm "$out/words.gasm"
printf '%s\n' '{"id":"top","entry":"Words.ClearTop","args":["18446744073709551615"]}' \
  '{"id":"guitar","entry":"Words.Scalar","args":["127928"]}' | ./give serve "$out/words.json"
```

The compact file has 110 bytes. The first reply contains `before` equal to `"1"` and `after` equal to `"9223372036854775807"`. The second contains `"🎸"`. Both replies require no provider or compiler. The signed and unsigned inputs never pass through a floating-point value.

The framing follows the [record profile](#owned-record-results) with eight additional primitive codes. Keep codes 0–5 for `i32`, `i64`, `bool`, `text`, `bytes` and `lines`. Codes 6–13 are `i8`, `u8`, `i16`, `u16`, `u32`, `u64`, `bit` and `char` in that order. The first local product code is 14. Earlier profiles retain the meaning of all their codes.

The `const` payload remains a signed 32-bit integer. It can now denote an exact value of any added primitive type. Validate the whole value while loading, even in an unused instruction. For `char` use the scalar number with no implicit normalization. Reject negatives, surrogate code points and values above 1114111. A `bit` constant must be 0 or 1. Use `const64` for `i64`. The upper half of the `u32` range can use `cast.checked` on a positive `i64`, and a full `u64` can use `const.u64`.

| Code | Spelling | Checked behavior |
| --- | --- | --- |
| 86 | `cast.checked` | Convert between integer widths or between an integer and a bit or character. Reject an invalid code point with `InvalidValue`, and an out-of-range number or bit with `Overflow`. |
| 87 | `const.u64` | Assemble two `i32` inputs as high then low 32-bit patterns. |
| 88 | `format` | Render an added integer or bit as invariant decimal text and a character as its single scalar. |
| 89 | `bit.not` | Complement a bit or an integer at its declared width. |
| 90, 91 | `bit.at`, `bit.at.end` | Read a bit by zero-based significance or one-based distance from the most significant end. |
| 92, 93 | `bit.with`, `bit.with.end` | Replace a bit at that position and produce the same integer type as the first operand. |

The index can have any integer width. Check it before forming a shift count. `Bounds` covers a missing position, including distance zero from the high end. A dormant bad index does not raise a fault. It must still have the right type. Width-specific arithmetic, shifts, rotations, comparisons and Boolean conversion of comparisons use the existing operations. Bitwise operations on bits return bits. A guard never consumes a bit directly.

Use `give.entries.v10` for packages needing these operations or types. A public record result still needs its exact `recordResults` declaration. The corresponding scalar and composition envelopes are `give.scalar.v13` and `give.composition.v7`. Select the lowest applicable earlier profile for programs that need none of these extensions. Changing only the profile label cannot turn a primitive plan into an older one. The [source rules](../DeveloperPreview/Language.md#integers-bits-and-characters) describe which conversions the compiler inserts.

## Character iteration and text equality

Use `give.model.0 checked.characters.1` (profile byte 11, magic `47 4D 4C 00 0B`) for a package using text equality or scalar iteration over text. [Letters](examples/Letters.gasm) is a complete example written directly in the model language.

```sh
out=$(mktemp -d)
./give model characters Experiments/ModelLanguage/examples/Letters.gasm "$out/letters.gmb"
./give model characters "$out/letters.gmb" "$out/letters.json"
./give model characters "$out/letters.json" "$out/letters.gasm"
cmp Experiments/ModelLanguage/examples/Letters.gasm "$out/letters.gasm"
printf '%s\n' '{"id":"count","entry":"Letters.Count","args":["A🎸!skip"]}' | ./give serve "$out/letters.json" --iteration-limit 3
```

The result is 2. The third visit reads `!` and stops. No remaining scalar is admitted. The host verifies a complete, valid Unicode input before execution. Iteration itself has no prior counting pass. Observers receive `count = -1` for text and a running count of visits. Quotas and cancellation are checked before access. These rules apply to a direct plan and to retained calls.

- `same` and `different` accept a pair of `text` operands and produce `bool`. Compare the complete sequence of scalar values without normalization or locale handling. Preserve the operand dependencies even for an empty string. The operation numbers are unchanged. The profile distinguishes this extension to their signatures.
- Opcode 94, `iterate.text`, carries a private step name and the [ordinary iteration operands and effect claim](Loops.md). The source is `text`. Each item is `char`. The step's first formal and next value match the state type. Additional parameters retain their original demand. A borrowed reference cannot escape through the result. The step must consume the correct item type even when its caller is dormant.
- Use `give.scalar.v14`, `give.composition.v8` and `give.entries.v11` when these operations are present. A record result keeps its explicit descriptor. Source units requiring either feature select `give.module.v7` and source archives use `give.bundle.v15`. A dormant source definition can require a new source reader while the emitted graph retains the older schema.
- Older readers, mislabeled graphs and unsupported profiles reject the new operations. For JavaScript use the [scalar reader](../PipelineJS/Scalar.md). Numeric targets still reject strings. [Independent checks](../ExpressionChecks/characters.py) assemble the compact bytes, check both readers and exercise stale pins, package downgrades and the console.

## Retained value recovery

Use `give.model.0 checked.recovery.1` (profile byte 12, magic `47 4D 4C 00 0C`) for `give.entries.v12`. It requires at least one of the four operations below in a retained definition. Its other capabilities include those of the characters profile. [Reading](examples/Reading.gasm) has two functions, each with one `unhex` operation. Both accept mixed-case pairs of hex digits. `Reading.Error` returns 0 for the empty string and 5 for `"zz"`. `Reading.Value` returns empty bytes in either case. No source compiler is needed to author the listing.

```sh
out=$(mktemp -d)
./give model recovery Experiments/ModelLanguage/examples/Reading.gasm "$out/read.gmb"
./give model recovery "$out/read.gmb" "$out/read.json"
./give model recovery "$out/read.json" "$out/read.gasm"
cmp Experiments/ModelLanguage/examples/Reading.gasm "$out/read.gasm"
printf '%s\n' '{"id":"1","entry":"Reading.Error","args":["zz"]}' '{"id":"2","entry":"Reading.Value","args":["00ff"]}' | ./give serve "$out/read.json"
```

The wire numbers retain their existing meanings. The change is where they can occur. In the table, `T` denotes one owned scalar type. Inputs use ordinary ordered references and the operations have no additional encoded payload.

| Opcode | Form | Demand and result |
| --- | --- | --- |
| 68 | `error(T) -> i32` | Demand the input and return its checked error code or 0. |
| 69 | `optional.value(i32, T) -> T` | Demand the tag. Zero gives the default. Otherwise demand the second operand and propagate its result or failure. |
| 70 | `value.default(T) -> T` | Demand the input. On a checked failure return its type's default. |
| 71 | `recover(T, T) -> T` | Demand the first input. Demand the second only on a checked failure of the first. A failing fallback propagates. |

Error codes are 1 for overflow, 2 for division by zero, 3 for bounds, 4 for a failed contract and 5 for invalid data. Defaults are zero for integers and bits, U+0000 for `char`, false for `bool` and empty values for text, bytes and lines. Borrowed views, records, iteration states and call permissions cannot be used as `T`. A checked projection can supply a scalar.

An observation leaves the producer's outcome intact. Another demand can see the same failure. Normal guards, successful predecessors and whole-product obligations still apply. A failure from a host callback or iteration observer cannot become a checked value, even when the exception has the same kind as an arithmetic failure or a separate input failed first. Cancellation and exhausted quotas also escape. Completed callbacks remain observable regardless of later publication. A linked scalar stage may attach a call name and ordinal to a checked failure. Observe the underlying error code. If the failure escapes, retain those stage details. A host exception with the same metadata remains a host exception.

The source compiler can also [check a complete record](../LanguageChecks/RecordPublication.md#recovery-in-a-retained-package) by chaining its field projections. The final scalar observation carries failures from earlier fields. The listing uses the existing scalar recovery instructions, record constructors and prerequisite edges. A checked success gate protects access to a failed record payload.

The earlier scalar and linked-library representations already support the scalar operations. A use confined to those parts keeps its old representation. Retained observation requires the new label in JSON and in each model encoding. The [independent checks](../ExpressionChecks/recovery.py) reconstruct the binary from bytes, execute the restored programs and reject relabeled or malformed data.

## Immutable byte constants

[Binary.gasm](examples/Binary.gasm) is a standalone example. Run `./give model bytes Experiments/ModelLanguage/examples/Binary.gasm tmp/Binary.gmb` with a new destination. Use the same command with `tmp/Binary.gmb` and `tmp/Binary.json` to obtain the executable JSON.

- Model text uses `give.model.0 checked.bytes.1`. The spelling `%1: bytes = bytes "00ff41"` contains pairs of hex digits without separators or escapes. The writer uses lowercase. Empty data uses `""`.
- Compact profile 13 has header `47 4d 4c 00 0d`. Opcode 95 (`5f`) has the ordinary `bytes` result type, the canonical unsigned length and that many raw octets. No text decoding or byte-order transformation applies. The example payload after the result type is `03 00 ff 41`.
- JSON uses `monad.computation.v4` with activity `Bytes`, form `constant`, type `bytes` and a `bytes` field containing canonical padded Base64, here `"AP9B"`. No numeric or text payload or operand is permitted. A missing value and a null value are invalid. An empty table still requires this representation.
- Use `give.scalar.v15`, `give.composition.v9` or `give.entries.v13` when a contained definition requires this operation. The profile includes earlier operations. Preserve the earlier version appropriate for a graph without this requirement. No older tag authorizes the operation.
- Count decoded octets and UTF-8 bytes of text together, up to 1 MiB per body and 8 MiB across the definitions. Verify every payload, including dormant branches, before execution. The surrounding JSON envelope still applies. Storage is immutable. Publication to a mutable host requires an independent result. An update produces a separate value.

[The conformance check](../ExpressionChecks/byte_constants.py) builds the compact bytes independently and exercises the [JS reader](../PipelineJS/Scalar.md), .NET runners, hybrid viewer and source rebuilds. [The ownership checks](../ModelChecks/ByteChecks.cs) include concurrent callers.

## Frozen lines

[Lines.gasm](examples/Lines.gasm) publishes a blank item and a guarded choice between two lists. The [Python producer](lines.py) builds the same 131-byte program without the .NET writer. Run these commands with new output paths.

```sh
work=$(mktemp -d)
./give model lines Experiments/ModelLanguage/examples/Lines.gasm "$work/Lines.gmb"
./give model lines "$work/Lines.gmb" "$work/Lines.json"
./give model lines "$work/Lines.json" "$work/Lines.gasm"
cmp Experiments/ModelLanguage/examples/Lines.gasm "$work/Lines.gasm"
python3 -B Experiments/ModelLanguage/lines.py --compact | cmp - "$work/Lines.gmb"
```

The text profile is `give.model.0 checked.lines.1`. Use `%1: lines = lines()` for zero items or `%1: lines = lines("", "é")` for two. Strings use the existing text escapes. Interior CR, LF and NUL are ordinary characters. Preserve a leading U+FEFF and the exact Unicode scalar sequence.

The compact header is `47 4d 4c 00 0e`. Opcode 96 (`60`) returns type 5 (`lines`). As with a byte constant, a canonical unsigned integer gives the payload size in bytes. Read items to the end of that payload. Each starts with a four-byte unsigned little-endian count of the following strict UTF-8 bytes. The two items above encode as `00 00 00 00 02 00 00 00 c3 a9`. There is no list count or separator. Reject a partial length, invalid UTF-8, an item longer than the remaining payload or more than 65,536 items.

In JSON use `monad.computation.v5`, form `constant`, name `Lines`, type `lines` and canonical padded Base64 in `bytes`. Exclude operands and other literal payloads. A definition containing this activity selects `give.scalar.v16`, `give.composition.v10` or `give.entries.v14` as applicable. Earlier operations can appear in the same package. Definitions and packages without frozen lines keep their previous tags.

Count framed bytes alongside text and byte constants, even for a dormant occurrence. The combined limits are 1 MiB per body and 8 MiB across definitions. Validation precedes execution. Neither evaluating an unused branch nor rerunning a builder is necessary to read a list. The [model checks](../ModelChecks/LineChecks.cs) mutate results at several host boundaries and test concurrent calls.

## Inline columns

[Columns.gasm](examples/Columns.gasm) counts an empty integer array, appends its first argument, replaces the new element with the second argument and reads it back. The old count gives the index of the appended element. Convert the example with fresh output paths and compare it with the [independent producer](columns.py).

```sh
work=$(mktemp -d)
./give model columns Experiments/ModelLanguage/examples/Columns.gasm "$work/edit.gmb"
python3 -B Experiments/ModelLanguage/columns.py --compact | cmp - "$work/edit.gmb"
./give model columns "$work/edit.gmb" "$work/edit.json"
./give model columns "$work/edit.json" "$work/edit.gasm"
cmp Experiments/ModelLanguage/examples/Columns.gasm "$work/edit.gasm"
```

Use `give.model.0 checked.columns.1` and compact header `47 4d 4c 00 0f` when a retained body contains a column operation and no retained body uses a text range, an [array length operation](#independent-array-lengths) or a [retained entry fold](#retained-entry-folds). Include guarded sites, private iteration steps and linked scalar steps. Apply the same rule to each containing JSON document with `monad.computation.v6`, `give.scalar.v17`, `give.composition.v11` and `give.entries.v15` as applicable. Other bodies retain their own versions. An empty array carried by an ordinary byte constant alone still uses the bytes profile.

| Listing with element label E | JSON pure apply with port P | Decimal opcode | Inputs → result |
| --- | --- | ---: | --- |
| `column.count.E` | `ColumnCount.P` | 97 | bytes → int |
| `column.get.E` | `ColumnGet.P` | 98 | bytes, int → P |
| `column.append.E` | `ColumnAppend.P` | 99 | bytes, P → bytes |
| `column.set.E` | `ColumnSet.P` | 100 | bytes, int, P → bytes |

Write the instruction tag, result type, **element type**, input vector and any obligations. The high tag bit still marks obligations. Encode the element type as a minimal unsigned integer even for Count. Codes 0 through 13 correspond in order to listing labels `i32 i64 bool text bytes lines i8 u8 i16 u16 u32 u64 bit char` and JSON ports `int long bool text bytes lines sbyte byte short ushort uint ulong bit char`. For example, `%7: i32 = column.get.i32(%6, %4)` encodes as `62 00 00 02 06 04` in hex.

The converter checks signatures and preserves opaque bytes. The checked operation validates the full [GIVECOL1 array window](../Computation/Frozen/Collections/README.md#givecol1-window) when demanded, including cells outside the selected index. The inline limit is 1 MiB including the 44-byte header, with at most 1,048,576 cells. Exclude the external table transport header. A wrong digest, corrupt cell, malformed text or oversized window yields InvalidValue (5). An out-of-range index on a valid array yields Bounds (3). Append and Set produce independent bytes. Ordinary guards, success prerequisites and recovery apply.

Run `python3 -B Experiments/ModelLanguage/columns.py` for offline encoding and validation checks across all 56 signatures. These checks cover conversion only. Execution and resource accounting require separate runner checks.

## Text ranges

[Ranges.gasm](examples/Ranges.gasm) accepts text and two signed i32 indices. Its pure instruction `%4: text = scalar.range(%1, %2, %3)` corresponds to the JSON apply operation `CodePointRange` with inputs in source, start, end order. Positions count Unicode scalar values. The slice includes the start and excludes the end. For example, the half-open interval `[1, 2)` of `A💡B` yields `💡`. Equal endpoints yield empty text, including at the end. The checked operation reports Bounds (3) unless `0 <= start <= end <= scalar.count(source)`. It preserves the selected scalar sequence, including uncombined marks.

Use `give.model.0 checked.ranges.1` and compact header `47 4d 4c 00 10` when a retained operation is a text range and no retained body uses an [array length operation](#independent-array-lengths) or a [retained entry fold](#retained-entry-folds). This includes guarded operations, private iteration steps and linked scalar steps. Profile 16 inherits the column operations. Opcode 101 adds no immediate payload. The example instruction encodes as `65 03 03 01 02 03` in hex, with the opcode, text result type, three operands and their slot numbers. As before, set the high opcode bit when obligations follow.

For documents without length operations, a plan containing the range uses `monad.computation.v7`. Its containing scalar plan, composition and entry package use `give.scalar.v18`, `give.composition.v12` and `give.entries.v16` as applicable. Other documents retain their own versions, even within the same package. Converting an older package does not upgrade its profile.

```sh
work=$(mktemp -d)
./give model ranges Experiments/ModelLanguage/examples/Ranges.gasm "$work/slice.gmb"
python3 -B Experiments/ModelLanguage/ranges.py --compact | cmp - "$work/slice.gmb"
./give model ranges "$work/slice.gmb" "$work/slice.json"
./give model ranges "$work/slice.json" "$work/slice.gasm"
cmp Experiments/ModelLanguage/examples/Ranges.gasm "$work/slice.gasm"
```

Run `python3 -B Experiments/ModelLanguage/ranges.py` for offline conversion checks, including column coexistence, version mismatches, malformed opcodes and invalid operands.

## Independent array lengths

[Lengths.gasm](examples/Lengths.gasm) checks the length after an append and a replacement. Its inputs are the current length, capacity and replacement index. At `(2, 3, 0)` the new length is 3. The record's value field would divide by zero, but the length only needs the record's construction to succeed. Adding `after (%4)` to the `make` instruction makes that division a prerequisite and the same request fails.

Use `give.model.0 checked.lengths.1` and compact header `47 4d 4c 00 11` when a retained body contains any of the following pure apply operations and no entry definition uses a [retained fold](#retained-entry-folds). Include dormant sites, private iteration steps and linked scalar steps. Preserve input order, guards, success prerequisites and completion roots. A named user call such as `call Guest.CountAppend` remains an ordinary call.

| Listing | JSON operation | Decimal opcode | Inputs → result |
| --- | --- | ---: | --- |
| `count.append` | `CountAppend` | 102 | length i32, limit i32 → i32 |
| `count.replace` | `CountReplace` | 103 | length i32, index i32 → i32 |
| `record.ready` | `RecordReady` | 104 | record → i32, retained entry bodies only |

Append returns `length + 1` if `0 <= length < limit <= 1048532` and otherwise fails with InvalidValue (5). Replace first requires `0 <= length <= 1048532` or fails with InvalidValue (5). It returns the original length when `0 <= index < length` and otherwise fails with Bounds (3). The maximum counts one-byte elements after a 44-byte header in a 1 MiB window. Wider elements can require a smaller limit. Actual column operations still validate the encoded data. Record readiness waits for construction gates and returns 1 without demanding the fields. Explicit field demands and whole-record publication keep their usual checks.

Each opcode takes the ordinary result type and slot vector with no extra immediate. The high bit marks obligations. For example, `%7: i32 = count.append(%1, %2) after (%6)` encodes as `e6 00 02 01 02 02 01 06` in hex. Profile 17 also accepts all profile 16 operations. Select the schema for each containing document independently. Affected plans use `monad.computation.v8`, scalar plans `give.scalar.v19`, compositions `give.composition.v13` and entry packages `give.entries.v17`. Unaffected bodies and sibling libraries keep their own labels.

```sh
work=$(mktemp -d)
./give model lengths Experiments/ModelLanguage/examples/Lengths.gasm "$work/edit.gmb"
python3 -B Experiments/ModelLanguage/lengths.py --compact | cmp - "$work/edit.gmb"
./give model lengths "$work/edit.gmb" "$work/edit.json"
./give model lengths "$work/edit.json" "$work/edit.gasm"
cmp Experiments/ModelLanguage/examples/Lengths.gasm "$work/edit.gasm"
```

Run `python3 -B Experiments/ModelLanguage/lengths.py` for offline conversion checks, malformed input tests and boundary cases in the checked and prepared runners.

## Retained entry folds

[Folds.gasm](examples/Folds.gasm) keeps a running sum and visit count in a local record. `Totals.Count(4, 9)` visits 0, 1, 2 and 3 and returns 15. `Totals.Bytes` visits each unsigned byte in order. Both exports project only the sum, but a checked overflow in either field fails the fold.

Use `give.model.0 checked.folds.1`, compact header `47 4d 4c 00 12` and `give.entries.v18` exactly when an entry definition contains a fold. Include private definitions and dormant sites. Profile 18 supports the profile 17 vocabulary, including length operations. A fold inside a linked scalar part alone does not select this profile. Each linked document keeps its own version.

| Entry instruction | JSON pure apply name | Decimal opcode |
| --- | --- | ---: |
| `fold.count Unit.Step(%1, %2)` | `Fold.Unit.Step` | 63 |
| `fold.bytes Unit.Step(%1, %2)` | `FoldBytes.Unit.Step` | 64 |

After the opcode and result type, encode the exact qualified step name as `N` followed by the ordinary operand vector and any obligations. Inside scalar parts the same opcodes keep their local step keys. In entry bodies the two operands are the source and seed. The source is an i32 count or bytes, limited to 0 through 65,536 visits per fold. Each pure step accepts the state and an i32 index or octet and returns the same state type. State is an owned scalar excluding lines, or a flat local record of 1 to 64 owned scalar fields. A record field may contain lines. Views and nested records are excluded. A named closure can reference up to 16 distinct fold targets. The step and its dependencies cannot invoke a host, iterate or start another fold.

```sh
./give model folds Experiments/ModelLanguage/examples/Folds.gasm "$work/totals.gmb"
python3 -B Experiments/ModelLanguage/folds.py --compact | cmp - "$work/totals.gmb"
./give model folds "$work/totals.gmb" "$work/totals.json"
./give model folds "$work/totals.json" "$work/totals.gasm"
cmp Experiments/ModelLanguage/examples/Folds.gasm "$work/totals.gasm"
```

Before demanding the seed, the runner checks the count or byte length and reports Bounds for an invalid source size. A valid empty source still demands every seed field. Each visit settles every field of the next state. The fold bound is independent of the ordinary iteration limit.

Run `python3 -B Experiments/ModelLanguage/folds.py` to check the encodings, malformed targets, profile changes and legacy scalar fold pins offline. It exercises the checked and prepared runners with the ordinary iteration limit set to zero.
